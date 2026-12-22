using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReplayRecorder.Core;

public enum CaptureMethod { Wgc, Dda }
public enum MicLeveling { Off, Light, Medium, Strong }
public enum VideoCodec { H264, Hevc }
public enum EncoderBackend { Auto, Nvenc, Qsv, X264 }

/// <summary>All user settings, stored as JSON in %APPDATA%\Replay Recorder\settings.json.</summary>
public sealed class Settings
{
    // --- Replay buffer ---
    public int BufferSeconds { get; set; } = 60;
    // Not Alt+F10/Alt+F9: the NVIDIA app overlay owns those for its own Instant Replay.
    public string SaveClipHotkey { get; set; } = "Alt+.";
    public string ToggleRecordingHotkey { get; set; } = "Ctrl+Alt+F9";
    /// <summary>
    /// Keep the replay buffer in memory instead of 2 s files on disk: no constant SSD writes,
    /// at the cost of roughly (buffer length x bitrate) of RAM, ~200-400 MB for 60 s at 1440p.
    /// </summary>
    public bool BufferInRam { get; set; } = false;

    // --- Video ---
    /// <summary>Monitor device name like \\.\DISPLAY1, or empty for the primary monitor.</summary>
    public string Monitor { get; set; } = "";
    public CaptureMethod Capture { get; set; } = CaptureMethod.Wgc;
    /// <summary>Output height: 0 = native (capped at MaxNativeHeight), otherwise 1080, 720, ...</summary>
    public int Height { get; set; } = 0;
    public int MaxNativeHeight { get; set; } = 1440;
    /// <summary>30, 60, or 0 = native: the monitor's refresh rate.</summary>
    public int Fps { get; set; } = 60;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public EncoderBackend Encoder { get; set; } = EncoderBackend.Auto;
    /// <summary>NVENC constant-quality value (lower = better/larger). 19 high, 23 balanced, 27 small.</summary>
    public int Quality { get; set; } = 21;
    public int MaxBitrateMbps { get; set; } = 50;
    public bool CaptureCursor { get; set; } = true;

    // --- Audio ---
    public bool SystemAudioEnabled { get; set; } = true;
    /// <summary>
    /// WASAPI endpoint id to loopback-record, or empty for automatic: the Windows default output,
    /// except when that is a virtual device (HyperX NGENUITY, SteelSeries Sonar, VB-Cable...),
    /// whose loopback is silent; then the real headset/speakers behind it are used.
    /// </summary>
    public string SystemAudioDeviceId { get; set; } = "";
    public double SystemVolumeDb { get; set; } = 0;
    /// <summary>Discord voice on its own track (4), out of the game track. Uses process loopback (Windows 10 2004+),
    /// which isn't tied to SystemAudioDeviceId; falls back to the device loopback (Discord in the game track).</summary>
    public bool DiscordSeparate { get; set; } = true;
    public double DiscordVolumeDb { get; set; } = 0;
    public bool MicEnabled { get; set; } = true;
    /// <summary>WASAPI endpoint id, or empty for the Windows default communications microphone.</summary>
    public string MicDeviceId { get; set; } = "";
    public double MicVolumeDb { get; set; } = 0;
    /// <summary>Evens out the mic (quiet talk vs shouting) and gates background noise. Medium by default:
    /// raw headset mics are quiet and uneven without vendor software doing this.</summary>
    public MicLeveling MicLevelingStrength { get; set; } = MicLeveling.Medium;

    // --- Folders ---
    public string ClipsFolder { get; set; } = Paths.DefaultClipsFolder;
    public string BufferFolder { get; set; } = Paths.DefaultBufferFolder;
    public string ExportFolder { get; set; } = Paths.DefaultExportFolder;
    /// <summary>Warn when the clips folder grows past this many GB (0 = never warn).</summary>
    public double ClipsFolderLimitGB { get; set; } = 50;
    /// <summary>Auto-delete: clips older than AutoDeleteDays are deleted for good (favorites kept). Off by default.</summary>
    public bool AutoDelete { get; set; }
    public int AutoDeleteDays { get; set; } = 30;
    /// <summary>False only in a brand-new settings file: the library then shows the first-run setup once.</summary>
    public bool SetupDone { get; set; } = true;

    // --- Discord export ---
    /// <summary>Exports are guaranteed to be at most this many MB (1 MB = 1,000,000 bytes, so it is
    /// safe whichever way Discord counts its 20 MB limit).</summary>
    public double DiscordTargetMB { get; set; } = 19.5;

    // --- Misc ---
    public bool StartWithWindows { get; set; } = false;
    public bool ShowNotifications { get; set; } = true;
    /// <summary>Short chime when a clip is saved (the popup can't show over exclusive-fullscreen games).</summary>
    public bool PlaySaveSound { get; set; } = true;
    /// <summary>Library look: "new", "aurora" (Modern), "windows" (Classic grey) or "amber" (Classic blue-grey).</summary>
    public string Theme { get; set; } = "aurora";
    /// <summary>Accent colour as "#RRGGBB"; empty = the look's own.</summary>
    public string AccentColor { get; set; } = "";
    /// <summary>UI language: "en" or "tr".</summary>
    public string Language { get; set; } = "en";
    public Dictionary<string, string> GameNames { get; set; } = GameDetector.DefaultNames();

    /// <summary>
    /// True when <paramref name="other"/> needs capture restarted (which empties the replay buffer):
    /// the screen, encoding, buffer storage, an audio device or mic leveling changed. Everything else, volumes
    /// included, applies to the running capture.
    /// </summary>
    public bool CaptureDiffers(Settings other) =>
        Monitor != other.Monitor || Capture != other.Capture || Height != other.Height ||
        MaxNativeHeight != other.MaxNativeHeight || Fps != other.Fps || Codec != other.Codec ||
        Encoder != other.Encoder || Quality != other.Quality || MaxBitrateMbps != other.MaxBitrateMbps ||
        CaptureCursor != other.CaptureCursor || BufferInRam != other.BufferInRam ||
        !string.Equals(BufferFolder, other.BufferFolder, StringComparison.OrdinalIgnoreCase) ||
        SystemAudioDeviceId != other.SystemAudioDeviceId || MicDeviceId != other.MicDeviceId ||
        MicLevelingStrength != other.MicLevelingStrength || DiscordSeparate != other.DiscordSeparate;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Settings Load()
    {
        if (Read(Paths.SettingsFile) is { } s) return s;
        var d = new Settings();
        // Only create the file when there is none: a file that failed to parse (a typo from a hand
        // edit, or read mid-save) is kept so it can be fixed instead of being wiped with defaults.
        if (!File.Exists(Paths.SettingsFile)) { d.SetupDone = false; d.Save(); } // first run ever
        return d;
    }

    /// <summary>The settings in the file, or null if there is none or it can't be read.</summary>
    public static Settings? Read(string file)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.Exists(file) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), Json)?.Normalized() : null; }
            // Locked for a moment (antivirus, a backup, the other app saving): defaults now could end up saved over the real ones.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(50); }
            catch (Exception ex) { Log.Warn($"Settings file unreadable: {ex.Message}"); return null; }
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Paths.AppData);
        var tmp = Paths.SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, Paths.SettingsFile, overwrite: true);
    }

    Settings Normalized()
    {
        BufferSeconds = Math.Clamp(BufferSeconds, 15, 300);
        Fps = Fps == 0 ? 0 : Fps >= 45 ? 60 : 30;
        AutoDeleteDays = Math.Clamp(AutoDeleteDays, 1, 3650);
        Quality = Math.Clamp(Quality, 10, 40);
        MaxBitrateMbps = Math.Clamp(MaxBitrateMbps, 5, 150);
        SystemVolumeDb = Math.Clamp(SystemVolumeDb, -30, 20);
        MicVolumeDb = Math.Clamp(MicVolumeDb, -30, 20);
        DiscordVolumeDb = Math.Clamp(DiscordVolumeDb, -30, 20);
        DiscordTargetMB = Math.Clamp(DiscordTargetMB, 1, 500);
        if (string.IsNullOrWhiteSpace(ClipsFolder)) ClipsFolder = Paths.DefaultClipsFolder;
        if (string.IsNullOrWhiteSpace(BufferFolder)) BufferFolder = Paths.DefaultBufferFolder;
        if (string.IsNullOrWhiteSpace(ExportFolder) ||
            string.Equals(Path.TrimEndingDirectorySeparator(ExportFolder), Paths.LegacyExportFolder, StringComparison.OrdinalIgnoreCase))
            ExportFolder = Paths.DefaultExportFolder;
        GameNames = new Dictionary<string, string>(GameNames ?? GameDetector.DefaultNames(), StringComparer.OrdinalIgnoreCase);
        return this;
    }
}
