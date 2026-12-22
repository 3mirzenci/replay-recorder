using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReplayRecorder.Core;

namespace ReplayRecorder.Library.SettingsUi;

/// <summary>The settings as a page of the library window ("New" look). What the settings do: <see cref="SettingsForm"/>.</summary>
public partial class SettingsPage : UserControl
{
    /// <summary>The pages in menu order, with their icons.</summary>
    internal static readonly (string Title, string Icon)[] All =
    {
        ("Instant replay", "IcoPlay"), ("Video", "IcoFull"), ("Sound", "IcoSound"), ("Folders and storage", "IcoFolder"), ("Look", "IcoDrop"), ("General", "IcoSettings"),
    };

    internal SettingsForm Form { get; }
    public string Page { get; private set; } = "";
    public event Action? Saved;

    /// <param name="sample">The clip shown on the Look page, if there is one.</param>
    internal SettingsPage(string page, ClipItem? sample)
    {
        InitializeComponent();
        DataContext = sample;
        if (sample == null) SampleRow.Visibility = Visibility.Collapsed;
        App.TranslateTree(this);
        Form = new SettingsForm(this);
        Form.Changed += () => SaveBar.Visibility = Form.Dirty ? Visibility.Visible : Visibility.Collapsed;
        int names = GamesBox.Text.Split('\n').Count(l => l.Contains('='));
        NamesBtn.Content = "Edit {0} names".T(names);
        Show(page);
    }

    public void Show(string page)
    {
        Page = page;
        foreach (FrameworkElement p in Pages.Children) p.Visibility = (string)p.Tag == page ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
    }

    void Save_Click(object sender, RoutedEventArgs e) { if (Save()) Saved?.Invoke(); }
    void Undo_Click(object sender, RoutedEventArgs e) => Form.Undo();

    internal bool Save()
    {
        if (!Form.Save()) return false;
        SaveBar.Visibility = Visibility.Collapsed;
        return true;
    }

    void Names_Click(object sender, RoutedEventArgs e)
    {
        NamesPanel.Visibility = NamesPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (NamesPanel.IsVisible) Dispatcher.BeginInvoke(() => { NamesPanel.BringIntoView(); GamesBox.Focus(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Lists and boxes get narrower in a small window, so the names beside them keep their room.</summary>
    void Page_SizeChanged(object sender, SizeChangedEventArgs e) => Resources["ControlWidth"] = Math.Clamp(ActualWidth - 460, 200, 380);
}

/// <summary>A look as a small drawing: no clip pictures, so there is nothing private to ship.</summary>
sealed class LookTile : FrameworkElement
{
    public static readonly DependencyProperty LookProperty = DependencyProperty.Register(nameof(Look), typeof(string), typeof(LookTile), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Look { get => (string)GetValue(LookProperty); set => SetValue(LookProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        void Box(string color, double x, double y, double bw, double bh, double r = 2) =>
            dc.DrawRoundedRectangle((Brush)new BrushConverter().ConvertFromString(color)!, null, new Rect(x, y, bw, bh), r, r);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 8, 8));
        switch (Look)
        {
            case "new": // panel of games, one wide picture, a row of covers
                Box("#000000", 0, 0, w, h);
                Box("#2A2A2E", 62, 4, 56, 7, 3.5);
                Box("#161618", 4, 15, 34, h, 4); Box("#161618", 42, 15, w - 46, h, 4);
                for (int i = 0; i < 5; i++) { Box("#3A3A3F", 8, 21 + i * 12, 8, 8); Box("#3A3A3F", 19, 23.5 + i * 12, 14, 3, 1.5); }
                Box("#46464C", 48, 21, 62, 40, 3);
                for (int i = 0; i < 6; i++) Box("#333338", 114 + i % 3 * 21, 21 + i / 3 * 21, 18, 19);
                for (int i = 0; i < 5; i++) Box("#333338", 48 + i * 25.5, 68, 22, 32);
                break;
            case "aurora": // header, then a grid of wide pictures under a soft light
                Box("#0B0B0C", 0, 0, w, h);
                dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0x38, 0xFF, 0xC2, 0x1A), Colors.Transparent, 90), null, new Rect(0, 0, w, 50));
                for (int i = 0; i < 4; i++) Box("#3A3A3C", 8 + i * 22, 6, 18, 6, 3);
                Box("#5A5A5C", 8, 19, 40, 6);
                for (int i = 0; i < 12; i++) Box("#333335", 8 + i % 4 * 42, 32 + i / 4 * 26, 38, 21, 3);
                break;
            default: // list of games on the left, grid of cards
                bool blue = Look == "amber";
                Box(blue ? "#181B22" : "#1F1F21", 0, 0, w, h);
                Box(blue ? "#282D39" : "#333336", 0, 0, 46, h, 0);
                for (int i = 0; i < 9; i++) Box(blue ? "#434B5E" : "#505054", 56 + i % 3 * 40, 14 + i / 3 * 30, 34, 24);
                break;
        }
        dc.Pop();
    }
}
