using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Session;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.34.3: the experience line of a kill that gains a level is a percent of the new level.</summary>
public sealed class LevelUpExpTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 30, 18, 8, 0);
    private readonly string _dir = Directory.CreateTempSubdirectory("eqolvl").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // Level 50 from the Priest of Discord (25%) to 6.619% into 51, as it really went.
    private static readonly (int Second, string Message)[] Fifty =
    {
        (0, "You LOST 31 levels! You are now level 50!"),
        (60, "You gain party experience! (69.679%)"), // the kills before, in one
        (100, "You gain party experience! (3.041%)"),
        (100, "You have slain a rusted model!"),
        (200, "You have gained a level! Welcome to level 51!"),
        (200, "You gain party experience! (1.305%)"),
        (200, "You have slain a corroded model!"),
        (212, "You gain party experience! (3.670%)"),
        (212, "You have slain an obsolete model!"),
        (250, "You gain party experience! (2.622%)"),
        (250, "You have slain an erratic model!"),
    };

    [Theory]
    [InlineData(2, 0.1429)]
    [InlineData(29, 0.9311)]
    [InlineData(30, 0.4589)]
    [InlineData(31, 1.7299)]
    [InlineData(35, 0.4508)]
    [InlineData(36, 1.8107)]
    [InlineData(40, 0.4441)]
    [InlineData(41, 1.8785)]
    [InlineData(45, 0.4383)]
    [InlineData(46, 1.9361)]
    [InlineData(50, 0.9600)]
    [InlineData(51, 0.4292)]
    [InlineData(52, 0.9223)]
    [InlineData(54, 0.6101)]
    [InlineData(55, 0.9180)]
    [InlineData(59, 0.7144)]
    [InlineData(60, 2.8044)]
    public void The_level_sizes_match_the_level_ups_in_real_logs(int newLevel, double measured) =>
        Assert.Equal(1, LevelUpExp.Ratio(newLevel)!.Value / measured, 2);

    [Fact]
    public void Levels_not_confirmed_are_not_known()
    {
        Assert.Null(LevelUpExp.Ratio(1));
        Assert.Null(LevelUpExp.Ratio(61));
        Assert.Null(LevelUpExp.AtOldLevel(1.5, 81));
    }

    [Fact]
    public void Only_what_was_left_over_counts_toward_the_new_level()
    {
        var tracker = new ExperienceTracker(T0);
        foreach ((int second, string message) in Fifty)
        {
            tracker.OnLine("Alba", message, T0.AddSeconds(second));
        }

        ExperienceRow row = Assert.Single(tracker.Rows(T0.AddSeconds(251)));
        Assert.Equal(51, row.Level);
        Assert.InRange(row.ProgressPercent!.Value, 6.61, 6.63);
        Assert.Equal(69.679 + 3.041 + 3.041 + 3.670 + 2.622, row.XpPercent, 2);

        string log = Path.Combine(_dir, "eqlog_Alba_vaniki.txt");
        File.WriteAllLines(log, Fifty.Select(f => $"[{T0.AddSeconds(f.Second).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] {f.Message}"));
        (int level, double progress) = ExperienceTracker.ScanStartingPoint(log)!.Value;
        Assert.Equal(51, level);
        Assert.InRange(progress, 6.61, 6.63);
    }

    [Fact]
    public void Half_the_kill_starts_the_level_when_the_progress_before_is_not_known()
    {
        var tracker = new ExperienceTracker(T0);
        tracker.OnLine("Alba", "You have gained a level! Welcome to level 51!", T0);
        tracker.OnLine("Alba", "You gain experience! (1.300%)", T0);
        Assert.Equal(0.65, Assert.Single(tracker.Rows(T0.AddSeconds(1))).ProgressPercent!.Value, 3);

        // An experience line well after the level-up is a kill of its own.
        tracker.OnLine("Alba", "You have gained a level! Welcome to level 52!", T0.AddSeconds(60));
        tracker.OnLine("Alba", "You gain experience! (2.000%)", T0.AddSeconds(90));
        Assert.Equal(2, Assert.Single(tracker.Rows(T0.AddSeconds(91))).ProgressPercent!.Value, 3);
    }

    [Fact]
    public void The_mob_gets_what_its_kill_was_worth_live_and_read_back()
    {
        string log = Path.Combine(_dir, "eqlog_Alba_vaniki.txt");
        File.WriteAllLines(log, Fifty.Select(f => $"[{T0.AddSeconds(f.Second).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] {f.Message}"));
        var read = new MobExperienceStore();
        Assert.True(read.ScanLog(log, "Alba", "vaniki", 51));

        var live = new MobExperienceStore();
        int level = 50;
        live.SetLevelProvider((_, _) => level);
        foreach ((int second, string message) in Fifty)
        {
            level = message.Contains("level 51") ? 51 : level;
            live.OnLine("Alba", "vaniki", message, T0.AddSeconds(second));
        }

        live.ResolveExpired(T0.AddMinutes(10));
        foreach (MobExperienceStore store in new[] { read, live })
        {
            MobExperienceRow ding = Assert.Single(store.Rows("Alba", "vaniki"), r => r.Mob.Equals("a corroded model", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(50, ding.Level);
            Assert.Equal(3.041, ding.AveragePercent, 2);
        }
    }

    [Fact]
    public void A_kill_of_unknown_worth_is_left_out()
    {
        string log = Path.Combine(_dir, "eqlog_Alba_vaniki.txt");
        File.WriteAllLines(log, new[]
        {
            "[Wed Dec 30 18:08:00 2026] You gain party experience! (0.500%)",
            "[Wed Dec 30 18:08:00 2026] You have slain a gorilla!",
            "[Wed Dec 30 18:09:00 2026] You have gained a level! Welcome to level 81!",
            "[Wed Dec 30 18:09:00 2026] You gain party experience! (0.420%)",
            "[Wed Dec 30 18:09:00 2026] You have slain a patriarch!",
            "[Wed Dec 30 18:10:00 2026] You gain party experience! (0.430%)",
            "[Wed Dec 30 18:10:00 2026] You have slain a gorilla!",
        });
        var store = new MobExperienceStore();
        Assert.True(store.ScanLog(log, "Alba", "vaniki", 81));
        Assert.Equal(new[] { (81, 0.43), (80, 0.5) }, store.Rows("Alba", "vaniki").Select(r => (r.Level, Math.Round(r.AveragePercent, 3))));
    }

    [Fact]
    public void Session_totals_and_task_rewards_use_the_old_level_too()
    {
        var day = new DayAccumulator("Alba");
        day.Line("You have entered Test Zone.", T0);
        day.Line("You have gained a level! Welcome to level 51!", T0.AddSeconds(5));
        day.Line("You gain party experience! (1.305%)", T0.AddSeconds(5));
        day.Line("You gain party experience! (2.000%)", T0.AddSeconds(15));
        Assert.Equal(5.04, day.XpPercent, 2);

        var tasks = new TaskRewardScanner(new TaskScanState(0, "Test Zone", 50, 0));
        tasks.Feed(T0, "Your task 'Test Task' has been updated.");
        tasks.Feed(T0, "You have gained a level! Welcome to level 51!");
        tasks.Feed(T0, "You gain experience! (1.305%)");
        TaskReward reward = Assert.Single(tasks.Finish());
        Assert.Equal(50, reward.Level);
        Assert.Equal(3.04, reward.Xp, 2);
    }
}
