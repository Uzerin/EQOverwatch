using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Roster;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.34.3: levels changed at the Priest of Discord, and groups of your own characters.</summary>
public sealed class V1343Tests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 30, 17, 0, 0, DateTimeKind.Utc);
    private const string Lowered = "You LOST 41 levels! You are now level 40!";
    private const string Returned = "You have gained 41 levels! Welcome to level 81!";
    private readonly string _dir = Directory.CreateTempSubdirectory("eqo1343").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("You LOST a level! You are now level 55!", 1, 55)]
    [InlineData(Lowered, 41, 40)]
    [InlineData("You LOST levels! You are now level 40!", 0, 0)]
    [InlineData("You LOST 41 levels! You are now level x!", 0, 0)]
    [InlineData("Alba says, 'You LOST 41 levels! You are now level 40!'", 0, 0)]
    public void Lost_levels_are_read(string message, int lost, int level)
    {
        Assert.Equal(lost > 0, RosterLineParser.TryParseLevelLoss(message, out int gone, out int now));
        if (lost > 0)
        {
            Assert.Equal((lost, level), (gone, now));
        }
    }

    [Fact]
    public void The_roster_follows_the_level_down_and_back()
    {
        var roster = new PlayerRoster();
        ITriggerLineSink sink = roster;
        roster.LearnPlayer("Alba", "Rogue", 81, "vaniki");
        sink.OnLine("Alba", "vaniki", Lowered, T0);
        Assert.Equal(40, roster.GetLevel("Alba", "vaniki"));
        sink.OnLine("Alba", "vaniki", Returned, T0);
        Assert.Equal(81, roster.GetLevel("Alba", "vaniki"));
    }

    [Fact]
    public void The_progress_keeps_when_the_lower_level_was_seen()
    {
        var progress = new Progress.ProgressStore(T0.AddDays(-1));
        ITriggerLineSink sink = progress;
        sink.OnLine("Alba", "vaniki", "[81 Rogue] Alba (Gnome) <Test> ZONE: The Plane of Knowledge (poknowledge)  ", T0);
        Assert.True(Progress.ProgressStore.Wanted(Lowered));
        sink.OnLine("Alba", "vaniki", Lowered, T0.AddMinutes(1));
        Progress.PersonaInfo now = progress.Personas("Alba", "vaniki").Single(p => p.IsCurrent);
        Assert.Equal(("Rogue", 40, T0.AddMinutes(1)), (now.Persona, now.Level, now.LevelUtc));
    }

    [Fact]
    public void The_session_gets_no_levels_for_going_back_and_keeps_the_progress()
    {
        var tracker = new ExperienceTracker(T0);
        tracker.OnLine("Alba", "You have gained a level! Welcome to level 81!", T0);
        tracker.OnLine("Alba", "You gain party experience! (12.000%)", T0.AddSeconds(5));
        tracker.OnLine("Alba", Lowered, T0.AddSeconds(10));
        Assert.Equal(40, Assert.Single(tracker.Rows(T0.AddSeconds(11))).Level);
        tracker.OnLine("Alba", Returned, T0.AddSeconds(20));
        ExperienceRow row = Assert.Single(tracker.Rows(T0.AddSeconds(21)));
        Assert.Equal((81, 1), (row.Level, row.LevelsGained));
        Assert.Equal(12, row.ProgressPercent!.Value, 3);
    }

    private static readonly string[] Members = { "Alba", "Brim", "Cass" };

    private static MobExperienceStore Store(Dictionary<string, int> levels)
    {
        var store = new MobExperienceStore();
        store.SetLevelProvider((name, _) => levels[name]);
        foreach (string name in Members)
        {
            store.OnLine(name, "vaniki", "You have entered The City of Mist.", T0);
        }

        return store;
    }

    private static void KillFor(MobExperienceStore store, DateTime at, params string[] names)
    {
        store.OnLine(names[0], "vaniki", "A greater spurbone scowls at you, ready to attack -- it appears to be quite formidable. (Lvl: 36)", at);
        foreach (string name in names)
        {
            store.OnLine(name, "vaniki", "You gain party experience! (1.466%)", at.AddSeconds(2));
            store.OnLine(name, "vaniki", name == names[0] ? "You have slain a greater spurbone!" : $"A greater spurbone was slain by {names[0]}!", at.AddSeconds(2));
        }
    }

    [Fact]
    public void Your_own_characters_and_their_mercenaries_make_a_full_group()
    {
        MobExperienceStore store = Store(Members.ToDictionary(m => m, _ => 40));
        foreach (string name in Members)
        {
            foreach (string merc in new[] { "Mercone", "Merctwo", "Mercthree" })
            {
                store.OnLine(name, "vaniki", merc + " has joined the group.", T0.AddSeconds(1));
            }
        }

        KillFor(store, T0.AddSeconds(10), Members);
        KillFor(store, T0.AddSeconds(30), Members);
        Assert.All(store.DayKills(), r => Assert.Equal((40, 36, 5), (r.Kill.Level, r.Kill.MobLevel, r.Kill.Group)));
        Assert.Equal(2, store.DayKills().Sum(r => r.Kills)); // each kill once, however many logs have it

        foreach (string name in Members) // two mercenaries leave: four are known, and there may be others
        {
            store.OnLine(name, "vaniki", "Mercone has left the group.", T0.AddSeconds(40));
            store.OnLine(name, "vaniki", "Merctwo has left the group.", T0.AddSeconds(40));
        }

        KillFor(store, T0.AddSeconds(50), Members);
        Assert.Equal(2, store.DayKills().Sum(r => r.Kills));
    }

    [Fact]
    public void Characters_killing_apart_are_not_a_group()
    {
        MobExperienceStore store = Store(Members.ToDictionary(m => m, _ => 40));
        foreach (string merc in new[] { "Mercone", "Merctwo", "Mercthree" })
        {
            store.OnLine("Alba", "vaniki", merc + " has joined the group.", T0.AddSeconds(1));
        }

        KillFor(store, T0.AddSeconds(10), "Alba");
        KillFor(store, T0.AddSeconds(30), "Brim");
        Assert.Empty(store.DayKills());
    }

    private string Log(params string[] lines)
    {
        string path = Path.Combine(_dir, "eqlog_Alba_vaniki.txt");
        File.WriteAllLines(path, lines.Select(l => $"[Wed Dec 30 {l[..8]} 2026] {l[9..]}"));
        return path;
    }

    private string Played() => Log(
        "08:00:00 You have gained a level! Welcome to level 81!",
        "08:01:00 You have joined the group.", "08:01:00 You are now the leader of your group.", "08:01:05 Brim has joined the group.",
        "08:57:35 " + Lowered,
        "09:06:48 You have entered The City of Mist.",
        "09:11:00 A greater spurbone scowls at you, ready to attack -- it appears to be quite formidable. (Lvl: 36)",
        "09:11:05 You gain party experience! (1.466%)", "09:11:05 You have slain a greater spurbone!",
        "09:13:00 You gain party experience! (1.466%)", "09:13:00 You have slain a greater spurbone!",
        "09:15:00 You gain party experience! (1.466%)", "09:15:00 You have slain a greater spurbone!",
        "09:40:00 " + Returned);

    [Fact]
    public void A_log_is_read_at_the_lowered_level()
    {
        var store = new MobExperienceStore();
        Assert.True(store.ScanLog(Played(), "Alba", "vaniki", 81));
        Assert.Equal(40, Assert.Single(store.DayKills()).Kill.Level);
        Assert.All(store.ZoneRows("Alba", "vaniki"), r => Assert.Equal(40, r.Level));
    }

    [Fact]
    public void Leveling_counts_at_the_lowered_level_and_going_back_is_no_new_level()
    {
        (IReadOnlyList<LevelingStretch> stretches, LevelingScanState state, IReadOnlyList<LevelEvent> levels) = LevelingScanner.ScanLogWithLevels(Played(), null);
        Assert.Equal(40, Assert.Single(stretches).Level);
        Assert.Equal(81, Assert.Single(levels).Level);
        Assert.Equal((81, 81), (state.Level, state.LoweredFrom));
    }

    [Fact]
    public void Leveling_counted_at_the_old_level_is_put_right_once_and_shared_again()
    {
        string log = Played();
        File.WriteAllLines(log, File.ReadAllLines(log).SkipLast(1)); // still at 40
        string path = Path.Combine(_dir, "leveling.json");
        var store = new LevelingStore();
        store.SetStoragePath(path);
        store.Scan(new[] { (log, "vaniki") }, T0);
        LevelingStretch right = Assert.Single(store.Stretches("vaniki"));
        store.MarkShared("vaniki", right.Start);
        string json = File.ReadAllText(path); // as 1.34.2 kept it
        File.WriteAllText(path, json.Replace("\"Level\":40", "\"Level\":81").Replace("\"LevelsChecked\":true", "\"LevelsChecked\":false"));

        store = new LevelingStore();
        store.SetStoragePath(path);
        Assert.Equal(81, Assert.Single(store.Stretches("vaniki")).Level);
        Assert.Equal((log, 40), Assert.Single(store.CorrectLevels(new[] { (log, "vaniki") }, DateTime.UtcNow)));
        Assert.Equal(40, Assert.Single(store.Stretches("vaniki")).Level);
        Assert.Equal("vaniki", Assert.Single(store.Resend));
        Assert.Empty(store.CorrectLevels(new[] { (log, "vaniki") }, DateTime.UtcNow));
    }

    // ───────────── Experience potions ─────────────

    private const string Landed = PotionClock.LandedLine;

    private static LessonClock After(params string[] lines)
    {
        var clock = new LessonClock();
        for (int i = 0; i < lines.Length; i++)
        {
            clock.Feed(T0.AddSeconds(i - lines.Length + 1), lines[i]);
        }

        return clock;
    }

    [Theory]
    [InlineData("You begin casting Potion of Adventure I.", 1.10, 0.5)]
    [InlineData("You begin casting Bottle of Adventure II.", 1.25, 4)]
    [InlineData("You begin casting Bottle of Adventure III.", 1.50, 2)]
    [InlineData("You begin casting Bottle of Adventure IV.", 1.75, 2)]
    [InlineData("Alba begins casting Bottle of Shared Adventure II.", 1.25, 4)]
    [InlineData("You begin casting Goblet of Adventure II.", 1.25, 8)]
    [InlineData("You begin casting Bottle of Hastened Adventure III.", 1.50, 0.5)]
    [InlineData("You begin casting Bottle of Accelerated Adventure II.", 1.25, 0.5)]
    public void A_potion_is_taken_out_for_as_long_as_it_lasts(string use, double boost, double hours)
    {
        LessonClock clock = After(use, Landed);
        Assert.Equal(boost, clock.Boost(T0.AddMinutes(1)), 6);
        Assert.Equal(1, clock.Normal(boost, T0.AddHours(hours).AddMinutes(-2))!.Value, 6);
        Assert.Null(clock.Normal(1, T0.AddHours(hours))); // the end isn't written: left out around it
        Assert.Equal(1, clock.Boost(T0.AddHours(hours).AddMinutes(2)));
    }

    [Fact]
    public void A_potion_whose_use_is_not_in_the_log_leaves_the_kills_out()
    {
        foreach (LessonClock clock in new[]
                 {
                     After(Landed),
                     After("Alba begins casting Bottle of Adventure II.", Landed), // that one is only on Alba
                     After("You begin casting Bottle of Adventure II.", "Your Bottle of Adventure II spell is interrupted.", Landed),
                 })
        {
            Assert.Null(clock.Normal(1, T0.AddHours(7)));
            Assert.Equal(1, clock.Boost(T0.AddHours(8).AddMinutes(2)));
        }

        // The next known one settles it, and an interrupted use starts nothing.
        LessonClock known = After(Landed, "You begin casting Bottle of Adventure III.", Landed);
        Assert.Equal(1.5, known.Boost(T0.AddMinutes(5)));
        Assert.Equal(1, After("You begin casting Bottle of Adventure II.", "Your Bottle of Adventure II spell is interrupted.").Boost(T0));
    }

    [Fact]
    public void A_potion_waits_like_Lesson_of_the_Devoted()
    {
        LessonClock clock = After("You begin casting Bottle of Adventure III.", Landed);
        clock.Feed(T0.AddMinutes(30), "You have entered The Plane of Knowledge.");
        clock.Feed(T0.AddHours(3), "You have entered Valdeholm.");
        clock.Feed(T0.AddHours(3.5), "You have been slain by a giant!");
        clock.Feed(T0.AddHours(5), "You regain some experience from resurrection. (8.169%)");
        clock = new LessonClock(System.Text.Json.JsonSerializer.Deserialize<LessonState>(System.Text.Json.JsonSerializer.Serialize(clock.State)));
        clock.Feed(T0.AddHours(9), "Welcome to EverQuest!");
        Assert.Equal(1.5, clock.Boost(T0.AddHours(9).AddMinutes(58)));
        Assert.Equal(1, clock.Boost(T0.AddHours(9).AddMinutes(62)));

        clock.Feed(T0.AddHours(9).AddMinutes(10), LessonClock.LandedLine);
        Assert.Null(clock.Normal(1, T0.AddHours(9).AddMinutes(11))); // both at once: how they add up isn't known
        Assert.Equal(1.5, clock.Boost(T0.AddHours(9).AddMinutes(45)));
    }

    private static string At(double minutes, string message) =>
        $"[{T0.AddMinutes(minutes).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] {message}";

    [Fact]
    public void Kills_under_a_potion_count_at_their_normal_experience_live_and_from_logs()
    {
        string log = Path.Combine(_dir, "eqlog_Quillwick_vaniki.txt");
        string text = string.Join("\r\n", At(0, "You have gained a level! Welcome to level 76!"), At(0.1, "You have entered Valdeholm."),
            At(1, "A veteran was slain by Quillwick!"), At(1, "You gain party experience! (0.400%)"),
            At(1.9, "You begin casting Bottle of Adventure II."), At(2, Landed),
            At(3, "A veteran was slain by Quillwick!"), At(3, "You gain party experience! (0.500%)"),
            At(5, "A veteran was slain by Quillwick!"), At(5, "You gain party experience (with a bonus)! (0.500%)")) + "\r\n";
        File.WriteAllText(log, text);
        LevelingStretch read = Assert.Single(LevelingScanner.ScanLog(log, null).Stretches);
        Assert.Equal((1.2, 3), (read.Xp, read.Kills));

        var mobs = new MobExperienceStore();
        Assert.True(mobs.ScanLog(log, "Quillwick", "vaniki", 76));
        Assert.Equal(0.4, mobs.Rows("Quillwick", "vaniki").Single(r => r.Mob == "a veteran").AveragePercent, 4);

        var live = new MobExperienceStore();
        var boosts = new LessonTracker();
        live.SetLevelProvider((_, _) => 76);
        live.SetBoostProbe(boosts.Boost);
        void Say(string message, double minutes)
        {
            boosts.OnLine("Quillwick", "vaniki", message, T0.AddMinutes(minutes));
            live.OnLine("Quillwick", "vaniki", message, T0.AddMinutes(minutes));
        }

        Say("You begin casting Bottle of Adventure II.", 1.9);
        Say(Landed, 2);
        Say("You gain party experience! (0.500%)", 3);
        Say("A veteran was slain by Quillwick!", 3);
        Assert.Equal(0.4, Assert.Single(live.Rows("Quillwick", "vaniki")).TotalPercent, 4);
        Say(Landed, 4); // another one, not known: left out
        Say("You gain party experience! (0.900%)", 5);
        Say("A veteran was slain by Quillwick!", 5);
        Assert.Equal(0.4, Assert.Single(live.Rows("Quillwick", "vaniki")).TotalPercent, 4);
    }

    [Theory]
    [InlineData(true, 1.2, 3, 240)]
    [InlineData(false, 0.4, 1, 80)]
    public void Saved_stretches_lose_the_potion_once_and_are_shared_again(bool known, double xp, int kills, double seconds)
    {
        string log = Path.Combine(_dir, "eqlog_Quillwick_vaniki.txt");
        string text = string.Join("\r\n", At(0, "You have gained a level! Welcome to level 76!"), At(0.1, "You have entered Valdeholm."),
            At(1, "You gain party experience! (0.400%)"), At(1.9, known ? "You begin casting Bottle of Adventure II." : "You sit down."), At(2, Landed),
            At(3, "You gain party experience! (0.500%)"), At(5, "You gain party experience! (0.500%)")) + "\r\n";
        File.WriteAllText(log, text);
        long start = new DateTimeOffset(DateTime.SpecifyKind(T0.AddMinutes(1), DateTimeKind.Local)).ToUnixTimeSeconds();
        string path = Path.Combine(_dir, "leveling.json");
        File.WriteAllText(path, "{\"Version\":3,\"LessonChecked\":true,\"LessonDeathsChecked\":true,\"SizesChecked\":true,\"Levels\":{},\"Logs\":{"
            + System.Text.Json.JsonSerializer.Serialize(log) + ":{\"Offset\":" + text.Length + ",\"Zone\":\"Valdeholm\",\"Level\":76,\"LegacyBonus\":0,\"TaintedUntil\":0}},"
            + "\"Stretches\":[{\"Server\":\"vaniki\",\"Stretch\":{\"Zone\":\"Valdeholm\",\"Level\":76,\"Group\":true,\"Seconds\":240,\"Xp\":1.4,\"Kills\":3,\"Start\":" + start + "}}],"
            + "\"SharedThrough\":{\"vaniki\":" + start + "}}");
        var store = new LevelingStore();
        store.SetStoragePath(path);
        var logs = new[] { (log, "vaniki") };
        Assert.Equal(new[] { log }, store.CorrectLessons(logs));
        LevelingStretch now = Assert.Single(store.Stretches("vaniki"));
        Assert.Equal((xp, kills, seconds), (now.Xp, now.Kills, now.Seconds));
        Assert.Equal(new[] { "vaniki" }, store.Resend);

        // The next scan knows it is still on.
        File.AppendAllText(log, At(6, "You gain party experience! (0.500%)") + "\r\n" + At(8, "You gain party experience! (0.500%)") + "\r\n");
        store.Scan(logs, DateTime.UtcNow);
        Assert.Equal(known ? 2 : 1, store.Stretches("vaniki").Count);

        var again = new LevelingStore();
        again.SetStoragePath(path);
        Assert.Empty(again.CorrectLessons(logs));
    }
}
