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

public partial class MainWindow : Window
{
    Settings _settings = Settings.Load();
    readonly ClipIndex _index;
    readonly ObservableCollection<ClipItem> _items = new();
    readonly ICollectionView _view;
    readonly CancellationTokenSource _cts = new();
    FileSystemWatcher? _watcher;
    readonly DispatcherTimer _rescanDebounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    string _gameFilter = ""; // "" = all clips, FavKey = favorites, else a game name
    const string FavKey = "\u0001favorites";
    string _search = "";

    // Player state
    MpvPlayer? _mpv;
    ClipItem? _current;
    ClipEdit _edit = new();
    bool _loadingClip;
    readonly DispatcherTimer _mixDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };

    readonly string? _openOnStart;

    public MainWindow(string? openOnStart = null)
    {
        _openOnStart = openOnStart;
        InitializeComponent();
        App.TranslateTree(this);
        ContentRendered += (_, _) => App.TranslateTree(this); // template parts exist only once shown
        _index = new ClipIndex(_settings.ClipsFolder);
        _view = CollectionViewSource.GetDefaultView(_items);
        _view.Filter = o => o is ClipItem c
            && (_gameFilter.Length == 0 || (_gameFilter == FavKey ? c.IsFavorite : c.Game == _gameFilter) || (App.NewLook && _search.Length > 0)) // New searches all clips
            && (_search.Length == 0 || (App.NewLook && c.RowName.Contains(_search, StringComparison.CurrentCultureIgnoreCase))
                                    || c.Title.Contains(_search, StringComparison.OrdinalIgnoreCase)
                                    || c.Game.Contains(_search, StringComparison.OrdinalIgnoreCase));
        ApplySort("newest");
        ClipGrid.ItemsSource = _view;

        _rescanDebounce.Tick += (_, _) => { _rescanDebounce.Stop(); SyncWithDisk(); };
        _mixDebounce.Tick += (_, _) => { _mixDebounce.Stop(); _mpv?.SetAudioGraph(AudioGraph()); };
        Timeline.SeekRequested += t => { _mpv?.Seek(t); UpdateTimeText(t); };
        // While dragging: just follow along. On release: save and start looping the new range.
        Timeline.TrimChanged += (i, o) => { _edit.In = i; _edit.Out = o; UpdateTrimText(); };
        Timeline.TrimCommitted += (i, o) => { _edit.In = i; _edit.Out = o; TrimEdited(); TogglePreview(true); };

        SourceInitialized += (_, _) => App.UseDarkTitleBar(this);
        Loaded += (_, _) =>
        {
            LoadLibrary();
            if (!_settings.SetupDone) { SetupWindow.Show(this); _settings = Settings.Load(); }
        };
        // Scrolling, resizing and filtering all change the scroll extent/offset: recheck which cards are near the viewport.
        ClipGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ViewportWidthChange != 0) FitGrid();
            ScheduleViewUpdate();
        }));
        Closing += (_, e) => { if (!LeaveSettings(reopen: false)) { e.Cancel = true; return; } FinishPendingDelete(); Shutdown(); };
        _undoTimer.Tick += (_, _) => FinishPendingDelete();
        PreviewKeyDown += OnPreviewKeyDown;
        _statusTimer.Tick += (_, _) => UpdateRecStatus();
        ArrangeLook();
    }

    // ================================================================== library

    void LoadLibrary()
    {
        EmptyHint.Text = "Press {0} in a game and the clip shows up here.".T(_settings.SaveClipHotkey);
        foreach (var c in _index.Scan()) _items.Add(new ClipItem(c));
        RefreshSidebar();
        WatchFolder();
        var fill = FillMetadataAsync(_items.ToList());
        _ = Task.Run(_index.CleanupThumbnails);
        _ = CheckForUpdateAsync();
        if (_openOnStart != null)
        {
            var target = _items.FirstOrDefault(i => string.Equals(i.Path, Path.GetFullPath(_openOnStart), StringComparison.OrdinalIgnoreCase));
            if (target != null) _ = fill.ContinueWith(_ => Dispatcher.Invoke(() => OpenClip(target)));
        }
    }

    /// <summary>Probes clips and creates thumbnails in the background, newest first.</summary>
    async Task FillMetadataAsync(List<ClipItem> items)
    {
        var tasks = items.Select(async item =>
        {
            try
            {
                if (_index.NeedsProbe(item.Clip)) await _index.ProbeAsync(item.Clip, _cts.Token);
                await _index.EnsureThumbnailAsync(item.Clip, _cts.Token);
                await Dispatcher.InvokeAsync(item.Refresh);
            }
            catch (OperationCanceledException) { }
        }).ToList();
        await Task.WhenAll(tasks);
        _index.SaveCache();
        Dispatcher.Invoke(RefreshSidebar);
    }

    void WatchFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.ClipsFolder);
            _watcher = new FileSystemWatcher(_settings.ClipsFolder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(() => { _rescanDebounce.Stop(); _rescanDebounce.Start(); });
            _watcher.Created += h; _watcher.Deleted += h;
            _watcher.Renamed += (s, e) => h(s, e); // the recorder writes .mp4.part, then renames to .mp4
        }
        catch (Exception ex) { Log.Warn($"Folder watch failed: {ex.Message}"); }
    }

    /// <summary>Adds new clips and drops deleted ones without reloading everything.</summary>
    void SyncWithDisk()
    {
        var onDisk = _index.Scan();
        var known = _items.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        var diskPaths = onDisk.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var gone in _items.Where(i => !diskPaths.Contains(i.Path)).ToList())
            _items.Remove(gone);
        var added = onDisk.Where(c => !known.ContainsKey(c.Path) && !IsPendingDelete(c.Path)).Select(c => new ClipItem(c)).ToList();
        foreach (var a in added) _items.Add(a);
        RefreshSidebar();
        if (added.Count > 0) _ = FillMetadataAsync(added);
    }

    void RefreshSidebar()
    {
        var games = Games();
        // The filtered game's last clip is gone: back to all clips.
        if (_gameFilter.Length > 0 && _gameFilter != FavKey && !games.Any(g => g.Name == _gameFilter)) { _gameFilter = ""; _home = true; _view.Refresh(); }
        BuildGamePills(games, _items.Count, _items.Count(i => i.IsFavorite));
        var newest = _items.Where(i => i.Created.Date == DateTime.Today).MaxBy(i => i.Created);
        foreach (var i in _items) i.IsNew = i == newest;

        long total = _items.Sum(i => i.SizeBytes);
        StorageText.Text = "{0} clips · {1}\n{2}".T(_items.Count, ClipItem.FormatSize(total), _settings.ClipsFolder);
        UpdateHeader();
        RefreshHome();
    }

    void UpdateHeader()
    {
        HeaderText.Text = _gameFilter.Length == 0 ? "All clips".T() : _gameFilter == FavKey ? "Favorites".T() : _gameFilter;
        var visible = _view.Cast<ClipItem>().ToList();
        int shown = visible.Count;
        CountText.Text = (shown == 1 ? "1 clip" : "{0} clips").T(shown) + (shown > 0 ? $" · {ClipItem.FormatSize(visible.Sum(c => c.SizeBytes))}" : "");
        UpdateDayGroups();
        ScheduleViewUpdate();
        EmptyState.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_items.Count > 0 && shown == 0)
        {
            EmptyHint.Text = (App.NewLook && _gameFilter == FavKey && _search.Length == 0 ? "Star a clip to keep it here" : "No clips match your filter.").T();
            ((TextBlock)EmptyState.Children[0]).Text = "Nothing here".T();
        }
    }

    string _sort = "newest";

    void ApplySort(string key)
    {
        _sort = key;
        // Newest/oldest: grouped under day headers. Longest/largest: one flat grid (days would scatter).
        bool byDay = key is "newest" or "oldest";
        _view.GroupDescriptions.Clear();
        if (byDay) _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ClipItem.Day)));
        if (ClipItem.GroupedByDay != byDay)
        {
            ClipItem.GroupedByDay = byDay;
            foreach (var c in _items) c.RefreshSubtitle();
        }
        _view.SortDescriptions.Clear();
        _view.SortDescriptions.Add(key switch
        {
            "oldest" => new SortDescription(nameof(ClipItem.Created), ListSortDirection.Ascending),
            "longest" => new SortDescription(nameof(ClipItem.Duration), ListSortDirection.Descending),
            "largest" => new SortDescription(nameof(ClipItem.SizeBytes), ListSortDirection.Descending),
            _ => new SortDescription(nameof(ClipItem.Created), ListSortDirection.Descending),
        });
    }

    void Sort_Checked(object sender, RoutedEventArgs e)
    {
        if (_view == null) return; // fires during InitializeComponent
        ApplySort((string)((FrameworkElement)sender).Tag);
        UpdateDayGroups();
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _search = SearchBox.Text.Trim();
        if (App.NewLook && _search.Length > 0 && ClipOpen) CloseClip(keepFocus: true); // the results take the clip's place
        _view.Refresh();
        UpdateHeader();
        ShowPage();
    }

    ClipItem? _pressed;

    // Nothing selected: a plain click opens the clip, and the corner circle (or Ctrl/Shift+click) starts selecting.
    // Anything selected (select mode): a plain click toggles the card instead.
    void ClipGrid_LeftDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = null;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        if (IsInCardButton(e.OriginalSource as DependencyObject)) return; // CardCheck_Down / Star_Down handle it
        if (ItemFrom(e.OriginalSource) is not ClipItem c) return;
        _pressed = c;
        e.Handled = true; // no ListBox selection
    }

    void ClipGrid_LeftUp(object sender, MouseButtonEventArgs e)
    {
        var c = _pressed;
        _pressed = null;
        if (c == null || ItemFrom(e.OriginalSource) != c) return;
        e.Handled = true;
        if (ClipGrid.SelectedItems.Count == 0) OpenClip(c);
        else if (ClipGrid.SelectedItems.Contains(c)) ClipGrid.SelectedItems.Remove(c);
        else ClipGrid.SelectedItems.Add(c);
    }

    static bool IsInCardButton(DependencyObject? d)
    {
        for (; d != null && d is not ListBoxItem; d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { Name: "check" or "star" }) return true;
        return false;
    }

    void ClipGrid_KeyDown(object sender, KeyEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (e.Key == Key.Enter && sel.Count == 1) { OpenClip(sel[0]); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteClips(sel); e.Handled = true; }
        else if (e.Key == Key.Escape) { ClipGrid.UnselectAll(); e.Handled = true; }
        else if (e.Key == Key.F2 && sel.Count == 1) { RenameClip(sel[0]); e.Handled = true; }
    }

    static ClipItem? ItemFrom(object source) =>
        (source as FrameworkElement)?.DataContext as ClipItem
        ?? ((source as FrameworkContentElement)?.DataContext as ClipItem);

    ClipItem? _contextItem;

    void ClipGrid_RightDown(object sender, MouseButtonEventArgs e)
    {
        // Right-click on a selected card keeps the selection (act on all of it); on another card, select just that one.
        _contextItem = ItemFrom(e.OriginalSource);
        if (_contextItem != null && !ClipGrid.SelectedItems.Contains(_contextItem)) ClipGrid.SelectedItem = _contextItem;
    }

    void ClipGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ItemFrom(e.OriginalSource) == null) { e.Handled = true; return; } // right-click on empty space: no menu
        int n = ClipGrid.SelectedItems.Count;
        CtxOpen.Visibility = CtxRename.Visibility = n == 1 ? Visibility.Visible : Visibility.Collapsed;
        bool allFav = ClipGrid.SelectedItems.Cast<ClipItem>().All(c => c.IsFavorite);
        CtxFav.Header = (allFav ? "Remove from favorites" : "Add to favorites").T();
        CtxExport.Header = (n == 1 ? "Export for Discord" : "Export {0} clips for Discord").T(n);
        CtxDelete.Header = (n == 1 ? "Delete" : "Delete {0} clips").T(n);
    }

    void CtxOpen_Click(object sender, RoutedEventArgs e) { if (Selected() is [var c]) OpenClip(c); }
    void CtxSelectDay_Click(object sender, RoutedEventArgs e) { if (_contextItem != null) SelectDay(_contextItem.Day, toggle: false); }

    // ================================================================== selection

    /// <summary>Selected clips, newest first.</summary>
    List<ClipItem> Selected() => ClipGrid.SelectedItems.Cast<ClipItem>().OrderByDescending(c => c.Created).ToList();

    void ClipGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionUi();

    void UpdateSelectionUi()
    {
        var sel = Selected();
        ClipGrid.Tag = sel.Count > 1 ? "multi" : null;
        bool busy = _batchCts != null;
        SelectionBar.Visibility = sel.Count > 0 || busy || _batchPaths != null ? Visibility.Visible : Visibility.Collapsed;
        SelectionText.Text = (sel.Count == 1 ? "1 clip selected" : "{0} clips selected").T(sel.Count);
        SelectionDetail.Text = sel.Count == 0 ? "" :
            "{0}  ·  {1} total".T(ClipItem.FormatSize(sel.Sum(c => c.SizeBytes)), TrimTimeline.Fmt(sel.Sum(c => c.Duration)));
        SelOpenBtn.Visibility = sel.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        SelExportBtn.IsEnabled = sel.Count > 0 && !busy;
        UpdateDayGroups();
    }

    /// <summary>Header text and select state for every day group currently shown.</summary>
    void UpdateDayGroups()
    {
        if (_view.Groups == null) return;
        var selected = ClipGrid.SelectedItems.Cast<ClipItem>().ToHashSet();
        foreach (CollectionViewGroup g in _view.Groups)
        {
            if (g.Name is not DayGroup day) continue;
            var clips = g.Items.Cast<ClipItem>().ToList();
            day.Summary = Count(clips.Count) + (App.NewLook ? "" : $" · {ClipItem.FormatSize(clips.Sum(c => c.SizeBytes))}");
            int n = clips.Count(selected.Contains);
            day.State = n == 0 ? 0 : n == clips.Count ? 2 : 1;
        }
    }

    void DayHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CollectionViewGroup { Name: DayGroup day }) SelectDay(day, toggle: true);
        e.Handled = true;
    }

    /// <summary>Adds the day's clips to the selection; with toggle, a fully selected day is unselected instead.</summary>
    void SelectDay(DayGroup day, bool toggle)
    {
        var clips = _view.Cast<ClipItem>().Where(c => c.Day == day).ToList();
        bool unselect = toggle && clips.All(ClipGrid.SelectedItems.Contains);
        foreach (var c in clips)
        {
            if (unselect) ClipGrid.SelectedItems.Remove(c);
            else if (!ClipGrid.SelectedItems.Contains(c)) ClipGrid.SelectedItems.Add(c);
        }
        ClipGrid.Focus();
    }

    void CardCheck_Down(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ClipItem c) return;
        if (ClipGrid.SelectedItems.Contains(c)) ClipGrid.SelectedItems.Remove(c);
        else ClipGrid.SelectedItems.Add(c);
        e.Handled = true; // don't let the card click reset the selection to just this one
    }

    void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        ClipGrid.UnselectAll();
        if (_batchCts == null) { _batchPaths = null; BatchPanel.Visibility = Visibility.Collapsed; UpdateSelectionUi(); }
    }

    void SelOpen_Click(object sender, RoutedEventArgs e) { if (Selected() is [var c]) OpenClip(c); }

    void SelShow_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 1) { ShowInFolder(sel[0].Path); return; }
        // Explorer can only pre-select one file per window: open each game folder once.
        foreach (var folder in sel.GroupBy(c => Path.GetDirectoryName(c.Path)).Take(5))
            ShowInFolder(folder.First().Path);
    }

    void SelCopy_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var files = new System.Collections.Specialized.StringCollection();
        files.AddRange(sel.Select(c => c.Path).ToArray());
        Clipboard.SetFileDropList(files);
        SelectionDetail.Text = (sel.Count == 1 ? "Copied 1 file: paste with Ctrl+V" : "Copied {0} files: paste with Ctrl+V").T(sel.Count);
    }

    void SelDelete_Click(object sender, RoutedEventArgs e) => DeleteClips(Selected());

    // ================================================================== favorites, rename

    void Star_Down(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem c) SetFavorite(new() { c }, !c.IsFavorite);
        e.Handled = true; // not a click on the card
    }

    void CtxFav_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        SetFavorite(sel, !sel.All(c => c.IsFavorite));
    }

    void SetFavorite(List<ClipItem> clips, bool favorite)
    {
        foreach (var c in clips)
        {
            var edit = ClipEdits.Get(c.Path);
            edit.Favorite = favorite;
            ClipEdits.Set(c.Path, edit);
            if (_current == c) _edit.Favorite = favorite; // the player saves its copy on every trim
            c.IsFavorite = favorite;
        }
        if (_current != null) InfoStarIcon.Filled = _current.IsFavorite;
        if (_gameFilter == FavKey) _view.Refresh();
        RefreshSidebar();
    }

    void CtxRename_Click(object sender, RoutedEventArgs e) { if (Selected() is [var c]) RenameClip(c); }

    /// <summary>The clip under its new name; null if nothing was renamed.</summary>
    ClipItem? RenameClip(ClipItem c)
    {
        var name = RenameDialog.Ask(this, c.Title);
        if (name == null || name == c.Title) return null;
        var target = Path.Combine(Path.GetDirectoryName(c.Path)!, name + ".mp4");
        if (File.Exists(target) && !string.Equals(target, c.Path, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "There is already a clip called \"{0}\" in this folder.".T(name), "Rename clip".T(), MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (_current == c) CloseClip();
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(c.Path, target); break; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(100); } // the player may still be letting go of it
            catch (Exception ex)
            {
                MessageBox.Show(this, "Couldn't rename the clip: {0}".T(ex.Message), "Rename clip".T(), MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }
        ClipEdits.Move(c.Path, target);
        _index.Renamed(c.Path, target);
        Log.Info($"Renamed {c.Path} -> {target}");
        SyncWithDisk();
        return _items.FirstOrDefault(i => string.Equals(i.Path, target, StringComparison.OrdinalIgnoreCase));
    }

    // ================================================================== hover scrub

    void Thumb_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ClipItem c } fe || fe.ActualWidth <= 0) return;
        if (c.Storyboard == null) { RequestStoryboard(c); return; }
        c.Scrub(e.GetPosition(fe).X / fe.ActualWidth);
    }

    void Thumb_MouseLeave(object sender, MouseEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem c) c.EndScrub();
    }

    async void RequestStoryboard(ClipItem c)
    {
        if (c.StoryboardRequested) return;
        c.StoryboardRequested = true;
        try
        {
            c.StoryboardPath ??= await _index.EnsureStoryboardAsync(c.Clip, _cts.Token);
            if (c.StoryboardPath != null && c.InView) c.SetStoryboard(c.StoryboardPath);
        }
        catch (OperationCanceledException) { }
        finally { c.StoryboardRequested = c.StoryboardPath == null; } // a failed clip isn't retried on every mouse move
    }

    // ================================================================== what's on screen

    bool _viewUpdatePending;
    ScrollViewer? _gridScroll;

    /// <summary>Cards fill the width: as many columns of 260 px or more as fit, 18 px apart (each card carries its gap).</summary>
    // While the user drags a window edge the cards only re-wrap: refitting them (~50 ms) and loading the
    // thumbnails that come into view made the edge lag behind the mouse. Both happen once the drag ends.
    bool _sizing;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        source.AddHook(SizingHook);
        source.AddHook(SnapHook); // MainWindow.Chrome.cs
    }

    IntPtr SizingHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;
        if (msg == WM_ENTERSIZEMOVE) _sizing = true;
        else if (msg == WM_EXITSIZEMOVE) { _sizing = false; FitGrid(); ScheduleViewUpdate(); }
        return IntPtr.Zero;
    }

    void FitGrid(bool force = false)
    {
        if (_sizing && !force) return;
        // The width the cards really get: the first day's panel (every day's is as wide).
        if (FindChild<WrapPanel>(ClipGrid) is not { ActualWidth: > 0 } panel) return;
        const double gap = 18, min = 260;
        double w = panel.ActualWidth;
        int cols = Math.Max(2, (int)(w / (min + gap)));
        double tile = Math.Floor(w / cols - gap);
        if (tile == ClipItem.TileWidth && !force) return;
        ClipItem.SetTileWidth(tile, ((CornerRadius)FindResource("ThumbRadius")).TopLeft);
    }

    void ScheduleViewUpdate()
    {
        if (_viewUpdatePending || _sizing) return;
        _viewUpdatePending = true;
        Dispatcher.BeginInvoke(() => { _viewUpdatePending = false; UpdateInView(); }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Marks cards within one screen of the viewport (only those decode their images) and shows the
    /// sticky header for the day at the top once that day's own header has scrolled out of view.
    /// </summary>
    void UpdateInView()
    {
        _gridScroll ??= FindChild<ScrollViewer>(ClipGrid);
        if (_gridScroll == null || !ClipGrid.IsVisible) return;
        FitGrid(); // also covers the first layout, before which there is no panel to measure
        double h = _gridScroll.ViewportHeight;
        var near = new HashSet<ClipItem>();
        CollectionViewGroup? current = null;
        double currentTop = double.NegativeInfinity;
        Walk(_gridScroll);
        foreach (var item in _items) item.InView = near.Contains(item);
        LoadShapes();
        if (App.NewLook) { StickyHeader.Visibility = Visibility.Collapsed; return; }

        // Switch once the real header has scrolled up to where the sticky copy sits, so the text doesn't hop.
        bool sticky = current != null && currentTop <= StickyContent.Margin.Top;
        StickyHeader.Visibility = sticky ? Visibility.Visible : Visibility.Collapsed;
        // Aurora only: the clips fade out under the sticky header (the content only, not the scrollbar)
        if (FindChild<ScrollContentPresenter>(_gridScroll) is { } content)
            content.OpacityMask = sticky && TryFindResource("StickyFade") is System.Windows.Media.Brush ? StickyFade(currentTop) : null;
        if (sticky) StickyContent.Content = current;

        void Walk(DependencyObject d)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
                if (child is ListBoxItem { DataContext: ClipItem ci } lbi)
                {
                    double y = lbi.TranslatePoint(new Point(0, 0), _gridScroll).Y;
                    if (y + lbi.ActualHeight > -h && y < 2 * h) near.Add(ci);
                    continue; // nothing to find inside a card
                }
                if (child is GroupItem { DataContext: CollectionViewGroup g } gi)
                {
                    double y = gi.TranslatePoint(new Point(0, 0), _gridScroll).Y;
                    if (y <= 0 && y > currentTop) { current = g; currentTop = y; }
                }
                Walk(child);
            }
        }
    }

    /// <summary>
    /// The clips fade out under the sticky header. When it first sticks the clips start right below it
    /// (StickyFadeStart), so the fade ends there and cuts nothing off; over the next few px of scrolling it
    /// slides down to StickyFadeEnd, leaving the header room.
    /// </summary>
    System.Windows.Media.Brush StickyFade(double groupTop)
    {
        double start = (double)FindResource("StickyFadeStart"), end = (double)FindResource("StickyFadeEnd");
        double bottom = Math.Min(end, start + (StickyContent.Margin.Top - groupTop));
        var brush = new System.Windows.Media.LinearGradientBrush(new System.Windows.Media.GradientStopCollection
        {
            new(System.Windows.Media.Colors.Transparent, 0), new(System.Windows.Media.Colors.Transparent, Math.Max(0, (bottom - 28) / bottom)), new(System.Windows.Media.Colors.Black, 1),
        }, new Point(0, 0), new Point(0, bottom)) { MappingMode = System.Windows.Media.BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_settings.ClipsFolder);
        Process.Start(new ProcessStartInfo(_settings.ClipsFolder) { UseShellExecute = true });
    }

    static void ShowInFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    /// <summary>Asks, then hides the clips behind the Undo bar; false if the user said no.</summary>
    bool DeleteClips(List<ClipItem> clips)
    {
        if (clips.Count == 0) return false;
        string what = clips.Count == 1 ? $"\"{clips[0].Clip.FileName}\"" :
            "{0} clips ({1})".T(clips.Count, ClipItem.FormatSize(clips.Sum(c => c.SizeBytes)));
        int favs = clips.Count(c => c.IsFavorite);
        string favNote = favs == 0 ? "" : (clips.Count == 1 ? "\n\nThis clip is a favorite." : "\n\n{0} of them are favorites.").T(favs);
        var r = MessageBox.Show(this, (clips.Count == 1 ? "Delete {0}?{1}\n\nIt's deleted for good, not moved to the Recycle Bin." : "Delete {0}?{1}\n\nThey're deleted for good, not moved to the Recycle Bin.").T(what, favNote),
            (clips.Count == 1 ? "Delete clip" : "Delete clips").T(), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (r != MessageBoxResult.OK) return false;

        FinishPendingDelete(); // an earlier batch still waiting goes now
        if (_current != null && clips.Contains(_current)) CloseClip(); // mpv must release the file first
        // Hidden at once; the files only go when the Undo bar runs out (or the library closes).
        foreach (var c in clips) _items.Remove(c);
        _pendingDelete = clips;
        RefreshSidebar();
        UndoText.Text = clips.Count == 1 ? "Deleted {0}".T(clips[0].Title) : "Deleted {0} clips".T(clips.Count);
        UndoBar.Visibility = Visibility.Visible;
        _undoTimer.Stop();
        _undoTimer.Start();
        return true;
    }

    List<ClipItem>? _pendingDelete;
    readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    bool IsPendingDelete(string path) => _pendingDelete?.Any(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)) == true;

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        _undoTimer.Stop();
        UndoBar.Visibility = Visibility.Collapsed;
        if (_pendingDelete is not { } clips) return;
        _pendingDelete = null;
        foreach (var c in clips) _items.Add(c); // the view sorts them back into place
        RefreshSidebar();
        Log.Info($"Undid deleting {clips.Count} clip(s)");
    }

    /// <summary>Deletes the clips waiting behind the Undo bar, for good.</summary>
    void FinishPendingDelete()
    {
        _undoTimer.Stop();
        UndoBar.Visibility = Visibility.Collapsed;
        if (_pendingDelete is not { } clips) return;
        _pendingDelete = null;
        var failed = new List<ClipItem>();
        foreach (var c in clips)
        {
            try { File.Delete(c.Path); }
            catch (Exception ex) { failed.Add(c); Log.Warn($"Delete failed for {c.Path}: {ex.Message}"); continue; }
            ClipEdits.Remove(c.Path);
            Log.Info($"Deleted: {c.Path}");
        }
        _ = Task.Run(_index.CleanupThumbnails);
        if (failed.Count == 0) return;
        foreach (var c in failed) _items.Add(c); // still on disk: show them again
        RefreshSidebar();
        if (IsVisible)
            MessageBox.Show(this, (failed.Count == 1 ? "Couldn't delete 1 clip (open in another app?)." : "Couldn't delete {0} clips (open in another app?).").T(failed.Count),
                "Delete clips".T(), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ================================================================== updates

    UpdateInfo? _update;

    async Task CheckForUpdateAsync()
    {
        VersionText.Text = "Version {0}".T(Updater.Current);
        SettingsBtn.ToolTip = "Settings (version {0})".T(Updater.Current);
        if (Updater.JustUpdatedFrom("library") is { } from)
        {
            UpdateTitle.Text = "Updated ✓".T();
            UpdateText.Text = "You're now on version {0} (was {1}).".T(Updater.Current, from);
            UpdateText.Margin = new Thickness(0, 2, 0, 0);
            UpdateBtn.Visibility = Visibility.Collapsed;
            UpdatePanel.Visibility = Visibility.Visible;
            _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => Dispatcher.Invoke(() =>
            {
                if (_update == null) UpdatePanel.Visibility = Visibility.Collapsed;
            }));
            _ = WhatsNewWindow.ShowAsync(this, Updater.Current);
        }
        _update = await Updater.CheckAsync(_cts.Token);
        if (_update == null) return;
        UpdateTitle.Text = "Update available".T();
        UpdateText.Text = "Version {0} is ready (you have {1}). Takes a few seconds; your clips and settings stay.".T(_update.Version, Updater.Current);
        UpdateText.Margin = new Thickness(0, 2, 0, 8);
        UpdateBtn.Visibility = Visibility.Visible;
        UpdatePanel.Visibility = Visibility.Visible;
        if (((App)Application.Current).UpdateNow) Update_Click(this, new RoutedEventArgs());
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_update == null) return;
        if (_exportCts != null || _batchCts != null)
        {
            UpdateText.Text = "Wait for the export to finish, then update.".T();
            return;
        }
        if (Updater.RecorderIsRecording()) // the installer closes the recorder, which would cut the recording off
        {
            UpdateText.Text = "Stop the full recording first, then install the update.".T();
            return;
        }
        UpdateBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(f => UpdateBtnText.Text = "Downloading… {0:P0}".T(f));
            var file = await Updater.DownloadAsync(_update, progress, _cts.Token);
            UpdateBtnText.Text = "Installing…".T();
            UpdateText.Text = "Replay Recorder will close and reopen by itself in a few seconds.".T();
            await Task.Delay(1500); // long enough to read
            Updater.Install(file, reopenLibrary: true); // invisible: closes both apps, installs, reopens them
            Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("Update failed", ex);
            UpdateText.Text = "Update failed: {0}".T(ex.Message);
            UpdateBtnText.Text = "Try again".T();
            UpdateBtn.IsEnabled = true;
        }
    }

    // ================================================================== settings

    SettingsUi.SettingsWindow? _settingsWindow;

    public void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        if (App.NewLook) OpenSettingsPage(_settingsPage?.Page ?? "Instant replay");
        else ShowSettingsWindow();
    }

    /// <param name="draft">Unsaved values from the settings page of the "New" look.</param>
    void ShowSettingsWindow(Settings? draft = null)
    {
        _settingsWindow = new SettingsUi.SettingsWindow(draft) { Owner = this };
        bool saved = _settingsWindow.ShowDialog() == true;
        _settingsWindow = null;
        FitGrid(force: true); // the Look may have changed the thumbnail corners
        if (saved) SettingsSaved();
        else if (draft != null && App.NewLook) OpenSettingsPage("Look"); // cancelled: back where it was picked
    }

    void SettingsSaved()
    {
        var oldRoot = _settings.ClipsFolder;
        _settings = Settings.Load();
        EmptyHint.Text = "Press {0} in a game and the clip shows up here.".T(_settings.SaveClipHotkey);
        if (!string.Equals(oldRoot, _settings.ClipsFolder, StringComparison.OrdinalIgnoreCase))
        {
            // Different clips folder: simplest correct thing is a fresh start of the library.
            ((App)Application.Current).Restart();
            return;
        }
        if (Lang.Use(_settings.Language))
        {
            RefreshLanguage();
            if (_settingsPage is { Page: var page }) { CloseSettingsPage(); OpenSettingsPage(page); } // its lists are filled in the old language
        }
        RefreshSidebar();
    }

    /// <summary>Switches every open window to the language just saved, without a restart.</summary>
    void RefreshLanguage()
    {
        foreach (Window w in Application.Current.Windows) App.TranslateTree(w);
        foreach (var c in _items) c.RefreshSubtitle();
        RefreshDayLabels();
        UpdateSelectionUi();
        VersionText.Text = "Version {0}".T(Updater.Current);
        SettingsBtn.ToolTip = "Settings (version {0})".T(Updater.Current);
        if (_current != null) UpdateTrimText();
    }

    void RefreshDayLabels()
    {
        if (_view.Groups != null) foreach (CollectionViewGroup g in _view.Groups) (g.Name as DayGroup)?.RefreshLabel();
    }

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    void Shutdown()
    {
        _exportCts?.Cancel();
        _batchCts?.Cancel();
        _cts.Cancel();
        _watcher?.Dispose();
        _mpv?.Dispose();
        _index.SaveCache();
    }
}
