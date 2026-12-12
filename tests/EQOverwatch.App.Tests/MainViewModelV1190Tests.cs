using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.ResourceHunter;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.19.0: the Leveling tab ranks zones from every server, with today's Resource Hunter bonus zones first.</summary>
public partial class MainViewModelTests
{
    private static SharedLeveling PooledSample()
    {
        var rows = new List<LevelingRow>();
        foreach ((string server, double rate) in new[] { ("teek", 0.5), ("frostreaver", 2.0) })
        {
            for (int p = 1; p <= 3; p++)
            {
                rows.Add(new LevelingRow("Kael Drakkel", 51, false, "p" + p, 7200, 2 * 20 * rate, 100, Server: server));
                rows.Add(new LevelingRow("Sebilis", 51, false, "p" + p, 7200, 2 * 10 * rate, 100, Server: server));
                rows.Add(new LevelingRow("Lake of Ill Omen", 51, false, "p" + p, 7200, 2 * 15 * rate, 100, Server: server));
            }
        }

        return new SharedLeveling(rows, rows.Select(r => r.Zone).Distinct().ToList(), 6);
    }

    [Fact]
    public void Leveling_ranks_zones_from_every_server_and_lists_every_server()
    {
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.SetPooledLeveling(PooledSample(), DateTime.UtcNow);
        h.Vm.SelectedLevelingServer = "teek";
        h.Vm.LevelingSolo = true;
        h.Vm.LevelingLevel = 54;

        Assert.Contains("bristle", h.Vm.LevelingServers);
        Assert.Equal(new[] { "Kael Drakkel", "Lake of Ill Omen", "Sebilis" }, h.Vm.LevelingZoneRows.Select(z => z.Zone));
        Assert.Equal(new[] { 1, 2, 3 }, h.Vm.LevelingZoneRows.Select(z => z.Rank));
        Assert.All(h.Vm.LevelingZoneRows, z => Assert.Equal("—", z.XpPerHour));
        Assert.Contains("from every server", h.Vm.LevelingScopeText);
        Assert.Equal("Kael Drakkel", h.Vm.LevelingPathRows[0].Zone);
    }

    [Fact]
    public void Today_s_resource_hunter_bonus_zones_come_first()
    {
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.SetPooledLeveling(PooledSample(), DateTime.UtcNow);
        string today = ResourceHunterText.Day(DateTime.UtcNow);
        h.Pipeline.ResourceHunter.SetReported("frostreaver", ResourceBonusSource.Shared, today, new[]
        {
            new ResourceZoneBonus("Sebilis", ResourceBonus.Aa, ResourceBonusSource.Shared, 2),
            new ResourceZoneBonus("Lake of Ill Omen", ResourceBonus.Experience, ResourceBonusSource.Shared, 2),
        });
        h.Vm.SelectedLevelingServer = "frostreaver";
        h.Vm.LevelingSolo = true;
        h.Vm.LevelingLevel = 54;

        Assert.Equal(new[] { "Lake of Ill Omen", "Sebilis", "Kael Drakkel" }, h.Vm.LevelingZoneRows.Select(z => z.Zone));
        Assert.Equal(new[] { true, true, false }, h.Vm.LevelingZoneRows.Select(z => z.Pinned));
    }
}
