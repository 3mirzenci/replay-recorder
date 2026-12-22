using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReplayRecorder.Library;

/// <summary>A 24x24 line icon (Themes/NewControls.xaml) in the text colour around it.</summary>
sealed class Ico : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Ico), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(nameof(Filled), typeof(bool), typeof(Ico), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public bool Filled { get => (bool)GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    public Ico() { Width = Height = 20; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Data == null) return;
        var brush = TextElement.GetForeground(this);
        dc.PushTransform(new ScaleTransform(Width / 24, Height / 24));
        dc.DrawGeometry(Filled ? brush : null, new Pen(brush, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, Data);
        dc.Pop();
    }
}

/// <summary>
/// A picture file filling a rounded box. Read in the background and only while shown, so lists of
/// many clips open at once; <see cref="Decode"/> is the width in pixels it is read at.
/// </summary>
sealed class Pic : Border
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(Pic), new PropertyMetadata(null, (d, _) => ((Pic)d).Load()));
    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public static readonly DependencyProperty DecodeProperty = DependencyProperty.Register(nameof(Decode), typeof(int), typeof(Pic), new PropertyMetadata(480, (d, _) => ((Pic)d).Load()));
    public int Decode { get => (int)GetValue(DecodeProperty); set => SetValue(DecodeProperty, value); }
    /// <summary>Which part stays visible when the picture is taller than the box (0 = top, 1 = bottom).</summary>
    public AlignmentY Align { get; set; } = AlignmentY.Center;

    static readonly Brush Empty = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x24));

    public Pic()
    {
        Background = Empty;
        IsVisibleChanged += (_, _) => Load();
    }

    (string?, int) _shown;

    async void Load()
    {
        var path = Path;
        int width = Decode;
        if (!IsVisible || _shown == (path, width)) return;
        _shown = (path, width);
        var image = path == null ? null : await Task.Run(() => Read(path, width));
        if (_shown != (path, width)) return; // another picture meanwhile
        if (image == null) { Background = Empty; return; }
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = Align };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        Background = brush;
    }

    public static BitmapSource? Read(string path, int width)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            bmp.DecodePixelWidth = width;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}

/// <summary>
/// A clip's sound as thin bars. Drawn once per size and kept by WPF, not redrawn per frame.
/// With <see cref="Trim"/> it also draws the trim frame and playhead, as a sample of the accent.
/// </summary>
sealed class SoundShape : FrameworkElement
{
    public static readonly DependencyProperty LevelsProperty = DependencyProperty.Register(nameof(Levels), typeof(object), typeof(SoundShape), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(SoundShape), new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x8D, 0x8D, 0x94)), FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>float[]. Typed object: XAML can't set an array property inside a template.</summary>
    public object? Levels { get => GetValue(LevelsProperty); set => SetValue(LevelsProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public bool Trim { get; set; }

    /// <summary>A made-up track (talk, silence, a loud part) to show a colour on.</summary>
    public static float[] Sample { get; } = Enumerable.Range(0, 140).Select(i =>
    {
        double part = i is > 8 and < 12 ? 0.6 : i is > 17 and < 43 ? 1 : i is > 66 and < 104 ? 1.1 : i > 134 ? 0.9 : 0;
        return (float)(-60 + part * (36 + 5 * Math.Sin(i * 0.31) + 5 * Math.Sin(i * 2.1)));
    }).ToArray();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (Levels is float[] { Length: > 0 } l) Draw(dc, l, new Rect(0, 0, w, h), Fill);
        if (!Trim) return;
        DrawFrame(dc, Fill, new Rect(w * 0.41, 0, w * 0.31, h));
        dc.DrawRectangle(Brushes.White, null, new Rect(w * 0.54, -4, 2, h + 8));
    }

    /// <summary>Accent frame with solid ends to grab, each marked with an upright line.</summary>
    public static void DrawFrame(DrawingContext dc, Brush accent, Rect r)
    {
        var inner = new Rect(r.X + 10, r.Y + 2, Math.Max(0, r.Width - 20), Math.Max(0, r.Height - 4));
        dc.DrawGeometry(accent, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(r, 7, 7), new RectangleGeometry(inner)));
        var grip = (Brush)Application.Current.FindResource("OnAccent");
        double gripH = Math.Min(28, r.Height * 0.4), y = r.Y + (r.Height - gripH) / 2;
        foreach (var x in new[] { r.X + 5, r.Right - 5 })
            dc.DrawRoundedRectangle(grip, null, new Rect(x - 1, y, 2, gripH), 1, 1);
    }

    /// <summary>
    /// A 2 px bar every 4 px, as tall as the sound under it. The loudest moment fills the height, but only
    /// from -14 dBFS up, so a quiet track stays small; near silence is a faint dotted line.
    /// </summary>
    public static void Draw(DrawingContext dc, float[] levels, Rect box, Brush fill, double gainDb = 0)
    {
        const double Low = -52;
        double high = Math.Max(-14, levels.Max());
        int n = (int)(box.Width / 4);
        var bars = new StreamGeometry();
        var quiet = new StreamGeometry();
        using (var b = bars.Open())
        using (var q = quiet.Open())
            for (int i = 0; i < n; i++)
            {
                // The average under the bar; between two levels when there are more bars than levels.
                double from = (double)i / n * levels.Length, to = (double)(i + 1) / n * levels.Length;
                double sum = 0; int count = 0;
                for (int k = (int)from; k < Math.Max((int)from + 1, (int)to) && k < levels.Length; k++, count++) sum += levels[k];
                double v = sum / Math.Max(1, count) + gainDb;
                double size = Math.Min(box.Height - 4, Math.Max(1.5, Math.Pow(Math.Max(0, (v - Low) / (high - Low)), 1.7) * (box.Height - 4)));
                double x = box.X + i * 4, y = box.Y + (box.Height - size) / 2;
                var g = size < 3 ? q : b;
                g.BeginFigure(new Point(x, y), true, true);
                g.PolyLineTo(new[] { new Point(x + 2, y), new Point(x + 2, y + size), new Point(x, y + size) }, false, false);
            }
        bars.Freeze(); quiet.Freeze();
        dc.DrawGeometry(fill, null, bars);
        dc.PushOpacity(0.35);
        dc.DrawGeometry(fill, null, quiet);
        dc.Pop();
    }
}

/// <summary>A sideways row: the mouse wheel keeps scrolling the page, not the row.</summary>
sealed class RowScroller : ScrollViewer
{
    public RowScroller() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden; VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; Focusable = false; }
    protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e) { }
}
