using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using ReplayRecorder.Core;

namespace ReplayRecorder.Library;

/// <summary>Top of the clip list in the "New" look. Cover is null when the list isn't one game.</summary>
sealed record ListHead(string Title, string Summary, string Sort, string? Cover, string? Hero, bool FromSteam, bool Empty)
{
    /// <summary>A clip frame is read tiny, so stretched to the full width it is a soft blur of its colours, not a blocky picture.</summary>
    public int HeroWidth => FromSteam ? 1920 : 40;
}
sealed record NightCard(ClipItem Clip, string Title, string Summary, string Short);
sealed record CoverCard(string Name, GameArt Art)
{
    public int CoverWidth => Art.FromSteam ? 300 : 400; // a frame is wider than the cover: only its middle shows
}
sealed record LoudCard(ClipItem Clip, double Start, string When);

/// <summary>
/// The "New" look's own layout: search on top, games on the left, home, a list page per game, and the clip page with
/// one row under the video. Same clips, list, player and commands as the other looks; only where things sit differs.
/// </summary>
public partial class MainWindow
{
    /// <summary>What <see cref="ListHead"/> shows; read by the list's template.</summary>
    public static readonly DependencyProperty ListHeadProperty = DependencyProperty.Register("ListHead", typeof(object), typeof(MainWindow));

    bool _home = true;                      // the home page, rather than a list of clips
    bool _newArranged;                      // the clip list has the "New" rows
    (ControlTemplate, ItemsPanelTemplate, Style, DataTemplate, GroupStyle)? _cards; // the other looks' list
    Dictionary<string, GameArt> _art = new();
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    bool ClipOpen => PlayerView.Visibility == Visibility.Visible;

    // ================================================================== layout

    /// <summary>Puts every part where the current look wants it. Runs at start, after a change of look and around fullscreen.</summary>
    public void ArrangeLook()
    {
        bool on = App.NewLook, full = _fullscreen != null;
        static Visibility Show(bool v) => v ? Visibility.Visible : Visibility.Collapsed;
        if (!on && SettingsOpen) MoveSettingsToWindow();
        if (on != _newArranged) SwapList(on);

        // Library
        LibraryView.Margin = on ? new Thickness(264, 56, 8, 8) : new Thickness(8);
        TopGap.Height = new GridLength(on ? 0 : 8);
        TopBar.Visibility = ListHeader.Visibility = Show(!on);
        ClipPanel();

        // Player
        foreach (var e in new UIElement[] { PlayerHeader, PlayerControls, PlayerTopPanel, PlayerBottomPanel, VideoHalo }) e.Visibility = Show(!on && !full);
        TimelineArea.Visibility = Show(!full);
        InfoRow.Visibility = InfoExportLine.Visibility = Show(on && !full);
        PlayerView.Margin = new Thickness(0, on && !full ? 56 : 0, 0, 0);
        if (on) PlayerView.Background = null; // the panel on the left is behind it
        else PlayerView.SetResourceReference(Panel.BackgroundProperty, "Bg");
        Grid.SetRow(TimelineArea, on ? 3 : 2);
        TimelineArea.Margin = on ? new Thickness(20, 0, 20, 0) : new Thickness(30, 26, 30, 0);
        ExportPanel.Margin = new Thickness(8, on ? 8 : 0, 8, 8);
        Timeline.Flat = on;
        MixPanel.Width = on ? 190 : 150;
        foreach (var row in MixPanel.Children.OfType<DockPanel>())
        {
            row.Height = Timeline.RowHeight;
            row.Margin = new Thickness(0, row == MixPanel.Children[0] ? 0 : Timeline.RowGap, 0, 0);
            var db = row.Children.OfType<TextBlock>().First();
            db.Width = on ? 44 : 38;
            db.SetResourceReference(TextBlock.ForegroundProperty, on ? "Text" : "Subtle");
        }
        FitNew();

        CaptionButtons.Margin = new Thickness(0, on ? 11 : 13, 6, 0);
        NewHeader.Visibility = NewNav.Visibility = Show(on && !full);
        if (on) _statusTimer.Start(); else _statusTimer.Stop();
        if (on) { UpdateRecStatus(); BuildNav(); }
        ShowPage();
        FitVideo();
    }

    void SwapList(bool on)
    {
        _newArranged = on;
        _cards ??= (ClipGrid.Template, ClipGrid.ItemsPanel, ClipGrid.ItemContainerStyle, ClipGrid.ItemTemplate, ClipGrid.GroupStyle[0]);
        var (template, panel, row, item, group) = _cards.Value;
        ClipGrid.Template = on ? (ControlTemplate)FindResource("ClipListTemplate") : template;
        ClipGrid.ItemsPanel = on ? (ItemsPanelTemplate)FindResource("ClipListPanel") : panel;
        ClipGrid.ItemContainerStyle = on ? (Style)FindResource("ClipListRow") : row;
        ClipGrid.ItemTemplate = on ? (DataTemplate)FindResource("ClipRowTemplate") : item;
        ClipGrid.GroupStyle.Clear();
        ClipGrid.GroupStyle.Add(on ? new GroupStyle { HeaderTemplate = (DataTemplate)FindResource("NightHeaderTemplate"), ContainerStyle = group.ContainerStyle } : group);
        _gridScroll = null; // in the old template
        ClipGrid.Visibility = Visibility.Visible;
        HomePage.Visibility = Visibility.Collapsed;
        // Nights in one, calendar days in the others.
        ApplySort(_sort);
        foreach (var c in _items) c.RefreshSubtitle();
        RefreshDayLabels();
        if (_items.Count > 0) RefreshSidebar();
    }

    void MainPanel_SizeChanged(object sender, SizeChangedEventArgs e) => ClipPanel();

    /// <summary>The list scrolls right under the panel's rounded corners, so they have to cut it.</summary>
    void ClipPanel()
    {
        double r = ((CornerRadius)FindResource("PanelRadius")).TopLeft;
        MainPanel.Clip = App.NewLook ? new RectangleGeometry(new Rect(MainPanel.RenderSize), r, r) : null;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        FitNew();
    }

    /// <summary>What gives way in a small window: the button labels, the "More" panel, then the recorder status text.</summary>
    void FitNew()
    {
        bool on = App.NewLook, full = _fullscreen != null;
        double w = ActualWidth;
        bool more = on && !full && w >= 1180;
        MorePanel.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        InfoRow.Margin = new Thickness(82, 12, more ? 292 : 12, 8);
        if (on)
        {
            // The labels stay while they fit beside the controls and a readable name.
            double right = InfoButtonsWidth(true);
            InfoControls.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double free = w - InfoRow.Margin.Left - InfoRow.Margin.Right - InfoControls.DesiredSize.Width, left = InfoRoundButtons + 150;
            if (free < left + right) right = InfoButtonsWidth(false);
            // The controls are centred until one of the sides needs the room.
            InfoRow.ColumnDefinitions[0].MinWidth = Math.Clamp(free - right, 0, left);
            InfoRow.ColumnDefinitions[2].MinWidth = right;
        }
        RecText.Visibility = w >= 1240 ? Visibility.Visible : Visibility.Collapsed;
        SearchColumn.Width = new GridLength(Math.Clamp(w - 2 * 300, 300, 440));
        VideoStage.Margin = full ? new Thickness(0) : on ? new Thickness(78, 0, more ? 290 : 8, 0) : new Thickness(30, 14, 30, 0);
        PlaceNav();
    }

    /// <summary>The name's round buttons: 3 of 42 px, 10 apart, 18 after the name.</summary>
    const double InfoRoundButtons = 3 * 42 + 2 * 10 + 18;

    /// <summary>Shows or hides the labels of the two buttons on the right; returns the width all buttons there need.</summary>
    double InfoButtonsWidth(bool labels)
    {
        foreach (var b in new[] { InfoExport, InfoSave })
        {
            ((StackPanel)b.Content).Children[1].Visibility = labels ? Visibility.Visible : Visibility.Collapsed;
            b.Width = labels ? double.NaN : 42;
            b.Padding = new Thickness(labels ? 16 : 0, 0, labels ? 16 : 0, 0);
        }
        InfoButtons.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return InfoButtons.DesiredSize.Width;
    }

    void PlayerPart_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PlaceNav();
        FitName();
    }

    /// <summary>The name gives way, never the round buttons beside it: first "Sunday, 02:35" for "Sunday night, 02:35", then "…".</summary>
    void FitName()
    {
        if (_current == null) return;
        double room = InfoText.MaxWidth = Math.Max(0, InfoRow.ColumnDefinitions[0].ActualWidth - InfoRoundButtons);
        InfoTitle.Text = _current.RowName;
        InfoTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (InfoTitle.DesiredSize.Width > room) InfoTitle.Text = _current.ShortName;
    }

    /// <summary>With a clip open the panel on the left is a strip of icons as tall as the video and the row under it.</summary>
    void PlaceNav()
    {
        if (!App.NewLook) return;
        double below = ClipOpen ? PlayerView.RowDefinitions[3].ActualHeight + PlayerView.RowDefinitions[4].ActualHeight : 8;
        NewNav.Margin = new Thickness(8, 56, 0, below);
        NewNav.Width = ClipOpen ? 62 : 248;
        NewNav.Padding = ClipOpen ? new Thickness(2, 5, 2, 5) : new Thickness(5, 7, 5, 7);
        NavItems.Margin = new Thickness(ClipOpen ? 0 : 3, 3, ClipOpen ? 0 : 3, 3); // room for the focus ring
    }

    // ================================================================== pages

    /// <summary>Home or the list, whichever is current; typing in the search box always shows the list.</summary>
    void ShowPage()
    {
        if (!App.NewLook) return;
        bool home = _home && _search.Length == 0 && _items.Count > 0;
        HomePage.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        ClipGrid.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        if (home && ClipGrid.SelectedItems.Count > 0) ClipGrid.UnselectAll();
        ClipItem.MixedList = _search.Length > 0 || _gameFilter.Length == 0 || _gameFilter == FavKey;
        foreach (var c in _items) c.RefreshSubtitle();
        UpdateListHead();
        MarkNav();
        ScheduleViewUpdate();
    }

    void GoHome() => GoTo(() => { _home = true; _gameFilter = ""; });
    void GoToList(string filter) => GoTo(() => { _home = false; _gameFilter = filter; });

    void GoTo(Action change)
    {
        if (!LeaveSettings(reopen: false)) return;
        if (ClipOpen) CloseClip();
        change();
        SearchBox.Text = "";
        ClipGrid.UnselectAll();
        _view.Refresh();
        UpdateHeader();
        ShowPage();
        _gridScroll?.ScrollToTop();
        if (!_home) ClipGrid.Focus();
    }

    void UpdateListHead()
    {
        var shown = _view.Cast<ClipItem>().ToList();
        bool game = !ClipItem.MixedList;
        _art.TryGetValue(_gameFilter, out var art);
        SetValue(ListHeadProperty, new ListHead(
            _search.Length > 0 ? "Search results".T() : HeaderText.Text,
            shown.Count == 0 ? "" : "{0}, {1}".T((shown.Count == 1 ? "1 clip" : "{0} clips").T(shown.Count), ClipItem.FormatSize(shown.Sum(c => c.SizeBytes))),
            SortName(_sort).T(), game ? art?.Cover : null, game ? art?.Hero : null, art is { FromSteam: true }, shown.Count == 0));
    }

    static string SortName(string key) => key switch { "oldest" => "Oldest first", "longest" => "Longest first", "largest" => "Largest first", _ => "Newest first" };

    void SortMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var key in new[] { "newest", "oldest", "longest", "largest" })
        {
            var item = new MenuItem { Header = SortName(key).T(), FontWeight = key == _sort ? FontWeights.Bold : FontWeights.Normal };
            item.Click += (_, _) =>
            {
                // The other looks' sort tabs do the sorting; they stay in step.
                foreach (var tab in SortTabs.Children.OfType<RadioButton>()) if ((string)tab.Tag == key) tab.IsChecked = true;
                UpdateListHead();
            };
            menu.Items.Add(item);
        }
        Dispatcher.BeginInvoke(() => menu.IsOpen = true, DispatcherPriority.ContextIdle); // after the click handed focus back, as in MorePill_Click
    }

    // ================================================================== panel on the left

    const string AllId = "*", BackId = "<"; // no game can be called that: names are folders

    void BuildNav()
    {
        if (!App.NewLook) return;
        NavItems.Children.Clear();
        if (SettingsOpen) { BuildSettingsNav(); return; }
        int favorites = _items.Count(i => i.IsFavorite);
        NavItems.Children.Add(NavButton(NavIcon("IcoBack", true), "Back to clips".T(), null, BackId, () => CloseClip()));
        NavItems.Children.Add(NavButton(NavIcon("IcoHome", true), "Home".T(), null, "", GoHome));
        NavItems.Children.Add(NavButton(NavIcon("IcoGrid", true), "All clips".T(), Count(_items.Count), AllId, () => GoToList("")));
        NavItems.Children.Add(NavButton(NavIcon("IcoStar", true), "Favorites".T(), favorites > 0 ? Count(favorites) : "Star a clip to keep it here".T(), FavKey, () => GoToList(FavKey)));
        if (_items.Count > 0) NavItems.Children.Add(NavHeading("Games".T()));
        foreach (var g in Games())
        {
            _art.TryGetValue(g.Name, out var art);
            NavItems.Children.Add(NavButton(new Pic { Path = art?.Cover, Decode = 120, Align = AlignmentY.Center, Width = 42, Height = 42, CornerRadius = new CornerRadius(5) },
                g.Name, Count(g.Count), g.Name, () => GoToList(g.Name)));
        }
        MarkNav();
    }

    static string Count(int n) => (n == 1 ? "1 clip" : "{0} clips").T(n);

    static FrameworkElement NavIcon(string icon, bool box)
    {
        var b = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(5), Child = new Ico { Data = (Geometry)Application.Current.FindResource(icon) } };
        if (box) b.SetResourceReference(Border.BackgroundProperty, "Line");
        return b;
    }

    static TextBlock NavHeading(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 16, 8, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Subtle");
        return t;
    }

    /// <summary>Id is what <see cref="MarkNav"/> compares: a game, a page of the settings, "" for home.</summary>
    Button NavButton(FrameworkElement picture, string title, string? sub, string id, Action click)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub != null) text.Children.Add(new TextBlock { Text = sub, Style = (Style)FindResource("Muted"), FontSize = 13, Margin = new Thickness(0, 2, 0, 0) });
        var row = new DockPanel();
        row.Children.Add(picture);
        row.Children.Add(text);
        var b = new Button { Style = (Style)FindResource("NavBtn"), Content = row, DataContext = id, ToolTip = title };
        ToolTipService.SetIsEnabled(b, false); // only as icons (MarkNav)
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Lights the current entry; with a clip open only the icons fit.</summary>
    void MarkNav()
    {
        string? now = SettingsOpen ? _settingsPage!.Page
            : ClipOpen ? _current?.Game
            : _search.Length > 0 ? null
            : _home ? "" : _gameFilter.Length == 0 ? AllId : _gameFilter;
        foreach (UIElement e in NavItems.Children)
        {
            if (e is not Button b) { e.Visibility = ClipOpen ? Visibility.Collapsed : Visibility.Visible; continue; }
            if ((string)b.DataContext == BackId) b.Visibility = ClipOpen ? Visibility.Visible : Visibility.Collapsed;
            b.Tag = (string)b.DataContext == now ? "on" : null;
            var text = (StackPanel)((DockPanel)b.Content).Children[1];
            text.Visibility = ClipOpen ? Visibility.Collapsed : Visibility.Visible;
            ((TextBlock)text.Children[0]).SetResourceReference(TextBlock.ForegroundProperty, b.Tag != null ? "Accent" : "Text");
            b.Padding = new Thickness(0);
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            ToolTipService.SetIsEnabled(b, ClipOpen);
        }
        if (ClipOpen) NavScroll.ScrollToTop(); // the way back stays in the corner
        PlaceNav();
    }

    // ================================================================== home

    int _homeRun;

    /// <summary>Works out the home shelves and the games' pictures in the background, then shows what changed.</summary>
    async void RefreshHome()
    {
        if (!App.NewLook) return;
        BuildNav();
        if (_current != null) ShowClipInfo(_current); // a clip saved or renamed meanwhile belongs in "More"
        ShowPage();
        int run = ++_homeRun;
        var clips = _items.ToList();
        var thumbs = clips.GroupBy(c => c.Game).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.Created).Select(c => c.ThumbFile).ToList());
        var (art, loud) = await Task.Run(() =>
        {
            foreach (var c in clips) if (c.Shape == null && _index.CachedLevels(c.Clip) is { } l) c.SetLevels(l);
            return (thumbs.ToDictionary(t => t.Key, t => GameArt.Find(t.Key, t.Value)),
                Loudness.Top(clips.Where(c => c.Loudest != null && c.Duration > 0), 8, c => c.Loudest!.Value.Db, c => c.Created.AddSeconds(c.Loudest!.Value.Start - c.Duration)));
        });
        if (run != _homeRun || !App.NewLook) return; // a newer one is on its way

        bool artChanged = art.Count != _art.Count || art.Any(a => !_art.TryGetValue(a.Key, out var old) || old != a.Value);
        _art = art;
        if (artChanged) { BuildNav(); UpdateListHead(); }

        var nights = Core.Nights.Recent(clips, c => c.Clip).Take(13).Select(n =>
        {
            var c = n[0];
            string night = Core.Nights.NameOrDate(c.Created, DateTime.Now);
            return new NightCard(c, $"{c.Game}, {night}", "{0}, last one at {1}".T(Count(n.Count), c.Created.ToString("HH:mm")), $"{night}, {Count(n.Count)}");
        }).ToList();
        if (nights.Count > 0 && !nights[0].Equals(BigNight.DataContext)) BigNight.DataContext = nights[0];
        Put(Nights, nights.Skip(1).ToList());
        Put(Covers, Games().Where(g => _art.ContainsKey(g.Name)).Select(g => new CoverCard(g.Name, _art[g.Name])).ToList());
        Put(Loud, loud.Select(c => new LoudCard(c, c.Loudest!.Value.Start, Core.Nights.NameOrDate(c.Created, DateTime.Now) + c.Created.ToString(", HH:mm"))).ToList());
        LoudSection.Visibility = loud.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        static void Put<T>(ItemsControl shelf, List<T> cards)
        {
            // Unchanged: keep the pictures on screen instead of loading them again.
            if (shelf.ItemsSource is IEnumerable old && old.OfType<T>().SequenceEqual(cards)) return;
            shelf.ItemsSource = cards;
        }
    }

    /// <summary>The games, most clips first.</summary>
    List<GameEntry> Games() => _items.GroupBy(i => i.Game).Select(g => new GameEntry(g.Key, g.Count()))
        .OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    void Cover_Click(object sender, RoutedEventArgs e) => GoToList(((CoverCard)((FrameworkElement)sender).DataContext).Name);
    void Loud_Click(object sender, RoutedEventArgs e) { var l = (LoudCard)((FrameworkElement)sender).DataContext; OpenClip(l.Clip, at: l.Start); }

    void NightPlay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // the card around it opens the game
        if (BigNight.DataContext is NightCard n) OpenClip(n.Clip, play: true);
    }

    void Night_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not NightCard n) return;
        GoToList(n.Clip.Game);
        // An older night: scroll down to it. The latest is already at the top, under the game's name.
        if (_view.Groups is not { Count: > 0 } groups || Equals((groups[0] as CollectionViewGroup)?.Name, n.Clip.Day)) return;
        Dispatcher.BeginInvoke(() =>
        {
            _gridScroll ??= FindChild<ScrollViewer>(ClipGrid);
            if (_gridScroll != null && ClipGrid.ItemContainerGenerator.ContainerFromItem(groups.OfType<CollectionViewGroup>().First(g => Equals(g.Name, n.Clip.Day))) is FrameworkElement g)
                _gridScroll.ScrollToVerticalOffset(_gridScroll.VerticalOffset + g.TranslatePoint(new Point(0, 0), _gridScroll).Y);
        }, DispatcherPriority.Loaded);
    }

    void Shelf_Click(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        var shelf = (ScrollViewer)b.Tag;
        shelf.ScrollToHorizontalOffset(shelf.HorizontalOffset + int.Parse((string)b.CommandParameter) * shelf.ViewportWidth * 0.8);
    }

    // ================================================================== sound shapes in the list

    bool _measuring;

    /// <summary>Sound shapes for the rows on screen, one clip at a time. Measured once per clip, then read from the cache.</summary>
    async void LoadShapes()
    {
        if (_measuring || !App.NewLook) return;
        _measuring = true;
        try
        {
            while (App.NewLook && _view.Cast<ClipItem>().FirstOrDefault(c => c.InView && c.Shape == null && !c.NoShape && c.Duration > 0) is { } c)
            {
                if (await Task.Run(() => _index.EnsureLevelsAsync(c.Clip, _cts.Token)) is { } l) c.SetLevels(l);
                else c.NoShape = true; // no sound, or not readable: not again until the next start
            }
        }
        catch (OperationCanceledException) { }
        finally { _measuring = false; }
    }

    // ================================================================== recorder status

    void UpdateRecStatus()
    {
        var (text, color) = !RecorderRunning() ? ("Recorder is off".T(), "Subtle")
            : Updater.RecorderIsRecording() ? ("Recording".T(), "Bad")
            : Updater.RecorderIsBuffering() ? ("Saving the last {0} s".T(_settings.BufferSeconds), "Bad")
            : ("Paused".T(), "Subtle");
        if (RecText.Text == text) return;
        RecText.Text = text;
        RecStatus.ToolTip = text; // the text is hidden in a small window
        RecDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, color);
    }

    static bool RecorderRunning()
    {
        if (!Mutex.TryOpenExisting(@"Local\ReplayRecorder.Recorder", out var m)) return false;
        m.Dispose();
        return true;
    }

    // ================================================================== clip page

    List<ClipItem>? _queue; // Play all: what plays after this clip

    void PlayAll_Click(object sender, RoutedEventArgs e)
    {
        var clips = _view.Cast<ClipItem>().ToList();
        if (clips.Count == 0) return;
        OpenClip(clips[0], play: true);
        _queue = clips.Skip(1).ToList();
    }

    /// <summary>Play all: at the end of a clip (or of its trimmed part) the next one starts.</summary>
    void PlayNextInQueue()
    {
        if (_queue == null || _mpv == null || _current == null || !_mpv.Loaded) return;
        double end = _edit.EffectiveOut(Timeline.Duration);
        if (!_mpv.Ended && !(_edit.IsTrimmed(Timeline.Duration) && _mpv.Position >= end)) return;
        var rest = _queue.Where(_items.Contains).ToList();
        if (rest.Count == 0) { _queue = null; _mpv.SetPause(true); return; }
        OpenClip(rest[0], play: true);
        _queue = rest.Skip(1).ToList();
    }

    /// <summary>The row under the video and the "More" panel, for the clip just opened.</summary>
    void ShowClipInfo(ClipItem c)
    {
        if (!App.NewLook) return;
        FitNew(); // the labels may be in another language since
        FitName();
        InfoTitle.ToolTip = c.Title;
        InfoSub.Text = $"{c.Game}, {c.SizeText}";
        InfoStarIcon.Filled = c.IsFavorite;
        MoreTitle.Text = "More {0}".T(c.Game);
        var same = _items.Where(i => i.Game == c.Game).OrderByDescending(i => i.Created).ToList();
        if (MoreList.ItemsSource is not List<ClipItem> old || !old.SequenceEqual(same)) MoreList.ItemsSource = same;
        MoreList.SelectedItem = c;
        MoreList.ScrollIntoView(c);
        MarkNav();
    }

    void More_Click(object sender, RoutedEventArgs e) { if (ItemFrom(sender) is { } c) OpenClip(c); }
    void InfoStar_Click(object sender, RoutedEventArgs e) { if (_current != null) SetFavorite(new() { _current }, !_current.IsFavorite); }
    void InfoPreview_Click(object sender, RoutedEventArgs e) => TogglePreview();
    void InfoRename_Click(object sender, RoutedEventArgs e) => RenameCurrent();

    /// <summary>Renames the open clip, then opens it again: the player has to let go of the file for that.</summary>
    void RenameCurrent()
    {
        if (_current is not { } c) return;
        var added = RenameClip(c);
        if (added != null) OpenClip(added);
    }

    void InfoMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = ((Button)sender).ContextMenu;
        menu.PlacementTarget = (Button)sender;
        menu.Placement = PlacementMode.Top;
        App.TranslateTree(menu);
        Dispatcher.BeginInvoke(() => menu.IsOpen = true, DispatcherPriority.ContextIdle);
    }
}
