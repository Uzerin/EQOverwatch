using System.Globalization;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Session;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.30.3: XP per hour counts only killing in the current zone, and Lesson of the Devoted is recognized.</summary>
public class V1303Tests
{
    private static readonly DateTime T0 = new(2026, 12, 23, 18, 0, 0);

    private static string Stamp(DateTime t, string message) =>
        "[" + t.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;

    // ───────────── XP per hour ─────────────

    [Fact]
    public void The_rate_follows_the_zone_and_counts_only_time_between_kills()
    {
        var xp = new ExperienceTracker(T0);
        void Line(string text, double minute) => xp.OnLine("Quillwick", "vaniki", text, T0.AddMinutes(minute));
        ExperienceRow Row() => Assert.Single(xp.Rows(T0.AddHours(3)));
        xp.SetStartingPoint("Quillwick", 76, 40, "vaniki");
        Line("You have entered Valdeholm.", 0);
        Line("You gain party experience! (1.0%)", 20); // only starts the clock
        Assert.False(Row().HasRate);
        for (int i = 1; i <= 6; i++)
        {
            Line("You gain party experience! (1.0%)", 20 + i);
        }

        Assert.Equal((60.0, "Valdeholm", true), (Math.Round(Row().XpPerHour, 3), Row().Zone, Row().HasRate));
        Assert.Equal(53.0 / 60, Row().NextLevelIn!.Value.TotalHours, 3);

        Line("You have entered The Plane of Knowledge.", 30);
        Assert.Equal((false, 0.0, "The Plane of Knowledge"), (Row().HasRate, Row().XpPerHour, Row().Zone));
        Assert.Null(Row().NextLevelIn);
        Assert.Equal(7.0, Row().XpPercent, 3); // the session's total stays

        Line("You have entered Valdeholm.", 90);
        Assert.Equal(60.0, Row().XpPerHour, 3); // back: carries on, the time away doesn't count
        Line("You gain party experience! (1.0%)", 95);
        Assert.Equal(60.0, Row().XpPerHour, 3);
        Line("You gain party experience! (1.0%)", 115); // a 20 minute pause counts 5
        Assert.Equal(7.0 / (11.0 / 60), Row().XpPerHour, 3);
    }

    [Fact]
    public void A_task_reward_counts_for_the_session_but_not_for_the_rate()
    {
        var xp = new ExperienceTracker(T0);
        void Line(string text, int second) => xp.OnLine("Quillwick", "vaniki", text, T0.AddSeconds(second));
        Line("You have entered Valdeholm.", 0);
        Line("You gain party experience! (0.5%)", 60);
        Line("Your task 'A Simple Task - Level 80' has been updated.", 120);
        Line("You gain experience! (15.629%)", 120);
        Line("You gain party experience! (0.5%)", 120);
        ExperienceRow row = Assert.Single(xp.Rows(T0.AddMinutes(5)));
        Assert.Equal(16.629, row.XpPercent, 3);
        Assert.Equal(30.0, row.XpPerHour, 3);
    }

    [Fact]
    public void The_zone_comes_from_the_provider_until_the_log_says_it()
    {
        var xp = new ExperienceTracker(T0);
        xp.SetZoneProvider((name, server) => name == "Quillwick" && server == "vaniki" ? "Valdeholm" : null);
        xp.OnLine("Quillwick", "vaniki", "You gain experience! (1%)", T0.AddMinutes(1));
        xp.OnLine("Quillwick", "vaniki", "You gain experience! (1%)", T0.AddMinutes(2));
        ExperienceRow row = Assert.Single(xp.Rows(T0.AddMinutes(3)));
        Assert.Equal(("Valdeholm", 60.0), (row.Zone, Math.Round(row.XpPerHour, 3)));
    }

    // ───────────── Lesson of the Devoted ─────────────

    [Fact]
    public void It_runs_half_an_hour_and_stops_in_safe_zones_and_while_logged_out()
    {
        var clock = new LessonClock();
        clock.Feed(T0, "Your thoughts quicken as faith fills your mind.");
        Assert.False(clock.Running);
        clock.Feed(T0, LessonClock.LandedLine);
        Assert.Equal(TimeSpan.FromMinutes(20), clock.Left(T0.AddMinutes(10)));
        Assert.Equal(0.4, clock.Normal(0.8, T0.AddMinutes(10))!.Value, 6);
        Assert.Equal(0.8, clock.Normal(0.8, T0.AddMinutes(31))!.Value, 6);
        Assert.Equal(0.4, clock.Normal(0.8, T0.AddMinutes(30).AddSeconds(12))!.Value, 6); // the last seconds still count
        Assert.Equal(TimeSpan.Zero, clock.Left(T0.AddMinutes(30).AddSeconds(12)));

        clock.Feed(T0.AddMinutes(10), "You have entered The Plane of Knowledge.");
        clock.Feed(T0.AddMinutes(40), "You have entered Valdeholm.");
        Assert.Equal(TimeSpan.FromMinutes(20), clock.Left(T0.AddMinutes(40)));
        clock.Feed(T0.AddMinutes(45), "Your mind returns to normal."); // a mana buff's fade line too: it says nothing
        clock.Feed(T0.AddHours(5), "Welcome to EverQuest!");
        Assert.Equal(TimeSpan.FromMinutes(15), clock.Left(T0.AddHours(5)));

        var kept = new LessonClock(clock.State);
        Assert.Equal(TimeSpan.FromMinutes(10), kept.Left(T0.AddHours(5).AddMinutes(5)));
        kept.Feed(T0.AddHours(5).AddMinutes(6), "You have been slain by a veteran!"); // dead: it waits
        Assert.Equal(TimeSpan.FromMinutes(9), kept.Left(T0.AddHours(5).AddMinutes(8)));
        kept = new LessonClock(kept.State);
        kept.Feed(T0.AddHours(5).AddMinutes(8), "You regain some experience from resurrection. (8.169%)");
        Assert.Equal(TimeSpan.FromMinutes(5), kept.Left(T0.AddHours(5).AddMinutes(12)));
        kept.Feed(T0.AddHours(5).AddMinutes(16).AddSeconds(50), LessonClock.FadeLine); // with its time nearly up the line is its own
        Assert.Equal(TimeSpan.Zero, kept.Left(T0.AddHours(5).AddMinutes(16).AddSeconds(50)));
        Assert.True(kept.IsOn(T0.AddHours(5).AddMinutes(17))); // 10 seconds after it a kill is still doubled, 11 after it isn't
        Assert.False(kept.IsOn(T0.AddHours(5).AddMinutes(17).AddSeconds(1)));
        kept.Feed(T0.AddHours(5).AddMinutes(17).AddSeconds(1), "You are thirsty.");
        Assert.Null(kept.State);
    }

    [Fact]
    public void The_live_tracker_keeps_characters_apart_and_takes_what_the_log_said_before()
    {
        var tracker = new LessonTracker();
        tracker.OnLine("Quillwick", "vaniki", LessonClock.LandedLine, T0);
        Assert.Equal(TimeSpan.FromMinutes(29), tracker.Left("quillwick", "Vaniki", T0.AddMinutes(1)));
        Assert.Equal(TimeSpan.Zero, tracker.Left("Quillwick", "frostreaver", T0.AddMinutes(1)));

        var earlier = new LessonClock();
        earlier.Feed(T0.AddMinutes(-10), LessonClock.LandedLine);
        tracker.Seed("Quillwick", "vaniki", earlier); // the live cast is newer
        tracker.Seed("Brambles", "vaniki", earlier);
        Assert.Equal(30, tracker.Left("Quillwick", "vaniki", T0).TotalMinutes);
        Assert.Equal(20, tracker.Left("Brambles", "vaniki", T0).TotalMinutes);
    }

    private static string[] LessonLog(DateTime start) => new[]
    {
        Stamp(start, "You have gained a level! Welcome to level 76!"),
        Stamp(start.AddSeconds(1), "You have entered Valdeholm."),
        Stamp(start.AddMinutes(1), "A veteran was slain by Quillwick!"),
        Stamp(start.AddMinutes(1), "You gain party experience! (0.400%)"),
        Stamp(start.AddMinutes(2), "A veteran was slain by Quillwick!"),
        Stamp(start.AddMinutes(2), "You gain party experience! (0.400%)"),
        Stamp(start.AddMinutes(3), LessonClock.LandedLine),
        Stamp(start.AddMinutes(4), "A veteran was slain by Quillwick!"),
        Stamp(start.AddMinutes(4), "You gain party experience! (0.800%)"),
        Stamp(start.AddMinutes(5), "A veteran was slain by Quillwick!"),
        Stamp(start.AddMinutes(5), "You gain party experience! (0.800%)"),
    };

    [Fact]
    public void Boosted_kills_are_kept_at_their_normal_experience()
    {
        using var folder = new TempFolder();
        string log = Path.Combine(folder.Path, "eqlog_Quillwick_vaniki.txt");
        File.WriteAllText(log, string.Join("\r\n", LessonLog(T0)) + "\r\n");

        (IReadOnlyList<LevelingStretch> found, LevelingScanState state) = LevelingScanner.ScanLog(log, null);
        Assert.Equal((1.6, 4), (Assert.Single(found).Xp, found[0].Kills));
        Assert.NotNull(state.Lesson);
        File.AppendAllText(log, Stamp(T0.AddMinutes(6), "You gain party experience! (0.800%)") + "\r\n"
            + Stamp(T0.AddMinutes(9), "You gain party experience! (0.800%)") + "\r\n"
            + Stamp(T0.AddMinutes(34), "You gain party experience! (0.400%)") + "\r\n");
        Assert.Equal(1.2, Assert.Single(LevelingScanner.ScanLog(log, state).Stretches).Xp, 4); // the next scan knows it is still on

        var mobs = new MobExperienceStore();
        Assert.True(mobs.ScanLog(log, "Quillwick", "vaniki", 76));
        MobExperienceRow veteran = mobs.Rows("Quillwick", "vaniki").Single(r => r.Mob == "a veteran");
        Assert.Equal((4, 0.4), (veteran.Kills, Math.Round(veteran.AveragePercent, 4)));

        var live = new MobExperienceStore();
        var lessons = new LessonTracker();
        live.SetLevelProvider((_, _) => 76);
        live.SetBoostProbe(lessons.Boost);
        lessons.OnLine("Quillwick", "vaniki", LessonClock.LandedLine, T0);
        live.OnLine("Quillwick", "vaniki", "You gain party experience! (0.800%)", T0.AddMinutes(1));
        live.OnLine("Quillwick", "vaniki", "A veteran was slain by Quillwick!", T0.AddMinutes(1));
        Assert.Equal(0.4, Assert.Single(live.Rows("Quillwick", "vaniki")).TotalPercent, 4);
    }

    [Fact]
    public void Your_zone_xp_leaves_out_the_boost_and_idle_time()
    {
        var day = new DayAccumulator("Quillwick");
        day.Line("You have entered Valdeholm.", T0);
        day.Line("You gain party experience! (1%)", T0.AddMinutes(30));
        day.Line(LessonClock.LandedLine, T0.AddMinutes(30));
        day.Line("You gain party experience! (2%)", T0.AddMinutes(33));
        SessionSummary s = day.Summary(T0.AddMinutes(50));
        Assert.Equal((2.0, 2, 180.0), s.ZoneXp!["Valdeholm"]);
        Assert.Equal(3.0, s.XpPercent, 3); // the Session tab shows what was really earned
    }

    [Fact]
    public void Saved_stretches_are_corrected_once_and_shared_ones_sent_again()
    {
        using var folder = new TempFolder();
        string one = Path.Combine(folder.Path, "eqlog_Quillwick_vaniki.txt");
        string two = Path.Combine(folder.Path, "eqlog_Brambles_vaniki.txt");
        string plain = Path.Combine(folder.Path, "eqlog_Tansy_vaniki.txt");
        string text = string.Join("\r\n", LessonLog(T0)) + "\r\n";
        File.WriteAllText(one, text);
        File.WriteAllText(two, text);
        File.WriteAllText(plain, text.Replace(LessonClock.LandedLine, "Your thoughts slow."));
        long start = new DateTimeOffset(DateTime.SpecifyKind(T0.AddMinutes(1), DateTimeKind.Local)).ToUnixTimeSeconds();
        string path = Path.Combine(folder.Path, "leveling.json");
        string stretch = "{\"Server\":\"vaniki\",\"Stretch\":{\"Zone\":\"Valdeholm\",\"Level\":76,\"Group\":true,\"Seconds\":240,\"Xp\":2.4,\"Kills\":4,\"Start\":" + start + ",\"Copper\":5,\"Aa\":0}}";
        string State(string log) => System.Text.Json.JsonSerializer.Serialize(log) + ":{\"Offset\":" + text.Length + ",\"Zone\":\"Valdeholm\",\"Level\":76,\"LegacyBonus\":0,\"TaintedUntil\":0}";
        File.WriteAllText(path, "{\"Version\":3,\"Levels\":{},\"Logs\":{" + State(one) + "," + State(two) + "},\"Stretches\":["
            + stretch + "," + stretch + "," + stretch + "],\"SharedThrough\":{\"vaniki\":" + start + "}}");

        var store = new LevelingStore();
        store.SetStoragePath(path);
        var logs = new[] { (one, "vaniki"), (two, "vaniki"), (plain, "vaniki") };
        Assert.Equal(new[] { one, two }, store.CorrectLessons(logs));
        Assert.Equal(new[] { 1.6, 1.6, 2.4 }, store.Stretches("vaniki").Select(s => s.Xp).ToArray()); // the third is Tansy's own
        Assert.Equal(new[] { "vaniki" }, store.Resend);
        Assert.False(store.ReadAgain);

        // Still on where the last scan stopped.
        File.AppendAllText(one, Stamp(T0.AddMinutes(6), "You gain party experience! (0.800%)") + "\r\n" + Stamp(T0.AddMinutes(9), "You gain party experience! (0.800%)") + "\r\n");
        store.Scan(new[] { (one, "vaniki") }, DateTime.UtcNow);
        Assert.Equal(0.8, store.Stretches("vaniki")[^1].Xp, 4);

        var again = new LevelingStore();
        again.SetStoragePath(path);
        Assert.Empty(again.CorrectLessons(logs)); // once
        Assert.Equal(new[] { "vaniki" }, again.Resend); // kept until it is done
        again.ForgetShared("vaniki");
        Assert.Empty(again.Resend);
        Assert.Equal(4, again.Unshared("vaniki").Count);
    }

    [Theory]
    [InlineData(new[] { "Your task 'Errand' has been updated.", "You gain experience! (27.000%)", "You gain party experience! (0.500%)", "Your group gains.", "A gnoll was slain by Brim!" }, 0.5)]
    [InlineData(new[] { "Your task 'Errand' has been updated.", "You gain party experience! (0.500%)", "You gain experience! (27.000%)", "A gnoll was slain by Brim!" }, 0.5)]
    [InlineData(new[] { "You have slain a gnoll!", "Your task 'Errand' has been updated.", "You gain experience! (27.000%)", "You gain experience! (0.500%)" }, 0.5)]
    [InlineData(new[] { "Your task 'Errand' has been updated.", "You gain experience! (0.500%)", "You have slain a gnoll!" }, 0.5)] // a solo kill that moved the task along
    [InlineData(new[] { "Your task 'Errand' has been updated.", "You gain experience! (27.000%)", "You say, 'Thanks'" }, 0)]
    public void A_task_reward_is_not_a_kill(string[] lines, double xp)
    {
        using var folder = new TempFolder();
        string log = Path.Combine(folder.Path, "eqlog_Alba_vaniki.txt");
        File.WriteAllLines(log, lines.Select(l => Stamp(T0, l)));
        var history = new MobExperienceStore();
        Assert.True(history.ScanLog(log, "Alba", "vaniki", 77));
        var live = new MobExperienceStore();
        live.SetLevelProvider((_, _) => 77);
        foreach (string line in lines)
        {
            live.OnLine("Alba", "vaniki", line, T0);
        }

        live.ResolveExpired(T0.AddSeconds(10));
        foreach (MobExperienceStore store in new[] { history, live })
        {
            if (xp == 0)
            {
                Assert.Empty(store.Rows("Alba", "vaniki"));
                continue;
            }

            MobExperienceRow row = Assert.Single(store.Rows("Alba", "vaniki"));
            Assert.Equal(("a gnoll", 1), (row.Mob.ToLowerInvariant(), row.Kills));
            Assert.Equal(xp, row.TotalPercent, 4);
        }
    }

    [Fact]
    public void The_bonus_check_skips_unknown_mobs_and_old_files_are_read_again_once()
    {
        var store = new MobExperienceStore();
        store.SetLevelProvider((_, _) => 77);
        int seen = 0;
        store.LiveKill += (_, _, _) => seen++;
        for (int i = 0; i < 6; i++)
        {
            store.OnLine("Alba", "vaniki", "You gain experience! (0.400%)", T0.AddMinutes(i));
            store.ResolveExpired(T0.AddMinutes(i).AddSeconds(10));
        }

        Assert.Equal(6, Assert.Single(store.Rows("Alba", "vaniki")).Kills);
        Assert.Equal(0, seen);

        using var folder = new TempFolder();
        string path = Path.Combine(folder.Path, "mobexperience.json");
        File.WriteAllText(path, "{\"Entries\":[{\"Server\":\"vaniki\",\"Character\":\"Alba\",\"Level\":77,\"Mob\":\"\",\"Kills\":1,\"Percent\":27}],\"Scanned\":[\"vaniki|Alba\"]}");
        string log = Path.Combine(folder.Path, "eqlog_Alba_vaniki.txt");
        File.WriteAllLines(log, new[] { Stamp(T0, "Your task 'Errand' has been updated."), Stamp(T0, "You gain experience! (27.000%)") });
        var old = new MobExperienceStore();
        old.SetStoragePath(path);
        Assert.False(old.IsScanned("Alba", "vaniki"));
        Assert.True(old.ScanLog(log, "Alba", "vaniki", 77));
        Assert.Empty(old.Rows("Alba", "vaniki"));

        var again = new MobExperienceStore();
        again.SetStoragePath(path);
        Assert.True(again.IsScanned("Alba", "vaniki"));
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("eqo1303").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
