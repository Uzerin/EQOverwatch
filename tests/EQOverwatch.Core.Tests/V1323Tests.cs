using System.Globalization;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.32.3: drop rates count kills instead of copies, and the bonus check compares only kills that are alike.</summary>
public sealed class V1323Tests
{
    private static readonly DateTime T0 = new(2026, 12, 24, 21, 0, 0, DateTimeKind.Utc);

    // The drops service's killsThatDropped gives the same answers.
    [Theory]
    [InlineData("100", "110x2", 1)] // two copies from one corpse
    [InlineData("100", "110,130", 1)] // the same, looted one after the other
    [InlineData("100,103", "110x2", 2)] // two killed together, one each
    [InlineData("100,130", "140,150,160", 2)] // never more than were killed
    [InlineData("100,500", "110,510", 2)]
    [InlineData("100,500", "510,520", 2)] // looted one after the other: the older corpse too
    [InlineData("100,130", "140x2", 1)] // looted at the same moment: one corpse
    [InlineData("100", "103", 1)]
    [InlineData("", "100,200,900", 2)] // no kill line seen: once per round of looting
    [InlineData("100", "5000", 1)] // the corpse was long gone, so another kill nobody logged
    public void An_item_counts_once_per_kill(string kills, string drops, int expected)
    {
        List<long> killed = kills.Length == 0 ? new List<long>() : kills.Split(',').Select(k => long.Parse(k, CultureInfo.InvariantCulture)).ToList();
        List<(long, int)> dropped = drops.Split(',').Select(d => d.Split('x'))
            .Select(d => (long.Parse(d[0], CultureInfo.InvariantCulture), d.Length > 1 ? int.Parse(d[1], CultureInfo.InvariantCulture) : 1)).ToList();
        Assert.Equal(expected, DropStore.KillsThatDropped(dropped, killed));
    }

    [Theory]
    [InlineData("random", "Random Loot Servers")]
    [InlineData("others", "Normal Loot Servers")]
    public void The_groups_of_servers_have_names(string key, string name) => Assert.Equal(name, ServerNames.Display(key));

    [Fact]
    public void The_group_size_counts_mercenaries_and_is_unknown_in_a_group_you_joined()
    {
        var setting = new KillSetting();
        void Line(string text, int second) => setting.OnLine(text, T0.AddSeconds(second));
        Assert.Equal(0, setting.Size);
        Line("You have entered Crescent Reach.", 0);
        Line("You have joined the group.", 1);
        Line("You are now the leader of your group.", 1);
        Line("Mercalba has joined the group.", 1);
        Assert.Equal(("Crescent Reach", 2), (setting.Zone, setting.Size));
        Line("Brannoc has joined the group.", 60);
        Line("Mercbran has joined the group.", 60);
        Line("Corvin has joined the group.", 61);
        Assert.Equal(5, setting.Size);
        Line("Mercalba has left the group.", 70);
        Line("Mercalba has joined the group.", 80);
        Assert.Equal(5, setting.Size);
        Assert.Equal(5, KillSetting.From(setting.Save("x", T0), recent: true).Size);
        Assert.Equal(0, KillSetting.From(setting.Save("x", T0), recent: false).Size);
        Line("Corvin has left the group.", 90);
        Assert.Equal(4, setting.Size);
        Line("You have been removed from the group.", 100);
        Assert.Equal(1, setting.Size);
        Line("You have joined the group.", 101);
        Line("Dagna is now the leader of your group.", 130);
        Assert.Equal(0, setting.Size);
    }

    [Fact]
    public void Only_kills_that_are_alike_are_compared()
    {
        var store = new MobExperienceStore();
        store.SetLevelProvider((_, _) => 78);
        var ratios = new List<double>();
        store.LiveKill += (ratio, _, _) => ratios.Add(ratio);
        DateTime t = T0;
        void Say(string text, int plus = 0) => store.OnLine("Alba", "vaniki", text, t.AddSeconds(plus));
        void Kill(string mob, int level, double percent, string kind = "")
        {
            t = t.AddMinutes(1);
            Say($"{mob} glares at you threateningly -- looks kind of dangerous. (Lvl: {level})", -20);
            Say("You begin casting Taunt.", -20);
            Say($"You gain {kind}experience! ({percent.ToString("0.000", CultureInfo.InvariantCulture)}%)");
            Say($"You have slain {mob}!");
            Say("You are thirsty.", 20);
        }

        Say("You have entered Fortress Mechanotus.");
        Kill("a clockwork", 80, 0.307);
        Assert.Empty(ratios);
        Kill("a steam pipe", 80, 0.307); // another mob of that level gives the same
        Assert.Equal(1.0, Assert.Single(ratios), 6);
        Kill("a clockwork", 81, 0.400); // another level
        Kill("a clockwork", 80, 0.150, "party "); // grouped
        Kill("a clockwork", 80, 0.100, "raid ");
        Say("You have entered Meldrath's Majestic Mansion.", 40);
        Kill("a clockwork", 80, 0.425); // another zone
        Assert.Single(ratios);
        Kill("a clockwork", 80, 0.425);
        Assert.Equal(new[] { 1.0, 1.0 }, ratios.Select(r => Math.Round(r, 6)));
        Assert.Equal(7, store.Rows("Alba", "vaniki").Sum(r => r.Kills)); // Experience by mob still counts every kill
    }

    [Fact]
    public void The_usual_amounts_are_read_from_the_log_once_and_kept()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1323").FullName;
        try
        {
            string path = Path.Combine(folder, "mobexperience.json"), log = Path.Combine(folder, "eqlog_Alba_vaniki.txt");
            var lines = new List<string>();
            void Line(int second, string text) =>
                lines.Add($"[{T0.AddSeconds(second).ToLocalTime().ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {text}");
            Line(0, "You have entered Fortress Mechanotus.");
            for (int i = 0; i < 3; i++)
            {
                Line((i * 60) + 10, "A clockwork glares at you threateningly -- looks kind of dangerous. (Lvl: 80)");
                Line((i * 60) + 10, "This creature looks relatively weak.");
                Line((i * 60) + 30, "You gain experience! (0.150%)");
                Line((i * 60) + 30, "You have slain a clockwork!");
            }

            File.WriteAllLines(log, lines);
            File.WriteAllText(path, "{\"NoRewards\":true,\"Entries\":[{\"Server\":\"vaniki\",\"Character\":\"Alba\",\"Level\":78,\"Mob\":\"a rat\",\"Kills\":9,\"Percent\":1}],\"Scanned\":[\"vaniki|Alba\"]}");
            var store = new MobExperienceStore();
            store.SetStoragePath(path);
            Assert.False(store.IsScanned("Alba", "vaniki"));
            Assert.True(store.ScanLog(log, "Alba", "vaniki", 78));
            Assert.Equal(new[] { ("a clockwork", 3), ("a rat", 9) }, // kills the log no longer has stay
                store.Rows("Alba", "vaniki").Select(r => (r.Mob, r.Kills)).OrderBy(r => r.Mob, StringComparer.Ordinal));

            var again = new MobExperienceStore();
            again.SetStoragePath(path);
            again.SetLevelProvider((_, _) => 78);
            Assert.True(again.IsScanned("Alba", "vaniki"));
            var told = new List<(double, int)>();
            again.LiveKill += (ratio, usual, _) => told.Add((Math.Round(ratio, 6), usual));
            DateTime t = T0.AddHours(1);
            again.OnLine("Alba", "vaniki", "You have entered Fortress Mechanotus.", t);
            again.OnLine("Alba", "vaniki", "A clockwork glares at you threateningly -- looks kind of dangerous. (Lvl: 80)", t);
            again.OnLine("Alba", "vaniki", "This creature looks relatively weak.", t);
            again.OnLine("Alba", "vaniki", "You gain experience! (0.300%)", t.AddSeconds(9));
            again.OnLine("Alba", "vaniki", "You have slain a clockwork!", t.AddSeconds(9));
            Assert.Equal((2.0, 3), Assert.Single(told));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
