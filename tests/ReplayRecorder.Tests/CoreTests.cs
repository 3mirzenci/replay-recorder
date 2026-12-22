using ReplayRecorder.Core;

public class ExportSizeTests
{
    static ClipInfo Clip(int w, int h, double fps) =>
        new() { Path = "x.mp4", Game = "g", Created = DateTime.Now, Width = w, Height = h, Fps = fps };

    [Theory]
    [InlineData(10_000_000, 30)]
    [InlineData(10_000_000, 60)]
    [InlineData(50_000_000, 120)]
    [InlineData(10_000_000, 300)]
    public void Budget_stays_under_the_target(long target, double seconds)
    {
        var (video, audio) = DiscordExporter.Budget(target, seconds);
        Assert.True(video > 0);
        Assert.True((video + audio) * 1000.0 / 8 * seconds <= target, "planned bitrate would overshoot the size limit");
    }

    [Fact]
    public void Plan_never_upscales_or_raises_fps()
    {
        var plan = DiscordExporter.PlanFor(Clip(1280, 720, 30), 20000, 128, "h264_nvenc");
        Assert.Equal((1280, 720, 30), (plan.Width, plan.Height, plan.Fps));
    }

    // The export line in the player: the same plan the export starts with.
    [Theory]
    [InlineData(60, "copy")]       // whole small clip: cut as is
    [InlineData(20, "copy")]
    [InlineData(600, "")]          // 10 min of a big clip: re-encoded
    public void Predict_matches_the_exporters_first_choice(double keptSeconds, string expected)
    {
        var clip = new ClipInfo { Path = "x.mp4", Game = "g", Created = DateTime.Now, Width = 1920, Height = 1080, Fps = 60,
                                  Duration = 600, SizeBytes = keptSeconds == 600 ? 3_000_000_000 : 10_000_000 };
        var plan = DiscordExporter.Predict(clip, new ClipEdit { Out = keptSeconds }, keptSeconds, 19_500_000);
        Assert.NotNull(plan);
        Assert.Equal(expected == "copy", plan!.StreamCopy);
        if (!plan.StreamCopy)
        {
            var (v, a) = DiscordExporter.Budget(19_500_000, keptSeconds);
            Assert.Equal(DiscordExporter.PlanFor(clip, v, a, "h264_nvenc"), plan);
            Assert.True(DiscordExporter.PredictBytes(clip, plan, keptSeconds) <= 19_500_000);
        }
    }

    [Fact]
    public void Predict_says_no_when_far_too_long()
    {
        var clip = new ClipInfo { Path = "x.mp4", Game = "g", Created = DateTime.Now, Width = 1920, Height = 1080, Fps = 60,
                                  Duration = 7200, SizeBytes = 30_000_000_000 };
        Assert.Null(DiscordExporter.Predict(clip, new ClipEdit(), 7200, 10_000_000));
    }

    [Fact]
    public void Volume_changes_rule_out_the_plain_cut()
    {
        var clip = new ClipInfo { Path = "x.mp4", Game = "g", Created = DateTime.Now, Width = 1920, Height = 1080, Fps = 60,
                                  Duration = 60, SizeBytes = 5_000_000 };
        Assert.False(DiscordExporter.Predict(clip, new ClipEdit { MicVolumeDb = 3 }, 60, 19_500_000)!.StreamCopy);
    }

    [Fact]
    public void Low_bitrate_picks_a_smaller_size()
    {
        var plan = DiscordExporter.PlanFor(Clip(2560, 1440, 60), 2000, 128, "h264_nvenc");
        Assert.Equal(720, plan.Height);
        Assert.Equal(30, plan.Fps);
        Assert.Equal(0, plan.Width % 2);
    }
}

public class LangTests
{
    [Fact]
    public void Every_translation_keeps_the_same_placeholders()
    {
        var holes = new System.Text.RegularExpressions.Regex(@"\{\d+(:[^}]*)?\}");
        foreach (var (en, tr) in Lang.Entries)
        {
            var a = holes.Matches(en).Select(m => m.Value).Order();
            var b = holes.Matches(tr).Select(m => m.Value).Order();
            Assert.True(a.SequenceEqual(b), $"placeholders differ: \"{en}\" -> \"{tr}\"");
        }
    }

    [Fact]
    public void Switching_back_to_English_restores_every_plain_text()
    {
        Lang.Use("en");
        foreach (var (en, tr) in Lang.Entries.Where(kv => !kv.Key.Contains('{')))
            Assert.Equal(en, Lang.Retranslate(tr)); // fails if two English texts share one Turkish text
        Lang.Use("tr");
        Assert.Equal("Tüm klipler", Lang.Retranslate("All clips"));
        Lang.Use("en");
    }

    [Fact]
    public void Release_notes_show_in_the_app_language()
    {
        var notes = "- Fixed X\n\n<!-- tr -->\n- X düzeltildi";
        Lang.Use("en");
        Assert.Equal("- Fixed X", Lang.PickNotes(notes));
        Assert.Equal("- only English", Lang.PickNotes("- only English"));
        Lang.Use("tr");
        Assert.Equal("- X düzeltildi", Lang.PickNotes(notes));
        Assert.Equal("- only English", Lang.PickNotes("- only English")); // older notes without a Turkish part
        Lang.Use("en");
    }
}

public class CaptureRateTests
{
    [Theory]
    [InlineData(144, 60, 72)]
    [InlineData(180, 60, 90)]
    [InlineData(240, 60, 80)]
    [InlineData(165, 60, 82.5)]
    [InlineData(60, 60, 60)]
    [InlineData(120, 60, 120)]
    [InlineData(144, 30, 36)]
    public void Delivered_rate_stays_above_fps_with_fewer_frames(int refresh, int fps, double expectedDelivered)
    {
        double limit = Displays.CaptureRateLimit(refresh, fps);
        // What WGC does with the limit: wait 1/limit, then deliver on the next refresh tick.
        double tick = 1.0 / refresh;
        double delivered = 1.0 / (Math.Ceiling((1.0 / limit) / tick - 1e-9) * tick);
        Assert.Equal(expectedDelivered, delivered, 1);
        Assert.True(delivered >= fps, "would need doubled frames");
        Assert.True(limit <= 1000, "ffmpeg's max_framerate tops out at 1000");
    }
}

static class TestProfile
{
    /// <summary>Tests get their own cache and settings folders, never the real ones.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Use() => Environment.SetEnvironmentVariable("REPLAYRECORDER_PROFILE", Path.Combine(Path.GetTempPath(), "replayrecorder-tests"));
}

public class RenamedClipTests
{
    [Fact]
    public void Renaming_a_clip_keeps_its_thumbnail_strip_and_levels()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string old = Path.Combine(root, "Game", "a.mp4"), renamed = Path.Combine(root, "Game", "b.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllText(old, "clip");
            var index = new ClipIndex(root);
            string thumb = ClipIndex.ThumbFile(new FileInfo(old));
            Directory.CreateDirectory(Paths.ThumbFolder);
            foreach (var end in new[] { ".jpg", "_sb.jpg", "_lv.bin" }) File.WriteAllText(thumb[..^4] + end, end);

            File.Move(old, renamed);
            index.Renamed(old, renamed);

            string now = ClipIndex.ThumbFile(new FileInfo(renamed));
            Assert.NotEqual(thumb, now);
            foreach (var end in new[] { ".jpg", "_sb.jpg", "_lv.bin" }) Assert.Equal(end, File.ReadAllText(now[..^4] + end));
            Assert.Equal(now, index.TryCreate(renamed)!.ThumbPath);
        }
        finally { Directory.Delete(root, true); }
    }
}

public class SettingsTests
{
    [Fact]
    public async Task A_settings_file_locked_for_a_moment_is_still_read()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"BufferSeconds": 45}""");
            var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            var read = Task.Run(() => Settings.Read(file));
            await Task.Delay(120);
            locked.Dispose();
            Assert.Equal(45, (await read)?.BufferSeconds);
            File.WriteAllText(file, "{ broken");
            Assert.Null(Settings.Read(file)); // not the defaults: callers keep what they have
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Volume_change_applies_without_restarting_capture()
    {
        var a = new Settings();
        var b = new Settings { SystemVolumeDb = 5 };
        Assert.False(a.CaptureDiffers(b));
    }

    [Fact]
    public void Fps_change_restarts_capture()
    {
        Assert.True(new Settings().CaptureDiffers(new Settings { Fps = 30 }));
    }

    [Theory]
    [InlineData("Call of Duty®: MW4", "Call of Duty®_ MW4")]
    [InlineData("  ..  ", "Unknown")]
    [InlineData(@"a/b\c", "a_b_c")]
    public void Clip_folder_names_are_safe(string game, string expected)
    {
        Assert.Equal(expected, Paths.SafeName(game));
    }
}

public class SoundLevelTests
{
    [Fact]
    public void LevelsPerChannelPerBucket()
    {
        // Left: a full-scale square wave (0 dBFS RMS); right: half amplitude (about -6 dB). 2.5 buckets of 4 frames.
        var acc = new ReplayRecorder.Core.ClipIndex.LevelAccumulator(2, 4);
        var s = Enumerable.Range(0, 10).SelectMany(i => new[] { i % 2 == 0 ? 1f : -1f, 0.5f }).ToArray();
        acc.Add(s.AsSpan(0, 7)); // split mid-frame, as reads from a pipe are
        acc.Add(s.AsSpan(7));
        var lanes = acc.Finish();
        Assert.Equal(3, lanes[0].Length); // the last half bucket counts too
        Assert.All(lanes[0], v => Assert.Equal(0, v, 3));
        Assert.All(lanes[1], v => Assert.Equal(-6.02, v, 2));
    }

    [Fact]
    public void SilenceIsVeryQuietNotInfinite()
    {
        var acc = new ReplayRecorder.Core.ClipIndex.LevelAccumulator(1, 4);
        acc.Add(new float[4]);
        Assert.Equal(-100, acc.Finish()[0][0], 3);
    }
}

public class AutoDeleteTests
{
    static ReplayRecorder.Core.ClipInfo Clip(string name, DateTime created) =>
        new() { Path = name, Game = "CS2", Created = created };

    [Fact]
    public void OnlyOldClipsThatAreNotFavoritesAreDue()
    {
        var now = new DateTime(2026, 11, 10, 12, 0, 0);
        const string Old = @"C:\Clips\CS2\CS2 2026-10-01 20-00-00.mp4", Star = @"C:\Clips\CS2\CS2 2026-08-01 20-00-00.mp4";
        var clips = new[]
        {
            Clip(@"C:\Clips\CS2\CS2 2026-11-08 20-00-00.mp4", now.AddDays(-2)), Clip(Old, now.AddDays(-31)), Clip(Star, now.AddDays(-90)),
            Clip(@"C:\Clips\CS2\CS2 2026-10-11 14-00-00.mp4", now.AddDays(-29.9)),
            Clip(@"C:\Clips\holiday.mp4", now.AddDays(-400)),      // not made by the recorder
            Clip(@"C:\Clips\CS2\my ace.mp4", now.AddDays(-400)),   // renamed by the user
        };
        var due = ReplayRecorder.Core.AutoDelete.Due(clips, 30, p => p == Star, now);
        Assert.Equal(new[] { Old }, due.Select(c => c.Path));
    }

    [Theory]
    [InlineData("CS2 2026-10-01 20-00-00", "CS2 trimmed")]
    [InlineData("CS2 2026-10-01 20-00-00 (recording) (2)", "CS2 trimmed")]
    [InlineData("big fight", "big fight trimmed")]
    [InlineData("2026-10-01 20-00-00", "CS2 trimmed")] // nothing left of the name: use the game
    public void SavedTrimsAreNamedWithoutTheDateSoAutoDeleteKeepsThem(string title, string expected)
    {
        Lang.Use("en");
        var name = ClipTrimmer.TrimmedName(title, "CS2");
        Assert.Equal(expected, name);
        var trim = Clip($@"C:\Clips\CS2\{name}.mp4", new DateTime(2020, 1, 1));
        Assert.Empty(ReplayRecorder.Core.AutoDelete.Due(new[] { trim }, 30, _ => false, DateTime.Now));
    }
}

public class TrackLayoutTests
{
    static ClipInfo Clip(int tracks) => new() { Path = "x.mp4", Game = "g", Created = DateTime.Now, AudioTracks = tracks };

    [Fact]
    public void OldAndNewLayoutsAreDetected()
    {
        Assert.Equal((1, 2, (int?)3), Clip(4).SeparateTracks);
        Assert.Equal((1, 2, (int?)null), Clip(3).SeparateTracks);
        Assert.Equal((0, 1, (int?)null), Clip(2).SeparateTracks);
        Assert.Null(Clip(1).SeparateTracks);
    }

    [Fact]
    public void MixGraphAddsDiscordOnlyWhenPresent()
    {
        var four = DiscordExporter.MixGraph("0:a:", (1, 2, 3), 0, 0, -6, "[aout]");
        Assert.Contains("[0:a:3]volume=-6dB[da]", four);
        Assert.Contains("amix=inputs=3", four);
        var mpv = DiscordExporter.MixGraph("aid", (1, 2, null), 0, 0, 0, "[ao]");
        Assert.Contains("[aid2]", mpv);
        Assert.Contains("[aid3]", mpv);
        Assert.Contains("amix=inputs=2", mpv);
    }
}

public class AccentTextTests
{
    // Plan's accent test set: dark text on everything except the dark blue.
    [Theory]
    [InlineData("FFC21A", true)]
    [InlineData("FF4545", true)]
    [InlineData("3EDC6E", true)]
    [InlineData("3FC8FF", true)]
    [InlineData("FF5C8A", true)]
    [InlineData("9B6BFF", true)]
    [InlineData("EDEDED", true)]
    [InlineData("3B5BFF", false)]
    public void Picks_the_text_colour_with_more_contrast(string hex, bool dark)
    {
        byte C(int i) => Convert.ToByte(hex.Substring(i, 2), 16);
        Assert.Equal(dark, ColorContrast.DarkTextOn(C(0), C(2), C(4)));
    }

    [Theory]
    [InlineData("FFC21A")]
    [InlineData("3B5BFF")]
    [InlineData("000000")]
    [InlineData("FFFFFF")]
    [InlineData("8B7CFF")]
    [InlineData("2ED3E6")]
    public void Hsv_round_trips_to_the_same_colour(string hex)
    {
        byte C(int i) => Convert.ToByte(hex.Substring(i, 2), 16);
        var (h, s, v) = ColorHsv.FromRgb(C(0), C(2), C(4));
        Assert.Equal((C(0), C(2), C(4)), ColorHsv.ToRgb(h, s, v));
    }
}

public class NightTests
{
    static ClipInfo Clip(string game, string when) => new() { Path = "x.mp4", Game = game, Created = DateTime.Parse(when) };

    [Theory]
    [InlineData("2026-12-20 03:58", "Saturday night, 03:58")] // after midnight: still Saturday's night
    [InlineData("2026-12-19 21:00", "Saturday night, 21:00")]
    [InlineData("2026-12-11 16:44", "Friday, 16:44")]
    [InlineData("2026-12-11 06:00", "Friday, 06:00")]
    public void Unnamed_clips_are_called_after_their_night(string when, string expected)
    {
        Lang.Use("en");
        Assert.Equal(expected, Nights.ClipName(DateTime.Parse(when)));
    }

    [Fact]
    public void Nights_run_over_midnight_and_are_split_by_game()
    {
        var clips = new[]
        {
            Clip("Terraria", "2026-12-19 23:50"), Clip("Terraria", "2026-12-20 04:03"), Clip("Discord", "2026-12-20 03:34"),
            Clip("Terraria", "2026-12-20 22:00"),
        };
        var nights = Nights.Recent(clips, c => c);
        Assert.Equal(new[] { ("Terraria", 1), ("Terraria", 2), ("Discord", 1) }, nights.Select(n => (n[0].Game, n.Count)));
        Assert.Equal(4, nights[1][0].Created.Hour); // newest first
    }

    [Fact]
    public void Older_nights_show_their_date()
    {
        Lang.Use("en");
        var now = DateTime.Parse("2026-12-22 12:00");
        Assert.Equal("Saturday night", Nights.NameOrDate(DateTime.Parse("2026-12-20 04:03"), now));
        Assert.Equal("11 Dec", Nights.NameOrDate(DateTime.Parse("2026-12-11 16:44"), now));
    }
}

public class LoudnessTests
{
    [Fact]
    public void Finds_the_loudest_second_over_all_tracks()
    {
        var game = Enumerable.Repeat(-30f, 100).ToArray();
        var mic = Enumerable.Repeat(-60f, 100).ToArray();
        for (int i = 40; i < 50; i++) mic[i] = -10;
        game[80] = -5; // one short click is not a loud second
        var (db, start) = Loudness.LoudestSecond(game, mic, null);
        Assert.Equal(4, start, 1);
        Assert.Equal(-10, db, 0);
    }

    [Fact]
    public void Too_short_or_silent_clips_are_no_problem()
    {
        Assert.Equal(-100, Loudness.LoudestSecond(Array.Empty<float>(), null, null).Db, 3);
        Assert.Equal(0, Loudness.LoudestSecond(new[] { -10f, -10f }, null, null).Start);
    }

    [Fact]
    public void The_same_moment_in_two_clips_is_listed_once()
    {
        var t = DateTime.Parse("2026-12-20 03:34:00");
        var moments = new[] { (Db: -12.0, When: t), (Db: -10.0, When: t.AddSeconds(1)), (Db: -20.0, When: t.AddMinutes(5)) };
        Assert.Equal(new[] { -10.0, -20.0 }, Loudness.Top(moments, 5, m => m.Db, m => m.When).Select(m => m.Db));
    }

    [Fact]
    public void Shape_follows_voices_over_the_game()
    {
        Assert.Equal(new[] { -26f, -15f }, Loudness.Mix(new[] { -20f, -20f }, new[] { -50f, -15f }, null));
    }
}

public class TrackColourTests
{
    [Theory]
    [InlineData(0x8B, 0x7C, 0xFF, true)]
    [InlineData(0x4C, 0xC2, 0xFF, true)]
    [InlineData(0xFF, 0xC5, 0x06, false)]
    [InlineData(0xFF, 0x6B, 0xD5, false)]
    public void Discord_turns_green_only_beside_blue_and_violet(byte r, byte g, byte b, bool near) =>
        Assert.Equal(near, ColorHsv.NearDiscord(r, g, b));
}
