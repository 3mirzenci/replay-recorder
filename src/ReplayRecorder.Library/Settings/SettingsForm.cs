using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ReplayRecorder.Core;

namespace ReplayRecorder.Library.SettingsUi;

/// <summary>An entry of a settings list.</summary>
sealed record Choice<T>(T Value, string Label) { public override string ToString() => Label; }

/// <summary>
/// Everything the settings do: loading, live meters, look preview, checks, saving. The two settings views
/// (SettingsWindow, and SettingsPage of the "New" look) only lay out the controls, which are found here by name.
/// </summary>
sealed class SettingsForm
{
    readonly FrameworkElement _root;
    readonly Settings _s = Settings.Load(); // as saved
    readonly LevelMeter _sysMeter = new(), _micMeter = new();
    readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    List<DisplayInfo> _displays = new();
    string _saved = "";
    bool _showing, _stopped;

    readonly Slider BufferSlider, SysVol, DiscordVol, MicVol;
    readonly TextBlock BufferText, RamHint, SysVolText, MicVolText, DiscordVolText, MonitorWarning, UsageText, SysMeterText, MicMeterText;
    readonly HotkeyBox SaveHotkey, RecordHotkey;
    readonly ComboBox MonitorBox, ResolutionBox, FpsBox, QualityBox, EncoderBox, CodecBox, CaptureBox, SysDeviceBox, MicDeviceBox, MicLevelingBox, LanguageBox;
    readonly Selector ThemeBox;
    readonly CheckBox CursorBox, SysEnabled, DiscordSeparate, MicEnabled, AutoDeleteBox, StartupBox, NotifyBox, SoundBox, RamBox;
    readonly TextBox ClipsFolderBox, ExportFolderBox, BufferFolderBox, LimitBox, AutoDeleteDaysBox, TargetBox, GamesBox;
    readonly Border SysMeter, MicMeter;
    readonly Panel AccentSwatches;
    readonly Button CustomAccentBtn;

    /// <summary>Something was edited (or put back).</summary>
    public event Action? Changed;
    /// <summary>Differs from what is saved.</summary>
    public bool Dirty => Snapshot() != _saved;
    /// <summary>The look picked in the list, saved or not.</summary>
    public string Theme => Get(ThemeBox, "aurora");

    Window Owner => Window.GetWindow(_root)!;

    public SettingsForm(FrameworkElement root, Settings? draft = null)
    {
        _root = root;
        T Find<T>(string name) => (T)(root.FindName(name) ?? throw new InvalidOperationException($"Settings control missing: {name}"));
        BufferSlider = Find<Slider>("BufferSlider");
        SysVol = Find<Slider>("SysVol");
        DiscordVol = Find<Slider>("DiscordVol");
        MicVol = Find<Slider>("MicVol");
        BufferText = Find<TextBlock>("BufferText");
        RamHint = Find<TextBlock>("RamHint");
        SysVolText = Find<TextBlock>("SysVolText");
        MicVolText = Find<TextBlock>("MicVolText");
        DiscordVolText = Find<TextBlock>("DiscordVolText");
        MonitorWarning = Find<TextBlock>("MonitorWarning");
        UsageText = Find<TextBlock>("UsageText");
        SysMeterText = Find<TextBlock>("SysMeterText");
        MicMeterText = Find<TextBlock>("MicMeterText");
        SaveHotkey = Find<HotkeyBox>("SaveHotkey");
        RecordHotkey = Find<HotkeyBox>("RecordHotkey");
        MonitorBox = Find<ComboBox>("MonitorBox");
        ResolutionBox = Find<ComboBox>("ResolutionBox");
        FpsBox = Find<ComboBox>("FpsBox");
        QualityBox = Find<ComboBox>("QualityBox");
        EncoderBox = Find<ComboBox>("EncoderBox");
        CodecBox = Find<ComboBox>("CodecBox");
        CaptureBox = Find<ComboBox>("CaptureBox");
        SysDeviceBox = Find<ComboBox>("SysDeviceBox");
        MicDeviceBox = Find<ComboBox>("MicDeviceBox");
        MicLevelingBox = Find<ComboBox>("MicLevelingBox");
        LanguageBox = Find<ComboBox>("LanguageBox");
        ThemeBox = Find<Selector>("ThemeBox");
        CursorBox = Find<CheckBox>("CursorBox");
        SysEnabled = Find<CheckBox>("SysEnabled");
        DiscordSeparate = Find<CheckBox>("DiscordSeparate");
        MicEnabled = Find<CheckBox>("MicEnabled");
        AutoDeleteBox = Find<CheckBox>("AutoDeleteBox");
        StartupBox = Find<CheckBox>("StartupBox");
        NotifyBox = Find<CheckBox>("NotifyBox");
        SoundBox = Find<CheckBox>("SoundBox");
        RamBox = Find<CheckBox>("RamBox");
        ClipsFolderBox = Find<TextBox>("ClipsFolderBox");
        ExportFolderBox = Find<TextBox>("ExportFolderBox");
        BufferFolderBox = Find<TextBox>("BufferFolderBox");
        LimitBox = Find<TextBox>("LimitBox");
        AutoDeleteDaysBox = Find<TextBox>("AutoDeleteDaysBox");
        TargetBox = Find<TextBox>("TargetBox");
        GamesBox = Find<TextBox>("GamesBox");
        SysMeter = Find<Border>("SysMeter");
        MicMeter = Find<Border>("MicMeter");
        AccentSwatches = Find<Panel>("AccentSwatches");
        CustomAccentBtn = Find<Button>("CustomAccentBtn");

        Fill(_s);
        _saved = Snapshot();
        if (draft != null) Fill(draft);

        foreach (var s in new[] { BufferSlider, SysVol, DiscordVol, MicVol }) s.ValueChanged += (_, _) => UpdateLabels();
        MonitorBox.SelectionChanged += (_, _) => UpdateLabels();
        foreach (var b in new[] { SysDeviceBox, MicDeviceBox }) b.SelectionChanged += (_, _) => { if (_outputs != null && !_showing) RestartMeters(); };
        ThemeBox.SelectionChanged += (_, _) => { if (!_showing) PreviewLook(); };
        foreach (var rb in Swatches) rb.Checked += (_, _) => { if (_showing) return; _accent = (string)rb.Tag; PreviewLook(); };
        CustomAccentBtn.Click += (_, _) => PickAccent();
        root.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is Button { Tag: string box } && root.FindName(box) is TextBox folder) Browse(folder); }));

        void Edited(object? sender, RoutedEventArgs e) { if (!_showing) Changed?.Invoke(); }
        foreach (var ev in new[] { ToggleButton.CheckedEvent, ToggleButton.UncheckedEvent }) root.AddHandler(ev, new RoutedEventHandler(Edited));
        root.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(Edited));
        root.AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>(Edited));
        root.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Edited));
        foreach (var h in new[] { SaveHotkey, RecordHotkey }) h.Changed += () => Changed?.Invoke();

        _meterTimer.Tick += (_, _) => UpdateMeters();
        _meterTimer.Start();
        _ = LoadDevicesAsync();
    }

    void Fill(Settings s)
    {
        _showing = true;
        Show(s);
        _showing = false;
    }

    /// <summary>Back to what is saved, the look included.</summary>
    public void Undo()
    {
        Fill(_s);
        App.ApplyTheme(_s.Theme, _s.AccentColor);
        Changed?.Invoke();
    }

    /// <summary>When the view closes. Unsaved: also takes back the previewed look.</summary>
    public void Stop(bool saved)
    {
        _stopped = true;
        _meterTimer.Stop();
        OnMeterThread(() => { _sysMeter.Dispose(); _micMeter.Dispose(); });
        if (!saved) App.ApplyTheme(_s.Theme, _s.AccentColor);
    }

    /// <summary>Puts the values into the controls: the saved ones, or a draft from the other settings view.</summary>
    void Show(Settings s)
    {
        BufferSlider.Value = s.BufferSeconds;
        SaveHotkey.Value = s.SaveClipHotkey;
        RecordHotkey.Value = s.ToggleRecordingHotkey;

        // Index 0 = automatic (primary). \\.\DISPLAYn numbers can change when monitors are
        // re-plugged, so pinning one is only done when the user picks it explicitly.
        _displays = Displays.Enumerate();
        var primary = _displays.FirstOrDefault(d => d.Primary);
        var monitorChoices = new List<Choice<string>> { new("", primary != null ? "Automatic: primary monitor ({0})".T(primary.Label.Split(" · ")[0]) : "Automatic: primary monitor".T()) };
        monitorChoices.AddRange(_displays.Select(d => new Choice<string>(d.DeviceName, d.Label)));
        MonitorBox.ItemsSource = monitorChoices;
        MonitorBox.SelectedIndex = Math.Max(0, monitorChoices.FindIndex(c => c.Value.Length > 0 &&
            string.Equals(c.Value, s.Monitor, StringComparison.OrdinalIgnoreCase)));

        Fill(ResolutionBox, s.Height, (0, "Native (up to 1440p) · recommended"), (1080, "1080p"), (720, "720p"));
        Fill(FpsBox, s.Fps, (60, "60 fps"), (30, "30 fps"), (0, "Native: your screen's refresh rate (bigger files)"));
        Fill(QualityBox, s.Quality, (19, "High (bigger files)"), (21, "Balanced · recommended"), (25, "Smaller files"));
        Fill(EncoderBox, s.Encoder, (EncoderBackend.Auto, "Automatic (NVENC on the NVIDIA GPU)"), (EncoderBackend.Nvenc, "NVIDIA NVENC"),
            (EncoderBackend.Qsv, "Intel Quick Sync"), (EncoderBackend.X264, "CPU x264 (heavy, last resort)"));
        Fill(CodecBox, s.Codec, (VideoCodec.H264, "H.264 · plays everywhere · recommended"), (VideoCodec.Hevc, "HEVC (smaller, less compatible)"));
        Fill(CaptureBox, s.Capture, (CaptureMethod.Wgc, "Windows Graphics Capture · recommended"), (CaptureMethod.Dda, "Desktop Duplication (native resolution only)"));
        CursorBox.IsChecked = s.CaptureCursor;

        SysEnabled.IsChecked = s.SystemAudioEnabled;
        // Audio devices are listed after the window is up (LoadDevicesAsync): Windows can take
        // seconds to enumerate them. Until then the saved choice stands in, so Save keeps it.
        ShowDevices(SysDeviceBox, _outputs, s.SystemAudioDeviceId);
        SysVol.Value = s.SystemVolumeDb;
        DiscordSeparate.IsChecked = s.DiscordSeparate;
        DiscordVol.Value = s.DiscordVolumeDb;
        MicEnabled.IsChecked = s.MicEnabled;
        ShowDevices(MicDeviceBox, _mics, s.MicDeviceId);
        MicVol.Value = s.MicVolumeDb;
        Fill(MicLevelingBox, s.MicLevelingStrength, (MicLeveling.Off, "Off"), (MicLeveling.Light, "Light"),
            (MicLeveling.Medium, "Medium"), (MicLeveling.Strong, "Strong"));

        ClipsFolderBox.Text = s.ClipsFolder;
        ExportFolderBox.Text = s.ExportFolder;
        BufferFolderBox.Text = s.BufferFolder;
        LimitBox.Text = s.ClipsFolderLimitGB.ToString("0.#", CultureInfo.CurrentCulture);
        AutoDeleteBox.IsChecked = s.AutoDelete;
        AutoDeleteDaysBox.Text = s.AutoDeleteDays.ToString(CultureInfo.CurrentCulture);
        TargetBox.Text = s.DiscordTargetMB.ToString("0.#", CultureInfo.CurrentCulture);
        _ = ShowUsageAsync();

        StartupBox.IsChecked = s == _s ? Autostart.IsEnabled : s.StartWithWindows;
        NotifyBox.IsChecked = s.ShowNotifications;
        SoundBox.IsChecked = s.PlaySaveSound;
        Fill(LanguageBox, s.Language, ("en", "English"), ("tr", "Türkçe"));
        Fill(ThemeBox, s.Theme == "booth" ? "amber" : s.Theme, ("new", "New"), ("aurora", "Modern"), ("windows", "Classic (grey)"), ("amber", "Classic (blue-grey)"));
        _accent = s.AccentColor;
        MarkSwatch();
        RamBox.IsChecked = s.BufferInRam;
        GamesBox.Text = string.Join(Environment.NewLine, s.GameNames.OrderBy(k => k.Value).Select(kv => $"{kv.Key} = {kv.Value}"));
        UpdateLabels();
    }

    static void ShowDevices(ComboBox box, List<DeviceChoice>? devices, string id)
    {
        box.ItemsSource = devices ?? new() { new(id, "Loading devices…".T()) };
        box.SelectedIndex = Math.Max(0, box.Items.Cast<DeviceChoice>().ToList().FindIndex(d => d.Id == id));
    }

    static void Fill<T>(Selector box, T current, params (T Value, string Label)[] options)
    {
        var items = options.Select(o => new Choice<T>(o.Value, o.Label.T())).ToList();
        box.ItemsSource = items;
        box.SelectedIndex = Math.Max(0, items.FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, current)));
    }

    static T Get<T>(Selector box, T fallback) => box.SelectedItem is Choice<T> c ? c.Value : fallback;

    async Task ShowUsageAsync()
    {
        var folder = _s.ClipsFolder;
        long bytes = await Task.Run(() => Paths.FolderSize(folder));
        UsageText.Text = "Using {0:0.0} GB right now".T(bytes / 1e9);
    }

    // ------------------------------------------------------------------ live bits

    void UpdateLabels()
    {
        int b = (int)(Math.Round(BufferSlider.Value / 5) * 5);
        BufferText.Text = b >= 60 ? "{0}:{1:00} min".T(b / 60, b % 60) : "{0} s".T(b);
        // ~3.5 MB/s measured at 1440p60 on the desktop, up to the bitrate cap in busy games.
        int lo = (int)Math.Round((b + 6) * 3.5 / 10) * 10, hi = (int)Math.Round((b + 6) * 6.25 / 10) * 10;
        RamHint.Text = "No constant SSD writes. Uses about {0}–{1} MB of RAM for {2}.".T(lo, hi, BufferText.Text);
        static string Db(double v) => Math.Round(v) == 0 ? "0 dB" : $"{Math.Round(v):+0;-0} dB";
        SysVolText.Text = Db(SysVol.Value);
        MicVolText.Text = Db(MicVol.Value);
        DiscordVolText.Text = Db(DiscordVol.Value);

        var sel = MonitorBox.SelectedItem as Choice<string>;
        var d = sel == null ? null : sel.Value.Length == 0 ? _displays.FirstOrDefault(x => x.Primary) : _displays.FirstOrDefault(x => x.DeviceName == sel.Value);
        string? warn = d == null ? null
            : !d.OnNvidia ? "This screen is driven by {0}, not the RTX GPU (hybrid/Optimus mode). Replay Recorder will use Intel Quick Sync; for best results switch the MUX to discrete-GPU mode.".T(d.AdapterName)
            : d.HdrEnabled ? "HDR is on for this screen. Clips are recorded in SDR, so very bright highlights may clip.".T()
            : null;
        MonitorWarning.Text = warn ?? "";
        MonitorWarning.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;
    }

    List<DeviceChoice>? _outputs, _mics; // null until Windows has listed them
    Task _meterChain = Task.CompletedTask;

    async Task LoadDevicesAsync()
    {
        var (outs, mics) = await Task.Run(() => (AudioDevices.Outputs(), AudioDevices.Mics()));
        if (_stopped) return;
        string sys = (SysDeviceBox.SelectedItem as DeviceChoice)?.Id ?? "", mic = (MicDeviceBox.SelectedItem as DeviceChoice)?.Id ?? "";
        bool dirty = Dirty;
        (_outputs, _mics) = (outs, mics);
        ShowDevices(SysDeviceBox, outs, sys);
        ShowDevices(MicDeviceBox, mics, mic);
        if (!dirty) _saved = Snapshot(); // a device that is gone now reads as Automatic: not a change the user made
        Changed?.Invoke();
        RestartMeters();
    }

    // Opening a WASAPI capture can block for seconds, so meters start and stop on a background
    // chain (one at a time, in order) instead of freezing the window.
    void OnMeterThread(Action a) => _meterChain = _meterChain.ContinueWith(_ => { try { a(); } catch { } }, TaskScheduler.Default);

    void RestartMeters()
    {
        var sysId = (SysDeviceBox.SelectedItem as DeviceChoice)?.Id ?? "";
        var micId = (MicDeviceBox.SelectedItem as DeviceChoice)?.Id ?? "";
        OnMeterThread(() =>
        {
            _sysMeter.Start(sysId, loopback: true);
            _micMeter.Start(micId, loopback: false);
        });
    }

    void UpdateMeters()
    {
        Show(SysMeter, SysMeterText, _sysMeter.ReadDb() + SysVol.Value);
        Show(MicMeter, MicMeterText, _micMeter.ReadDb() + MicVol.Value);

        static void Show(System.Windows.Controls.Border bar, TextBlock label, double db)
        {
            db = Math.Min(0, db);
            double f = Math.Clamp((db + 60) / 60, 0, 1); // -60..0 dBFS
            bar.Width = f * ((FrameworkElement)bar.Parent).ActualWidth;
            bar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, db > -3 ? "Bad" : db > -12 ? "Warn" : "Good");
            label.Text = db <= -59 ? "silent" : $"{db:0} dB";
        }
    }

    void Browse(TextBox box)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(box.Text) ? box.Text : null };
        if (dlg.ShowDialog(Owner) == true) box.Text = dlg.FolderName;
    }

    // ------------------------------------------------------------------ look and accent colour: previewed live

    string _accent = "";
    IEnumerable<RadioButton> Swatches => AccentSwatches.Children.OfType<RadioButton>();
    void PreviewLook() => App.ApplyTheme(Theme, _accent);

    /// <summary>Ticks the accent's circle. The page has one more circle for a colour of the user's own.</summary>
    void MarkSwatch()
    {
        if (_root.FindName("OwnAccent") is RadioButton own)
        {
            bool mine = _accent.Length > 0 && !Swatches.Any(rb => rb != own && string.Equals((string)rb.Tag, _accent, StringComparison.OrdinalIgnoreCase));
            own.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
            own.Tag = mine ? _accent : "-";
            if (mine) try { own.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(_accent)!; } catch (FormatException) { }
        }
        foreach (var rb in Swatches) rb.IsChecked = string.Equals((string)rb.Tag, _accent, StringComparison.OrdinalIgnoreCase);
    }

    void PickAccent()
    {
        var picked = ColorPicker.Ask(Owner, ((System.Windows.Media.SolidColorBrush)_root.FindResource("Accent")).Color);
        if (picked == null) return;
        _accent = picked;
        _showing = true; MarkSwatch(); _showing = false;
        PreviewLook();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ save

    /// <summary>Checks everything, asks where needed, saves. False: nothing was saved and the user was told why.</summary>
    public bool Save()
    {
        if (!TryNumber(LimitBox.Text, 0, 100000, out _)) { Error("Storage warning must be a number of GB (0 = off).".T()); return false; }
        if (!TryNumber(AutoDeleteDaysBox.Text, 1, 3650, out var days)) { Error("Auto-delete needs a number of days (1 or more).".T()); return false; }
        if (!TryNumber(TargetBox.Text, 1, 500, out _)) { Error("Maximum file size must be between 1 and 500 MB.".T()); return false; }
        if (string.IsNullOrWhiteSpace(SaveHotkey.Value)) { Error("Set a save-clip hotkey.".T()); return false; }
        if (SaveHotkey.Value == RecordHotkey.Value) { Error("The two hotkeys must be different.".T()); return false; }
        foreach (var (box, name) in new[] { (ClipsFolderBox, "Clips folder can't be created: {0}"), (ExportFolderBox, "Discord exports folder can't be created: {0}"), (BufferFolderBox, "Replay buffer folder can't be created: {0}") })
        {
            try { Directory.CreateDirectory(box.Text.Trim()); }
            catch { Error(name.T(box.Text)); return false; }
        }
        if (Path.GetFullPath(ExportFolderBox.Text.Trim()).StartsWith(Path.GetFullPath(ClipsFolderBox.Text.Trim()) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            Error("Put the Discord exports folder outside the clips folder, so exports don't show up as clips.".T()); return false;
        }
        // Newly on, or fewer days: say how many clips the next round deletes before it happens.
        if (AutoDeleteBox.IsChecked == true && (!_s.AutoDelete || days < _s.AutoDeleteDays))
        {
            var due = AutoDelete.Due(new ClipIndex(ClipsFolderBox.Text.Trim()).Scan(), (int)Math.Round(days), p => ClipEdits.Get(p).Favorite, DateTime.Now);
            if (due.Count > 0 && MessageBox.Show(Owner,
                    (due.Count == 1 ? "Auto-delete will delete 1 clip older than {0} days for good. Favorites are kept.\n\nTurn it on?"
                                    : "Auto-delete will delete {1} clips older than {0} days for good. Favorites are kept.\n\nTurn it on?").T((int)Math.Round(days), due.Count),
                    "Auto-delete".T(), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return false;
        }

        Read(_s);
        try
        {
            Autostart.Set(_s.StartWithWindows);
            _s.Save(); // the recorder watches this file and restarts capture with the new settings
            Log.Info("Settings saved from the settings window");
            _saved = Snapshot();
            return true;
        }
        catch (Exception ex) { Error("Couldn't save settings: {0}".T(ex.Message)); return false; }
    }

    /// <summary>The controls' values into <paramref name="s"/>; a number that doesn't parse keeps the old one.</summary>
    void Read(Settings s)
    {
        s.BufferSeconds = (int)(Math.Round(BufferSlider.Value / 5) * 5);
        s.SaveClipHotkey = SaveHotkey.Value;
        s.ToggleRecordingHotkey = RecordHotkey.Value;
        s.Monitor = MonitorBox.SelectedItem is Choice<string> m ? m.Value : "";
        s.Height = Get(ResolutionBox, 0);
        s.Fps = Get(FpsBox, 60);
        s.Quality = Get(QualityBox, 21);
        s.Encoder = Get(EncoderBox, EncoderBackend.Auto);
        s.Codec = Get(CodecBox, VideoCodec.H264);
        s.Capture = Get(CaptureBox, CaptureMethod.Wgc);
        s.CaptureCursor = CursorBox.IsChecked == true;
        s.SystemAudioEnabled = SysEnabled.IsChecked == true;
        s.SystemAudioDeviceId = (SysDeviceBox.SelectedItem as DeviceChoice)?.Id ?? "";
        s.SystemVolumeDb = Math.Round(SysVol.Value);
        s.DiscordSeparate = DiscordSeparate.IsChecked == true;
        s.DiscordVolumeDb = Math.Round(DiscordVol.Value);
        s.MicEnabled = MicEnabled.IsChecked == true;
        s.MicDeviceId = (MicDeviceBox.SelectedItem as DeviceChoice)?.Id ?? "";
        s.MicVolumeDb = Math.Round(MicVol.Value);
        s.MicLevelingStrength = Get(MicLevelingBox, MicLeveling.Medium);
        s.ClipsFolder = ClipsFolderBox.Text.Trim();
        s.ExportFolder = ExportFolderBox.Text.Trim();
        s.BufferFolder = BufferFolderBox.Text.Trim();
        if (TryNumber(LimitBox.Text, 0, 100000, out var limit)) s.ClipsFolderLimitGB = limit;
        s.AutoDelete = AutoDeleteBox.IsChecked == true;
        if (TryNumber(AutoDeleteDaysBox.Text, 1, 3650, out var days)) s.AutoDeleteDays = (int)Math.Round(days);
        if (TryNumber(TargetBox.Text, 1, 500, out var target)) s.DiscordTargetMB = target;
        s.ShowNotifications = NotifyBox.IsChecked == true;
        s.PlaySaveSound = SoundBox.IsChecked == true;
        s.Language = Get(LanguageBox, "en");
        s.Theme = Get(ThemeBox, "aurora");
        s.AccentColor = _accent;
        s.BufferInRam = RamBox.IsChecked == true;
        s.StartWithWindows = StartupBox.IsChecked == true;
        s.GameNames = ParseGames(GamesBox.Text);
    }

    /// <summary>What the controls say now, saved or not (to carry it to the other settings view).</summary>
    public Settings Draft()
    {
        var s = Settings.Load();
        Read(s);
        return s;
    }

    string Snapshot()
    {
        var s = new Settings();
        Read(s);
        return JsonSerializer.Serialize(s) + LimitBox.Text + "|" + AutoDeleteDaysBox.Text + "|" + TargetBox.Text;
    }

    static Dictionary<string, string> ParseGames(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var i = line.IndexOf('=');
            if (i <= 0) continue;
            var exe = line[..i].Trim();
            var name = line[(i + 1)..].Trim();
            if (exe.Length > 0 && name.Length > 0) d[exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe"] = name;
        }
        return d;
    }

    static bool TryNumber(string s, double min, double max, out double v) =>
        (double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v) || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
        && v >= min && v <= max;

    void Error(string msg) => MessageBox.Show(Owner, msg, "Settings".T(), MessageBoxButton.OK, MessageBoxImage.Warning);
}
