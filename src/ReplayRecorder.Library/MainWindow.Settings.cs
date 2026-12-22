using System.Windows;
using ReplayRecorder.Core;

namespace ReplayRecorder.Library;

/// <summary>The settings as a page inside the window ("New" look); the other looks open SettingsWindow.</summary>
public partial class MainWindow
{
    SettingsUi.SettingsPage? _settingsPage;
    (ClipItem Clip, double At)? _clipBefore; // open when the settings were; reopened at the same spot
    bool SettingsOpen => _settingsPage != null;

    void OpenSettingsPage(string page)
    {
        if (_settingsPage != null) { _settingsPage.Show(page); MarkNav(); return; }
        _clipBefore = null;
        if (ClipOpen)
        {
            var before = _current is { } c ? (c, Timeline.Position) : ((ClipItem, double)?)null;
            CloseClip();
            _clipBefore = before;
        }
        _settingsPage = new SettingsUi.SettingsPage(page, _items.OrderByDescending(c => c.Created).FirstOrDefault(c => c.Shape != null && c.Game != "Discord") ?? _items.MaxBy(c => c.Created));
        _settingsPage.Saved += SettingsSaved;
        SettingsHost.Child = _settingsPage;
        SettingsHost.Visibility = Visibility.Visible;
        LibraryView.Visibility = Visibility.Hidden; // out of the way of Tab and shortcuts too
        BuildNav();
        _settingsPage.Focus();
    }

    /// <summary>Back to the clips. Asks about unsaved changes; false when the user wants to stay.</summary>
    /// <param name="reopen">Return to the clip that was open before.</param>
    bool LeaveSettings(bool reopen = true)
    {
        if (_settingsPage is not { } page) return true;
        if (page.Form.Dirty)
        {
            var answer = MessageBox.Show(this, "Save your changes?".T(), "Settings".T(), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.No) page.Form.Undo();
            else
            {
                if (!page.Save()) return false;
                CloseSettingsPage();
                SettingsSaved();
            }
        }
        CloseSettingsPage();
        if (reopen && _clipBefore is { } before && _items.Contains(before.Clip)) OpenClip(before.Clip, before.At);
        else { ShowPage(); ClipGrid.Focus(); }
        _clipBefore = null;
        return true;
    }

    /// <summary>Searching looks through the clips, so it leaves the settings.</summary>
    void NewSearch_Focus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (SettingsOpen) Dispatcher.BeginInvoke(() => { if (LeaveSettings(reopen: false)) NewSearch.Focus(); else _settingsPage!.Focus(); });
    }

    void CloseSettingsPage()
    {
        if (_settingsPage is not { } page) return;
        _settingsPage = null;
        page.Form.Stop(saved: true); // saved or undone by now
        SettingsHost.Child = null;
        SettingsHost.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        BuildNav();
    }

    /// <summary>Another look was picked on the page, and that look has no page: its settings window carries on with the same unsaved values.</summary>
    void MoveSettingsToWindow()
    {
        var draft = _settingsPage!.Form.Draft();
        CloseSettingsPage();
        Dispatcher.BeginInvoke(() => ShowSettingsWindow(draft));
    }

    void BuildSettingsNav()
    {
        NavItems.Children.Add(NavButton(NavIcon("IcoBack", true), "Back to clips".T(), null, "", () => LeaveSettings()));
        NavItems.Children.Add(NavHeading("Settings".T()));
        foreach (var (title, icon) in SettingsUi.SettingsPage.All)
            NavItems.Children.Add(NavButton(NavIcon(icon, false), title.T(), null, title, () => OpenSettingsPage(title)));
        NavItems.Children.Add(NavHeading("Version {0}".T(Updater.Current)));
        MarkNav();
    }
}
