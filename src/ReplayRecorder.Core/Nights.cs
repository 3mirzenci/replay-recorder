namespace ReplayRecorder.Core;

/// <summary>Clips by night: what was saved before 6 in the morning belongs to the evening before.</summary>
public static class Nights
{
    public static DateTime DateOf(DateTime t) => t.AddHours(-6).Date;
    static bool IsNight(DateTime t) => t.Hour is < 6 or >= 21;

    /// <summary>"Saturday night" or "Friday".</summary>
    public static string Name(DateTime t)
    {
        var day = DateOf(t).ToString("dddd", Lang.Culture);
        return IsNight(t) ? "{0} night".T(day) : day;
    }

    /// <summary>"Saturday night, 03:58": what a clip without a name of its own is called.</summary>
    public static string ClipName(DateTime t) => $"{Name(t)}, {t:HH:mm}";

    /// <summary>As <see cref="Name"/> for the last week, then the date: "Friday" alone would be any Friday.</summary>
    public static string NameOrDate(DateTime t, DateTime now) =>
        DateOf(now) - DateOf(t) < TimeSpan.FromDays(7) ? Name(t) : DateOf(t).ToString("d MMM", Lang.Culture);

    /// <summary>One group per night and game, latest first; the clips in each newest first.</summary>
    public static List<List<T>> Recent<T>(IEnumerable<T> clips, Func<T, ClipInfo> info) =>
        clips.OrderByDescending(c => info(c).Created).GroupBy(c => (DateOf(info(c).Created), info(c).Game)).Select(g => g.ToList()).ToList();
}
