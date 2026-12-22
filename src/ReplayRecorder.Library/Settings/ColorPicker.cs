using ReplayRecorder.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ReplayRecorder.Library;

/// <summary>Small dark dialog for a custom accent colour: colour square, hue bar, colour code and a preview.</summary>
static class ColorPicker
{
    /// <summary>Returns "#RRGGBB", or null when cancelled.</summary>
    public static string? Ask(Window owner, Color start)
    {
        bool look = App.NewLook; // bigger, with a strip that shows the colour at work
        double W = look ? 432 : 352, H = look ? 220 : 180, mark = look ? 22 : 14;
        var (h, s, v) = ColorHsv.FromRgb(start.R, start.G, start.B);
        Color Current() { var (r, g, b) = ColorHsv.ToRgb(h, s, v); return Color.FromRgb(r, g, b); }
        Brush Res(string key) => (Brush)owner.FindResource(key);

        // Colour square: hue underneath, white fading in from the left, black from the bottom.
        var hueFill = new SolidColorBrush();
        Rectangle Layer(Brush fill) => new() { Width = W, Height = H, Fill = fill };
        var svMark = new Ellipse { Width = mark, Height = mark, Stroke = Brushes.White, StrokeThickness = look ? 3 : 2, IsHitTestVisible = false };
        var square = new Canvas { Width = W, Height = H, Background = Brushes.Transparent, Cursor = Cursors.Cross, Children =
        {
            // Rounded once around all layers: rounding each one let white show at the corners.
            new Canvas { Width = W, Height = H, Clip = new RectangleGeometry(new Rect(0, 0, W, H), look ? 10 : 6, look ? 10 : 6), Children =
            {
                Layer(hueFill),
                Layer(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0)),
                Layer(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90)),
            } },
            svMark,
        } };

        var hueStops = new GradientStopCollection();
        for (int i = 0; i <= 6; i++) { var (r, g, b) = ColorHsv.ToRgb(i * 60, 1, 1); hueStops.Add(new GradientStop(Color.FromRgb(r, g, b), i / 6.0)); }
        var hueMark = new Ellipse { Width = mark, Height = mark, Fill = look ? hueFill : Brushes.White, Stroke = Brushes.White, StrokeThickness = look ? 3 : 0, IsHitTestVisible = false };
        var hueBar = new Canvas { Width = W, Height = look ? 22 : 16, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, look ? 16 : 14, 0, 0), Children =
        {
            new Rectangle { Width = W, Height = look ? 14 : 8, RadiusX = look ? 7 : 4, RadiusY = look ? 7 : 4, Fill = new LinearGradientBrush(hueStops, 0), Margin = new Thickness(0, 4, 0, 0) },
            hueMark,
        } };

        var code = new TextBox { Style = (Style)owner.FindResource("Field"), Width = 100, Height = 34, Padding = new Thickness(6, 3, 6, 3), VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 7, FontFamily = (FontFamily)owner.FindResource("NumFont"), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Colour code".T() };
        System.Windows.Automation.AutomationProperties.SetName(code, "Colour code".T());
        // Always takes its space and only fades: adding it later resized the window, which flashed.
        var warn = new TextBlock { Text = "Dark accent colours can be hard to see.".T(), Foreground = Res("Subtle"), FontSize = 12, Margin = new Thickness(0, 10, 0, 0), Opacity = 0 };
        bool warned = false;
        // The "Use colour" button is drawn in the picked colour, so it doubles as the preview.
        var okText = new TextBlock { Text = "Use colour".T() };
        var ok = new Button { Content = okText, Style = (Style)owner.FindResource("AccentBtn"), IsDefault = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel".T(), Style = (Style)owner.FindResource("GhostBtn"), IsCancel = true, MinWidth = 90 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { cancel, ok } };
        DockPanel.SetDock(buttons, Dock.Right);
        var codeRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0), Children =
        {
            buttons,
            code,
        } };

        // "New": a play button and a piece of the trim bar in the picked colour; "Use colour" stays white.
        var tryPlay = new Button { Style = (Style)owner.FindResource("PlayBtnNew"), IsHitTestVisible = false, Focusable = false, Content = new Ico { Data = (Geometry)owner.FindResource("IcoPlay"), Filled = true, Width = 24, Height = 24 } };
        var shape = new SoundShape { Levels = SoundShape.Sample, Trim = true, Height = 44, Margin = new Thickness(16, 0, 0, 0) };
        if (look)
        {
            code.Width = 122; code.Height = 42; code.Padding = new Thickness(6, 0, 4, 0); code.FontSize = 14; code.FontWeight = FontWeights.SemiBold; code.Background = Res("Line");
            ok.Style = (Style)owner.FindResource("PillWhite");
            cancel.Style = (Style)owner.FindResource("PillBtn"); cancel.Background = Brushes.Transparent;
            ok.Margin = new Thickness(10, 0, 0, 0);
            warn.Opacity = 1; warn.FontSize = 13;
            codeRow.Margin = new Thickness(0, 18, 0, 0);
        }

        var bg = ((SolidColorBrush)Res("Bg")).Color;
        bool typing = false;
        void Show()
        {
            var c = Current();
            var (hr, hg, hb) = ColorHsv.ToRgb(h, 1, 1);
            hueFill.Color = Color.FromRgb(hr, hg, hb);
            Canvas.SetLeft(svMark, s * W - mark / 2); Canvas.SetTop(svMark, (1 - v) * H - mark / 2);
            Canvas.SetLeft(hueMark, h / 360 * W - mark / 2); Canvas.SetTop(hueMark, look ? 0 : 1);
            var fill = new SolidColorBrush(c);
            // Same rule the app uses for text on the accent.
            var on = ColorContrast.DarkTextOn(c.R, c.G, c.B)
                ? new SolidColorBrush(Color.FromRgb(ColorContrast.DarkR, ColorContrast.DarkG, ColorContrast.DarkB)) : Brushes.White;
            if (look) { tryPlay.Background = shape.Fill = fill; tryPlay.Foreground = on; }
            else { ok.Background = ok.BorderBrush = fill; okText.Foreground = on; }
            // Accent marks (icons, selection) need 3:1 against the window background to be seen.
            bool dark = ColorContrast.Ratio(ColorContrast.Luminance(c.R, c.G, c.B), ColorContrast.Luminance(bg.R, bg.G, bg.B)) < 3;
            if (look) { warn.Text = (dark ? "Dark colours can be hard to see." : "This is how it looks in the app.").T(); warn.Foreground = Res(dark ? "Text" : "Subtle"); }
            else if (dark != warned) warn.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation((warned = dark) ? 1 : 0, TimeSpan.FromMilliseconds(150)));
            if (!typing) code.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }

        void Drag(FrameworkElement area, Action<Point> set)
        {
            area.MouseLeftButtonDown += (_, e) => { area.CaptureMouse(); set(e.GetPosition(area)); Show(); };
            area.MouseMove += (_, e) => { if (area.IsMouseCaptured) { set(e.GetPosition(area)); Show(); } };
            area.MouseLeftButtonUp += (_, _) => area.ReleaseMouseCapture();
        }
        Drag(square, p => { s = Math.Clamp(p.X / W, 0, 1); v = 1 - Math.Clamp(p.Y / H, 0, 1); });
        Drag(hueBar, p => h = Math.Clamp(p.X / W, 0, 1) * 359.9);

        code.TextChanged += (_, _) =>
        {
            var t = code.Text.Trim().TrimStart('#');
            if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int n)) return;
            (h, s, v) = ColorHsv.FromRgb((byte)(n >> 16), (byte)(n >> 8), (byte)n);
            typing = true; Show(); typing = false;
        };

        var win = new Window
        {
            Title = "Custom colour".T(),
            Owner = owner,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ShowActivated = !Paths.IsTestProfile, // a test copy must not take the keyboard
        };
        if (!look) DialogFrame.Apply(win, new StackPanel { Children = { square, hueBar, warn, codeRow } });
        else
        {
            win.Title = "Pick a colour".T();
            win.Width = 480;
            win.WindowStyle = WindowStyle.None;
            win.Background = Res("Card");
            System.Windows.Shell.WindowChrome.SetWindowChrome(win, new() { CaptionHeight = 60, ResizeBorderThickness = new(0), GlassFrameThickness = new(0, 0, 0, 1), CornerRadius = new(0), UseAeroCaptionButtons = false });
            var strip = new DockPanel { Children = { tryPlay, shape } };
            var title = new TextBlock { Text = win.Title, FontSize = 22, FontWeight = FontWeights.ExtraBold, Margin = new Thickness(0, 0, 0, 18) };
            win.Content = new StackPanel { Margin = new Thickness(24, 22, 24, 24), Children =
            {
                title, square, hueBar,
                new Border { Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0C)), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 16, 0, 0), Child = strip },
                warn, codeRow,
            } };
        }
        ok.Click += (_, _) => win.DialogResult = true;
        Show();
        win.Loaded += (_, _) => { code.Focus(); code.SelectAll(); };
        var dim = (owner as MainWindow)?.Dim;
        if (dim != null && look) dim.Visibility = Visibility.Visible;
        bool used = win.ShowDialog() == true;
        if (dim != null) dim.Visibility = Visibility.Collapsed;
        if (!used) return null;
        var c = Current();
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}
