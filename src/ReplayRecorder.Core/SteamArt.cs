using Microsoft.Win32;

namespace ReplayRecorder.Core;

/// <summary>Game covers and header art from Steam's own cache on this PC (read only, nothing is downloaded).</summary>
public static class SteamArt
{
    /// <summary>Paths of the game's cover (2:3) and wide header; null where Steam has none.</summary>
    public static (string? Cover, string? Hero) Find(string game)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return default;
            using var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            using var apps = steam?.OpenSubKey("Apps"); // also lists games that aren't installed any more
            if (steam?.GetValue("SteamPath") is not string root || apps == null) return default;
            foreach (var id in apps.GetSubKeyNames())
            {
                using var app = apps.OpenSubKey(id);
                // Clip folders are named after the game, made safe for a file name.
                if (app?.GetValue("Name") is not string name || !string.Equals(Paths.SafeName(name), game, StringComparison.OrdinalIgnoreCase)) continue;
                var folder = Path.Combine(root, "appcache", "librarycache", id);
                if (!Directory.Exists(folder)) continue;
                // Older entries are right in the folder, newer ones a level down in a folder named by hash.
                string? File(params string[] names) => names.SelectMany(n => Directory.EnumerateFiles(folder, n, SearchOption.AllDirectories)).FirstOrDefault();
                return (File("library_600x900.jpg", "library_capsule.jpg"), File("library_hero.jpg"));
            }
        }
        catch (Exception ex) { Log.Warn($"Steam covers: {ex.Message}"); }
        return default;
    }
}
