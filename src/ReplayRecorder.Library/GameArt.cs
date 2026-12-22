using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ReplayRecorder.Core;

namespace ReplayRecorder.Library;

/// <summary>A game's pictures: Steam's own where it has them, else the liveliest frame of its latest clips.</summary>
sealed record GameArt(string? Cover, string? Hero, bool FromSteam)
{
    static readonly ConcurrentDictionary<string, (string? Cover, string? Hero)> Steam = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, double> Scores = new();

    /// <summary>Slow the first time (reads pictures): call off the UI thread.</summary>
    public static GameArt Find(string game, IEnumerable<string?> thumbs)
    {
        var (cover, hero) = Steam.GetOrAdd(game, SteamArt.Find);
        if (cover != null) return new GameArt(cover, hero ?? cover, true);
        var frame = thumbs.OfType<string>().Take(40).MaxBy(t => Scores.GetOrAdd(t, Score));
        return new GameArt(frame, hero ?? frame, false);
    }

    /// <summary>A busy, colourful picture beats a black menu, a plain page or a few flat areas.</summary>
    static double Score(string path)
    {
        if (Pic.Read(path, 32) is not { } img) return 0;
        var px = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int w = px.PixelWidth, h = px.PixelHeight;
        var data = new byte[w * 4 * h];
        px.CopyPixels(data, w * 4, 0);
        double light = 0, detail = 0, colour = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            light += data[i + 1];
            colour += Math.Max(data[i], Math.Max(data[i + 1], data[i + 2])) - Math.Min(data[i], Math.Min(data[i + 1], data[i + 2]));
            if (i / 4 % w > 0) detail += Math.Abs(data[i + 1] - data[i - 3]);
            if (i >= w * 4) detail += Math.Abs(data[i + 1] - data[i + 1 - w * 4]);
        }
        int n = w * h;
        return (2 * detail + colour) / n * Math.Max(0.1, 1 - Math.Abs(light / n - 120) / 120); // neither black nor white
    }
}
