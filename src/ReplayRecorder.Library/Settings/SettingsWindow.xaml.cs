using System.Windows;
using System.Windows.Controls;
using ReplayRecorder.Core;

namespace ReplayRecorder.Library.SettingsUi;

/// <summary>The settings window of the Modern and Classic looks. What the settings do: <see cref="SettingsForm"/>.</summary>
public partial class SettingsWindow : Window
{
    readonly SettingsForm _form;

    /// <param name="draft">Unsaved values from the "New" look's settings page, when another look was picked there.</param>
    public SettingsWindow(Settings? draft = null)
    {
        InitializeComponent();
        ShowActivated = !Paths.IsTestProfile;
        App.TranslateTree(this);
        ContentRendered += (_, _) => App.TranslateTree(this); // template parts exist only once shown
        foreach (var t in new[] { SubGame, SubMic }) t.Text = t.Text.ToUpper(Lang.Culture);
        NavList.SelectedIndex = draft == null ? 0 : NavList.Items.Count - 1; // first page, or the one with the look
        SourceInitialized += (_, _) => App.UseDarkTitleBar(this);
        _form = new SettingsForm(this, draft);
        Closed += (_, _) => _form.Stop(saved: DialogResult == true);
    }

    void Save_Click(object sender, RoutedEventArgs e) { if (_form.Save()) DialogResult = true; }
    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    // ---- own title bar (WindowChrome in the XAML), as in the main window
    void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    /// <summary>A maximised window hangs over the screen edges by its resize frame; pad it back in.</summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxBtn.Content = max ? "\uE923" : "\uE922";
        MaxBtn.ToolTip = (max ? "Restore" : "Maximize").T();
    }

    /// <summary>Section menu: shows only the chosen section. Each heading (x:Name "Sec...") starts a page that runs to the next heading.</summary>
    void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not ListBoxItem { Tag: string page }) return;
        string current = "";
        foreach (FrameworkElement el in Pages.Children)
        {
            if (el.Name.StartsWith("Sec")) current = el.Name;
            el.Visibility = current == page ? Visibility.Visible : Visibility.Collapsed;
        }
        Scroller.ScrollToTop();
    }
}
