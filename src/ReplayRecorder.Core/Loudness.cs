namespace ReplayRecorder.Core;

/// <summary>What the library reads out of a clip's sound levels (<see cref="ClipIndex.EnsureLevelsAsync"/>).</summary>
public static class Loudness
{
    /// <summary>One shape for all tracks. The game counts 6 dB less, so voices stand out of steady game noise.</summary>
    public static float[] Mix(float[] game, float[]? mic, float[]? discord)
    {
        if (mic == null && discord == null) return game;
        return game.Select((v, i) => Math.Max(v - 6, Math.Max(At(mic, i), At(discord, i)))).ToArray();
        static float At(float[]? l, int i) => l != null && i < l.Length ? l[i] : -100;
    }

    /// <summary>The loudest second, all tracks together: how loud (dBFS) and where it starts.</summary>
    public static (double Db, double Start) LoudestSecond(float[] game, float[]? mic, float[]? discord)
    {
        const int Window = ClipIndex.LevelsPerSecond;
        double sum = 0, best = 0;
        int bestEnd = 0;
        for (int i = 0; i < game.Length; i++)
        {
            sum += Power(i);
            if (i >= Window) sum -= Power(i - Window);
            if (sum > best) { best = sum; bestEnd = i; }
        }
        return (10 * Math.Log10(Math.Max(best / Window, 1e-10)), Math.Max(0, bestEnd - Window + 1) / (double)Window);

        double Power(int i) => P(game, i) + P(mic, i) + P(discord, i);
        static double P(float[]? l, int i) => l != null && i < l.Length ? Math.Pow(10, l[i] / 10) : 0;
    }

    /// <summary>
    /// The loudest moments, loudest first. Clips saved shortly after each other share footage: the same
    /// moment (within 5 s) is listed once.
    /// </summary>
    public static List<T> Top<T>(IEnumerable<T> items, int count, Func<T, double> db, Func<T, DateTime> when)
    {
        var top = new List<T>();
        foreach (var x in items.OrderByDescending(db))
        {
            if (top.Count == count) break;
            if (!top.Any(t => Math.Abs((when(t) - when(x)).TotalSeconds) < 5)) top.Add(x);
        }
        return top;
    }
}
