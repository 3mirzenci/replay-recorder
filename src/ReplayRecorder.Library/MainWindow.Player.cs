using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using ReplayRecorder.Core;
using ReplayRecorder.Library.Player;

namespace ReplayRecorder.Library;

/// <summary>The clip player: opening clips, playback, trim and the game/mic mix.</summary>
public partial class MainWindow
{
    // ================================================================== player

    double? _startAt;  // seconds to start at, instead of the trim's start
    bool _playOnLoad;

    void OpenClip(ClipItem c, double? at = null, bool play = false)
    {
        _queue = null;
        _startAt = at;
        _playOnLoad = play;
        _current = c;
        _edit = ClipEdits.Get(c.Path);
        LibraryView.Visibility = Visibility.Collapsed;
        PlayerView.Visibility = Visibility.Visible;
        // "Fortnite · today 03:49"; a renamed clip shows its own name.
        var when = c.DateText.Length > 0 ? char.ToLower(c.DateText[0], Lang.Culture) + c.DateText[1..] : "";
        PlayerTitle.Text = c.DisplayName == c.Game ? $"{c.Game} · {when}" : c.DisplayName;
        PlayerSubtitle.Text = string.Join(" · ", new[] { c.DurationText, c.SizeText, c.QualityText }.Where(s => s.Length > 0));
        _videoAspect = c.Clip.Width > 0 && c.Clip.Height > 0 ? (double)c.Clip.Width / c.Clip.Height : 16.0 / 9;
        FitVideo();
        ShowClipInfo(c);
        PlayerError.Visibility = Visibility.Collapsed;
        PreviewToggle.IsChecked = false;

        var tracks = c.Clip.SeparateTracks;
        // One lane per audio track; a single mixed track has nothing to balance, so no sliders.
        MixPanel.IsEnabled = tracks != null;
        MixPanel.Visibility = tracks != null ? Visibility.Visible : Visibility.Collapsed;
        bool discord = tracks?.Discord != null;
        DiscordMix.Visibility = discord ? Visibility.Visible : Visibility.Collapsed;
        Timeline.Lanes = tracks == null ? 1 : discord ? 3 : 2;
        _loadingClip = true;
        GameVol.Value = _edit.GameVolumeDb;
        MicVol.Value = _edit.MicVolumeDb;
        DiscordVol.Value = _edit.DiscordVolumeDb;
        _loadingClip = false;
        UpdateVolumeLabels();

        Timeline.SetClip(c.Duration, _edit.In, _edit.EffectiveOut(c.Duration));
        Timeline.Position = 0;
        Timeline.SetLevels(null, null, null, ClipIndex.LevelsPerSecond);
        Timeline.SetGains(tracks != null ? GameVol.Value : 0, MicVol.Value, DiscordVol.Value);
        _ = LoadLevels(c);
        UpdateTrimText();
        UpdateTimeText(0);

        if (!EnsurePlayer()) return;
        _mpv!.SetLoop(null, null);
        _mpv.Load(c.Path, AudioGraph());
        Focus();
    }

    async Task LoadLevels(ClipItem c)
    {
        try
        {
            var levels = await _index.EnsureLevelsAsync(c.Clip, _cts.Token);
            if (levels is not var (game, mic, discord) || _current != c) return;
            // Discord wasn't running (its track is silence, -100 dB): drop the empty lane and its slider.
            if (discord is { Length: > 0 } && discord.Max() < -60)
            {
                discord = null;
                DiscordMix.Visibility = Visibility.Collapsed;
                Timeline.Lanes = 2;
            }
            Timeline.SetLevels(game, mic, discord, ClipIndex.LevelsPerSecond);
        }
        catch (OperationCanceledException) { }
    }

    bool EnsurePlayer()
    {
        if (_mpv != null) return true;
        try
        {
            if (Video.Hwnd == IntPtr.Zero) UpdateLayout();
            _mpv = new MpvPlayer(Video.Hwnd);
            _mpv.StateChanged += OnPlayerState;
            _mpv.FileLoaded += OnFileLoaded;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Player start failed", ex);
            PlayerError.Text = ex is FileNotFoundException ? Ffmpeg.MpvInstallHint.T() : "The player couldn't start: {0}".T(ex.Message);
            PlayerError.Visibility = Visibility.Visible;
            return false;
        }
    }

    void OnFileLoaded()
    {
        if (_current == null || _mpv == null) return;
        // Duration from the player is exact; prefer it over the probe.
        if (_mpv.Duration > 0 && Math.Abs(_mpv.Duration - Timeline.Duration) > 0.05)
            Timeline.SetClip(_mpv.Duration, _edit.In, _edit.EffectiveOut(_mpv.Duration));
        // Start where the trimmed clip starts.
        if (_startAt is { } at) _mpv.Seek(at);
        else if (_edit.In > 0) _mpv.Seek(_edit.In);
        if (_playOnLoad) _mpv.SetPause(false);
        UpdateTrimText();
    }

    void OnPlayerState()
    {
        if (_mpv == null) return;
        // mpv may report the length after "file-loaded"; whenever it does, it wins over the probe.
        if (_current != null && _mpv.Duration > 0 && Math.Abs(_mpv.Duration - Timeline.Duration) > 0.05)
        {
            Timeline.SetClip(_mpv.Duration, _edit.In, _edit.EffectiveOut(_mpv.Duration));
            UpdateTrimText();
        }
        Timeline.Position = _mpv.Position;
        UpdateTimeText(_mpv.Position);
        PlayIcon.Text = _mpv.Paused ? "" : "";
        InfoPlay.Data = (System.Windows.Media.Geometry)FindResource(_mpv.Paused ? "IcoPlay" : "IcoPause");
        PlayNextInQueue();
    }

    void CloseClip(bool keepFocus = false)
    {
        SetFullscreen(false);
        _queue = null;
        _mpv?.SetLoop(null, null);
        _mpv?.Stop();
        _current = null;
        PlayerView.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        if (!keepFocus) ClipGrid.Focus();
        MarkNav();
        ScheduleViewUpdate();
    }

    /// <summary>mpv filter graph that mixes the separate game, mic and Discord tracks with the chosen volumes.</summary>
    string? AudioGraph() => _current?.Clip.SeparateTracks is { } tracks
        ? DiscordExporter.MixGraph("aid", tracks, GameVol.Value, MicVol.Value, DiscordVol.Value, "[ao]") + ";[vid1]null[vo]"
        : null;

    void TrimEdited()
    {
        if (_current == null) return;
        ClipEdits.Set(_current.Path, _edit);
        UpdateTrimText();
        if (PreviewToggle.IsChecked == true) _mpv?.SetLoop(_edit.In, _edit.EffectiveOut(Timeline.Duration));
    }

    void UpdateTrimText()
    {
        double dur = Timeline.Duration;
        double len = _edit.EffectiveOut(dur) - _edit.In;
        TrimText.Text = _edit.IsTrimmed(dur) ? "Trimmed: {0} of {1}".T(TrimTimeline.Fmt(len), TrimTimeline.Fmt(dur)) : "";
        SaveTrimBtn.IsEnabled = _edit.IsTrimmed(dur) && _exportCts == null; // an untrimmed copy would just be a second, bigger file
        UpdateExportLine();
    }

    /// <summary>"720p60" over "0:42 kept · 19.5 MB": what Export will make of the kept range (DiscordExporter.Predict).</summary>
    void UpdateExportLine()
    {
        double dur = Timeline.Duration > 0 ? Timeline.Duration : _current?.Duration ?? 0;
        double len = _edit.EffectiveOut(dur) - _edit.In;
        InfoExportLine.Text = "";
        ExportLine.Visibility = _current == null || dur <= 0 || len < 0.3 ? Visibility.Collapsed : Visibility.Visible;
        if (ExportLine.Visibility != Visibility.Visible) return;
        var target = DiscordExporter.TargetBytes(_settings);
        var plan = DiscordExporter.Predict(_current!.Clip, _edit, len, target);
        if (plan == null)
        {
            ExportLineTop.Text = "Too long".T();
            ExportLineSub.Text = "{0} kept".T(TrimTimeline.Fmt(len));
            InfoExportLine.Text = ExportLineTop.Text + " · " + ExportLineSub.Text;
            return;
        }
        ExportLineTop.Text = plan.StreamCopy ? "{0}p · original".T(plan.Height) : $"{plan.Height}p{plan.Fps}";
        double mb = DiscordExporter.PredictBytes(_current.Clip, plan, len) / 1e6;
        ExportLineSub.Text = "{0} kept".T(TrimTimeline.Fmt(len)) + " · " + mb.ToString("0.0", Lang.Culture) + " MB";
        InfoExportLine.Text = ExportLineSub.Text;
    }

    void UpdateTimeText(double t)
    {
        TimeText.Text = $"{TrimTimeline.Fmt(t)}.{(int)(Math.Max(0, t) * 10 % 10)}";
        TimeTotal.Text = $" / {TrimTimeline.Fmt(Timeline.Duration)}";
        InfoTime.Text = _mpv?.Paused == false ? TrimTimeline.Fmt(t) : TimeText.Text; // tenths matter when stepping, not while playing
        InfoTotal.Text = TrimTimeline.Fmt(Timeline.Duration);
    }

    double _videoAspect = 16.0 / 9;

    /// <summary>
    /// The video takes the clip's shape (at most 86% of the width) so the halo glows around the picture itself;
    /// the video is a native window, so nothing can be drawn over it. Fullscreen: edge to edge.
    /// </summary>
    void FitVideo()
    {
        bool full = _fullscreen != null;
        VideoFrame.HorizontalAlignment = full ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        VideoFrame.VerticalAlignment = full ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        if (full) { VideoFrame.Width = VideoFrame.Height = double.NaN; return; }
        double maxW = VideoStage.ActualWidth * (App.NewLook ? 1 : 0.86), maxH = VideoStage.ActualHeight;
        if (maxW <= 0 || maxH <= 0) return;
        double w = Math.Floor(Math.Min(maxW, maxH * _videoAspect)), h = Math.Floor(w / _videoAspect);
        VideoFrame.Width = w;
        VideoFrame.Height = h;
        const double spread = 120, drop = 30;
        VideoHalo.RenderTransform = new System.Windows.Media.TransformGroup
        {
            Children = { new System.Windows.Media.ScaleTransform((w + 2 * spread) / w, (h + 2 * spread) / h), new System.Windows.Media.TranslateTransform(0, drop) },
        };
    }

    void VideoStage_SizeChanged(object sender, SizeChangedEventArgs e) { FitVideo(); PlaceNav(); }

    void UpdateVolumeLabels()
    {
        static string L(double v) => v == 0 ? "0 dB" : $"{v:+0;-0} dB";
        GameVolText.Text = L(GameVol.Value);
        MicVolText.Text = L(MicVol.Value);
        DiscordVolText.Text = L(DiscordVol.Value);
    }

    void SetIn()
    {
        if (_mpv == null) return;
        _edit.In = Math.Min(_mpv.Position, _edit.EffectiveOut(Timeline.Duration) - 0.5);
        if (_edit.In < 0) _edit.In = 0;
        Timeline.SetClip(Timeline.Duration, _edit.In, _edit.EffectiveOut(Timeline.Duration));
        TrimEdited();
        TogglePreview(true);
    }

    void SetOut()
    {
        if (_mpv == null) return;
        _edit.Out = Math.Max(_mpv.Position, _edit.In + 0.5);
        Timeline.SetClip(Timeline.Duration, _edit.In, _edit.Out);
        TrimEdited();
        TogglePreview(true);
    }

    void TogglePreview(bool? on = null)
    {
        bool enable = on ?? PreviewToggle.IsChecked != true;
        PreviewToggle.IsChecked = enable;
        _queue = null; // trimming or looping this clip ends Play all
        if (_mpv == null) return;
        if (enable)
        {
            _mpv.SetLoop(_edit.In, _edit.EffectiveOut(Timeline.Duration));
            _mpv.Seek(_edit.In);
            _mpv.SetPause(false);
        }
        else _mpv.SetLoop(null, null);
    }

    void Step(int dir)
    {
        if (_mpv == null) return;
        if (!_mpv.Paused) _mpv.SetPause(true);
        if (dir > 0) _mpv.FrameStep(); else _mpv.FrameBackStep();
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool typing = Keyboard.FocusedElement is TextBoxBase;
        if (App.NewLook)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && _fullscreen == null && !SettingsOpen) { NewSearch.Focus(); NewSearch.SelectAll(); e.Handled = true; return; }
            if (e.Key == Key.Escape && NewSearch.IsKeyboardFocused) { SearchBox.Text = ""; (ClipOpen ? (UIElement)this : ClipGrid).Focus(); e.Handled = true; return; }
            if (e.Key == Key.Escape && SettingsOpen && !typing) { LeaveSettings(); e.Handled = true; return; }
            if (typing || SettingsOpen) return;
            if (e.Key == Key.F2 && ClipOpen) { RenameCurrent(); e.Handled = true; return; }
        }
        if (PlayerView.Visibility != Visibility.Visible)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); e.Handled = true; }
            // Del and F2 act on the selected clips even when Tab has moved focus to a top-bar control (not while typing).
            else if (e.Key is Key.Delete or Key.F2 && !ClipGrid.IsKeyboardFocusWithin
                     && !typing) ClipGrid_KeyDown(ClipGrid, e);
            return;
        }
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        // Fullscreen is for watching: no trimming, exporting or deleting from there.
        if (_fullscreen != null && e.Key is Key.I or Key.O or Key.P or Key.E or Key.S or Key.Delete) { e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.Space: _mpv?.TogglePause(); break;
            case Key.Left when shift: _mpv?.SeekBy(-5); break;
            case Key.Right when shift: _mpv?.SeekBy(5); break;
            case Key.Left: Step(-1); break;
            case Key.Right: Step(+1); break;
            case Key.J: _mpv?.SeekBy(-10); break;
            case Key.L: _mpv?.SeekBy(10); break;
            case Key.I: SetIn(); break;
            case Key.O: SetOut(); break;
            case Key.P: TogglePreview(); break;
            case Key.Home: _mpv?.Seek(_edit.In); break;
            case Key.End: _mpv?.Seek(Math.Max(_edit.In, _edit.EffectiveOut(Timeline.Duration) - 0.05)); break;
            case Key.E: _ = ExportCurrent(); break;
            case Key.S: _ = SaveTrimmed(); break;
            case Key.F: SetFullscreen(_fullscreen == null); break;
            case Key.Escape: if (_fullscreen != null) SetFullscreen(false); else CloseClip(); break;
            case Key.Delete: if (_current != null) DeleteClips(new() { _current }); break;
            default: return;
        }
        e.Handled = true;
    }

    void Back_Click(object sender, RoutedEventArgs e) => CloseClip();
    void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(_fullscreen == null);

    // Window state before fullscreen, or null when not fullscreen.
    (WindowState State, WindowStyle Style, ResizeMode Resize)? _fullscreen;
    FullscreenBar? _fsBar;

    /// <summary>Video only, edge to edge. Keyboard shortcuts keep working; F or Esc comes back.</summary>
    void SetFullscreen(bool on)
    {
        if (on == (_fullscreen != null)) return;
        CaptionButtons.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on)
        {
            _fullscreen = (WindowState, WindowStyle, ResizeMode);
            ArrangeLook(); // only the video stays
            ChromeForFullscreen(true);
            WindowState = WindowState.Normal; // Maximized with a border would leave the taskbar showing
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            if (_mpv != null)
            {
                _fsBar = new FullscreenBar(this, _mpv, () => SetFullscreen(false), GameVol, MicVol, DiscordMix.Visibility == Visibility.Visible ? DiscordVol : null, MixPanel.IsEnabled);
                // Placed once the window has finished growing to the full screen.
                Dispatcher.BeginInvoke(() => { if (_fsBar == null) return; _fsBar.PlaceOver(this); _fsBar.Show(); }, DispatcherPriority.Loaded);
            }
        }
        else
        {
            _fsBar?.Close();
            _fsBar = null;
            var (state, style, resize) = _fullscreen!.Value;
            _fullscreen = null;
            ArrangeLook();
            WindowStyle = style;
            ResizeMode = resize;
            ChromeForFullscreen(false);
            WindowState = state;
            FitToScreenWhenMaximized();
        }
    }

    /// <summary>Too narrow for the mix sliders + export beside the centred transport: move them to a row below.</summary>
    void PlayerControls_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RightControls.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double room = (PlayerControls.ActualWidth - Transport.ActualWidth - Transport.Margin.Left - Transport.Margin.Right) / 2;
        bool below = RightControls.DesiredSize.Width > room;
        Grid.SetRow(RightControls, below ? 1 : 0);
        Grid.SetColumn(RightControls, below ? 0 : 2);
        Grid.SetColumnSpan(RightControls, below ? 3 : 1);
        RightControls.Margin = new Thickness(0, below ? 12 : 0, 0, 0);
    }
    void Play_Click(object sender, RoutedEventArgs e) => _mpv?.TogglePause();
    void StepBack_Click(object sender, RoutedEventArgs e) => Step(-1);
    void StepFwd_Click(object sender, RoutedEventArgs e) => Step(+1);
    void Back5_Click(object sender, RoutedEventArgs e) => _mpv?.SeekBy(-5);
    void Fwd5_Click(object sender, RoutedEventArgs e) => _mpv?.SeekBy(5);
    void SetIn_Click(object sender, RoutedEventArgs e) => SetIn();
    void SetOut_Click(object sender, RoutedEventArgs e) => SetOut();
    void Preview_Click(object sender, RoutedEventArgs e) => TogglePreview(PreviewToggle.IsChecked == true);
    void PlayerShow_Click(object sender, RoutedEventArgs e) { if (_current != null) ShowInFolder(_current.Path); }
    void PlayerDelete_Click(object sender, RoutedEventArgs e) { if (_current != null) DeleteClips(new() { _current }); }

    void ResetTrim_Click(object sender, RoutedEventArgs e)
    {
        _edit.In = 0; _edit.Out = 0;
        Timeline.SetClip(Timeline.Duration, 0, Timeline.Duration);
        TrimEdited();
        TogglePreview(false);
    }

    void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _loadingClip) return;
        if (sender is Slider s) s.Value = Math.Round(s.Value);
        UpdateVolumeLabels();
        if (_current == null) return;
        _edit.GameVolumeDb = GameVol.Value;
        _edit.MicVolumeDb = MicVol.Value;
        _edit.DiscordVolumeDb = DiscordVol.Value;
        Timeline.SetGains(GameVol.Value, MicVol.Value, DiscordVol.Value);
        ClipEdits.Set(_current.Path, _edit);
        UpdateExportLine(); // changed volumes need a re-encode instead of a plain cut
        _mixDebounce.Stop(); _mixDebounce.Start();
    }

    void GameVol_DoubleClick(object sender, MouseButtonEventArgs e) => GameVol.Value = 0;
    void MicVol_DoubleClick(object sender, MouseButtonEventArgs e) => MicVol.Value = 0;
    void DiscordVol_DoubleClick(object sender, MouseButtonEventArgs e) => DiscordVol.Value = 0;
}
