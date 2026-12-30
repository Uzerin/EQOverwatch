using System.IO;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.34.2: a zone's best mobs are the ones with the fewest hit points for the experience, up to 20.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task Best_mobs_are_ranked_by_hit_points_per_percent()
    {
        using Harness h = new((settings, dir) =>
        {
            string path = Path.Combine(dir, "eqlog_Alba_teek.txt");
            File.WriteAllText(path, "[Wed Dec 23 10:00:00 2026] You have entered Zone 01.\r\n");
            settings.WatchedLogs.Add(new WatchedLogSettings { FilePath = path });
        });
        var regen = new List<SharedRegen> { new("a big one", 0, 20000, 9, "Zone 01"), new("a small one", 0, 5000, 9, "Zone 01"), new("a capped one", 0, 900, 9, "Zone 01") };
        var levels = new[] { "a big one", "a small one", "a capped one", "a mystery" }.Concat(Enumerable.Range(1, 30).Select(i => $"a filler {i}"))
            .Select(m => new SharedLevel(m, "Zone 01", 50, 52)).ToList();
        h.Vm.UseSharedMobStats = true;
        h.Vm.ConfigureMobStats(new FakeMobStats { Everyone = new SharedMobStats(regen, levels, Array.Empty<SharedResist>(), Array.Empty<ServerBest>(), 1) });
        h.Vm.Refresh();
        await h.Vm.MobStatsTask;

        MobExperienceStore store = h.Pipeline.MobExperience;
        store.SetLevelProvider((_, _) => 54);
        DateTime t = DateTime.UtcNow.AddHours(-3);
        store.OnLine("Alba", "teek", "You have entered Zone 01.", t);
        void Kill(string mob, params string[] amounts)
        {
            foreach (string xp in amounts)
            {
                t = t.AddSeconds(30);
                store.OnLine("Alba", "teek", $"You have slain {mob}!", t);
                store.OnLine("Alba", "teek", $"You gain party experience! ({xp}%)", t);
                store.OnLine("Alba", "teek", "You are thirsty.", t.AddSeconds(5));
            }
        }

        Kill("a big one", "2.000", "2.000", "0.000", "0.000", "0.000", "50.000"); // 10,000 per 1%
        Kill("a small one", "1.000"); // 5,000 per 1%
        Kill("a capped one", "0.000");
        Kill("a mystery", "3.000"); // hit points not known

        List<LevelingRow> rows = Enumerable.Range(1, 3).Select(p => new LevelingRow("Zone 01", 51, false, "p" + p, 7200, 2, 100, Server: "teek")).ToList();
        h.Vm.UseSharedLeveling = true;
        h.Vm.SetPooledLeveling(new SharedLeveling(rows, new List<string> { "Zone 01" }, 3), DateTime.UtcNow);
        h.Vm.SelectedLevelingServer = "teek";
        h.Vm.LevelingExp = true;
        h.Vm.LevelingLevel = 54;
        h.Vm.SelectedLevelingZone = null;
        h.Vm.SelectedLevelingZone = Assert.Single(h.Vm.LevelingZoneRows);

        Assert.Equal(20, h.Vm.LevelingBestMobs.Count);
        Assert.Equal(new[] { "a small one", "a big one", "a mystery" }, h.Vm.LevelingBestMobs.Take(3).Select(m => m.Mob));
        var big = h.Vm.LevelingBestMobs[1];
        Assert.Equal((2.0.ToString("0.00") + "%", 10000.ToString("N0"), 6), (big.XpPerKill, big.HpPerPercent, big.Kills));
        Assert.Equal((3.0.ToString("0.00") + "%", "—"), (h.Vm.LevelingBestMobs[2].XpPerKill, h.Vm.LevelingBestMobs[2].HpPerPercent));
        Assert.All(h.Vm.LevelingBestMobs.Skip(3), m => Assert.Equal(("—", "—"), (m.XpPerKill, m.HpPerPercent)));
    }
}
