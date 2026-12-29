using System.Globalization;
using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.25.0: task rewards read from the log and ranked for the Leveling tab.</summary>
public class TaskRewardTests
{
    private static string Log(params string[] lines)
    {
        string path = Path.Combine(Path.GetTempPath(), "eqlog_Quillwick_testserver_" + Guid.NewGuid().ToString("N") + ".txt");
        DateTime t = new(2026, 12, 1, 20, 0, 0);
        var text = new List<string>();
        foreach (string line in lines)
        {
            if (line.StartsWith("+", StringComparison.Ordinal))
            {
                t = t.AddSeconds(int.Parse(line[1..], CultureInfo.InvariantCulture));
                continue;
            }

            text.Add("[" + t.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + line);
        }

        File.WriteAllText(path, string.Join("\n", text) + "\n");
        return path;
    }

    [Fact]
    public void A_reward_is_a_task_update_with_solo_experience_and_no_kill_in_the_same_second()
    {
        string path = Log(
            "You have entered Blackfeather Roost.",
            "You have gained a level! Welcome to level 44!",
            "Your legacy server experience bonus for reaching the maximum level has increased to 100%!",
            "+5",
            "Your task 'Roost, The Grove' has been updated.",
            "You gain experience! (17.188%)",
            "You complete the trade with a tame Griffon.",
            "+5",
            "Your task 'Roost, The Cliffs' has been updated.",
            "You gain party experience! (5.920%)",
            "A harpy noble's corpse says, 'You will pay!'",
            "+5",
            "Your task 'Roost, The Cliffs' has been updated.",
            "You gain experience! (2.000%)",
            "A harpy noble has been slain by Quillwick!",
            "+5",
            "Your task 'Roost, The Cliffs' has been updated.",
            "You gain experience! (2.000%)",
            "A harpy noble was slain by Quillwick!", // the wording since March 2026
            "+5",
            "Your task 'Roost, The Cliffs' has been updated.",
            "+1",
            "You gain experience! (3.000%)",
            "+5",
            "Your task 'A Simple Task' has been updated.",
            "You have received a replay timer for 'A Simple Task': 0d:15h:28m:3s remaining.",
            "You gain experience! (19.466%)",
            "You gain party experience! (0.856%)",
            "A royal guardsman was slain by Quillwick!",
            "+5",
            "Your task 'Roost, The Ledge' has been updated.",
            "You have gained an ability point!  You now have 3 ability points.",
            "You gain experience!");
        try
        {
            (IReadOnlyList<TaskReward> rewards, TaskScanState state) = TaskRewardScanner.ScanLog(path, null);
            Assert.Equal(3, rewards.Count);
            Assert.Equal(("Roost, The Grove", "Blackfeather Roost", 44, 8.594, 0), (rewards[0].Task, rewards[0].Zone, rewards[0].Level, rewards[0].Xp, rewards[0].Aa));
            Assert.Equal(("A Simple Task", 9.733), (rewards[1].Task, rewards[1].Xp)); // finished by a kill: the solo experience is the reward
            Assert.Equal(("Roost, The Ledge", 0.0, 1), (rewards[2].Task, rewards[2].Xp, rewards[2].Aa));
            Assert.Equal(new FileInfo(path).Length, state.Offset);
            Assert.Empty(TaskRewardScanner.ScanLog(path, state).Rewards); // read once
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Tasks_list_a_to_z_and_each_level_shows_the_median_of_each_players_reward()
    {
        var rows = new List<SharedTaskRow>
        {
            new("vaniki", "Roost, The Grove", "Blackfeather Roost", 45, "you", 34, 0, 2),
            new("vaniki", "Roost, The Grove", "Blackfeather Roost", 45, "p1", 10, 0, 1),
            new("vaniki", "Roost, The Grove", "Blackfeather Roost", 45, "p2", 60, 0, 3),
            new("vaniki", "Roost, The Grove", "Blackfeather Roost", 50, "p1", 4, 0, 1),
            new("vaniki", "A Simple Task", "Kael Drakkel", 73, "you", 29.2, 0, 3),
            new("vaniki", "A Simple Task", "Valdeholm", 74, "you", 9.0, 0, 1),
            new("vaniki", "A Simple Task", "Barren Coast", 74, "p1", 9.0, 0, 1),
        };
        IReadOnlyList<TaskSummary> list = TaskXpRanking.List(rows);
        Assert.Equal(new[] { "A Simple Task", "Roost, The Grove" }, list.Select(t => t.Task));
        Assert.Equal((45, 50, 7, 3), (list[1].MinLevel, list[1].MaxLevel, list[1].Completions, list[1].Players));
        Assert.Equal(("Kael Drakkel +2", 5, 2), (list[0].Zone, list[0].Completions, list[0].Players)); // done in three zones

        IReadOnlyList<TaskLevel> levels = TaskXpRanking.ByLevel(rows, "roost, the grove");
        Assert.Equal(new[] { 50, 45 }, levels.Select(l => l.Level));
        Assert.Equal((17.0, 6, 3), (levels[1].Xp, levels[1].Completions, levels[1].Players)); // players' 17, 10 and 20 per completion

        byte[] packed = TaskXpRanking.Pack(new[] { new TaskReward("Roost, The Grove", "Blackfeather Roost", 45, 8.5, 0, 1_765_000_000) });
        Assert.Equal(0x1f, packed[0]);
        IReadOnlyList<SharedTaskRow> parsed = TaskXpRanking.Parse("{\"rows\":[{\"v\":\"Vaniki\",\"n\":\"Roost, The Grove\",\"z\":\"Blackfeather Roost\",\"l\":45,\"p\":2,\"x\":17.0,\"a\":0,\"c\":2}]}");
        Assert.Equal(new SharedTaskRow("vaniki", "Roost, The Grove", "Blackfeather Roost", 45, "p2", 17.0, 0, 2), Assert.Single(parsed));
    }

    [Fact]
    public void Missing_levels_are_estimated_once_three_are_seen_and_ability_points_are_kept_apart()
    {
        var rows = new List<SharedTaskRow>
        {
            new("vaniki", "A Simple Task", "Valdeholm", 70, "p1", 24, 0, 1),
            new("vaniki", "A Simple Task", "Valdeholm", 72, "p1", 12, 0, 1),
            new("vaniki", "A Simple Task", "Valdeholm", 76, "p2", 6, 0, 1),
            new("vaniki", "A Simple Task", "Valdeholm", 85, "p2", 0, 2, 1),
        };
        IReadOnlyList<TaskXpLevel> xp = TaskXpRanking.XpByLevel(rows, "A Simple Task");
        Assert.Equal(new[] { 78, 77, 76, 75, 74, 73, 72, 71, 70, 69, 68 }, xp.Select(l => l.Level));
        Assert.Equal(12 * Math.Sqrt(0.5), xp.Single(l => l.Level == 74).Xp, 0.01); // halfway along the curve from 72 to 76
        Assert.True(xp.Single(l => l.Level == 74).Estimated);
        Assert.Equal(48, xp.Single(l => l.Level == 68).Xp, 0.01); // the trend of the two lowest, past the end
        Assert.False(xp.Single(l => l.Level == 72).Estimated);
        Assert.Equal((85, 2.0), (Assert.Single(TaskXpRanking.AaByLevel(rows, "A Simple Task")).Level, TaskXpRanking.AaByLevel(rows, "A Simple Task")[0].Aa));

        Assert.Equal(2, TaskXpRanking.XpByLevel(rows.Take(2), "A Simple Task").Count); // two levels seen: nothing estimated

        rows.Add(new("vaniki", "A Simple Task", "Valdeholm", 90, "p3", 1, 0, 1)); // 14 levels past 76: too far to guess between or beyond
        IReadOnlyList<int> levels = TaskXpRanking.XpByLevel(rows, "A Simple Task").Select(l => l.Level).ToList();
        Assert.Equal(new[] { 90, 76, 75, 74, 73, 72, 71, 70, 69, 68 }, levels);
    }
}
