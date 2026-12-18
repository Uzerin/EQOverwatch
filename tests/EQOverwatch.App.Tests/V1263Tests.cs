using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.26.3: Leveling Zones lists ten zones.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Leveling_lists_the_ten_best_zones()
    {
        var rows = new List<LevelingRow>();
        for (int z = 1; z <= 12; z++)
        {
            for (int p = 1; p <= 3; p++)
            {
                rows.Add(new LevelingRow("Zone " + z.ToString("00", System.Globalization.CultureInfo.InvariantCulture), 51, false, "p" + p, 7200, 2 * z, 100, Server: "teek"));
            }
        }

        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.SetPooledLeveling(new SharedLeveling(rows, rows.Select(r => r.Zone).Distinct().ToList(), 3), DateTime.UtcNow);
        h.Vm.SelectedLevelingServer = "teek";
        h.Vm.LevelingSolo = true;
        h.Vm.LevelingLevel = 54;

        Assert.Equal(10, h.Vm.LevelingZoneRows.Count);
        Assert.Equal("Zone 12", h.Vm.LevelingZoneRows[0].Zone);
    }
}
