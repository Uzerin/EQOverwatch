using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Experience;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static ExpCell SharedExp(string server, int mob, string zone, double average, int kills = 6, ZoneHeat heat = ZoneHeat.Normal) =>
        new(server, "p1", 77, mob, zone, heat, kills, average, true);

    [Fact]
    public async Task Exp_by_level_fills_a_zone_and_the_modifiers()
    {
        using var h = new Harness((settings, _) => settings.UseSharedLeveling = true);
        double rate = ExpByLevel.RateOn("frostreaver", ExpByLevel.Day(DateTime.UtcNow))!.Value;
        h.Vm.SetSharedExpLevels(new[] { 77, 78, 79 }.SelectMany(m => new[] { SharedExp("frostreaver", m, "Test Hollow", 0.2, m == 79 ? 2 : 9), SharedExp("vaniki", m, "Test Peak", 0.3) })
            .Append(SharedExp("vaniki", 78, "Test Peak", 0.4, heat: ZoneHeat.Hot)).ToList());
        await h.Vm.WorkOutExpAsync();

        Assert.Equal(new[] { "Test Hollow", "Test Peak", "Test Peak (hot)" }, h.Vm.ExpZones.Select(z => z.Label));
        h.Vm.SelectedExpServer = MainViewModel.AllServers;
        h.Vm.SelectedExpZone = h.Vm.ExpZones[0];
        Assert.False(h.Vm.CanShowExpBonus);
        Assert.Equal(new[] { "77", "78", "79" }, h.Vm.ExpMobLevels);
        ExpLevelRowView row = Assert.Single(h.Vm.ExpLevelRows);
        Assert.Equal(new[] { false, false, true }, row.Cells.Select(c => c.Thin));
        Assert.Equal(0.2.ToString("0.00") + "%", row.Cells[0].Text);

        h.Vm.SelectedExpServer = "frostreaver";
        h.Vm.SelectedExpBonus = MainViewModel.WithServerBonus;
        Assert.Equal((0.2 * rate).ToString("0.00") + "%", h.Vm.ExpLevelRows[0].Cells[0].Text);
        await h.Vm.WorkOutExpAsync();
        Assert.Equal("frostreaver", h.Vm.SelectedExpServer); // a picked server stays

        ZoneModifierView peak = h.Vm.ZoneModifierRows.Single(z => z.Zone == "Test Peak"), hollow = h.Vm.ZoneModifierRows.Single(z => z.Zone == "Test Hollow");
        Assert.True(peak.IsKnown && !peak.IsHotKnown);
        Assert.Equal(1.5, double.Parse(peak.Zem) / double.Parse(hollow.Zem), 1);
    }

    [Fact]
    public void The_perk_box_is_saved()
    {
        using var h = new Harness((settings, _) => settings.HasAdventurersPerk = true);
        Assert.True(h.Vm.HasAdventurersPerk);
    }
}
