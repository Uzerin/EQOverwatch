using System.Text.Json;
using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Plat_per_hour_lists_hunted_zones_with_shared_potential_and_shows_on_the_phone()
    {
        using var h = new Harness();
        string day = DateTime.Now.ToString("ddd MMM dd", System.Globalization.CultureInfo.InvariantCulture);
        string year = DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var lines = new List<string> { $"[{day} 08:00:00 {year}] You have entered Crystal Caverns." };
        for (int i = 0; i <= 40; i++)
        {
            lines.Add($"[{day} 08:{i:00}:00 {year}] You have slain a crystalline spider!");
            lines.Add($"[{day} 08:{i:00}:01 {year}] You receive 1 platinum from the corpse.");
        }

        h.Vm.PlatRates.ReadLines("Plattank", "frostreaver", lines);
        h.Vm.SetSharedPlat("frostreaver", new Dictionary<string, double> { ["Crystal Caverns"] = 200, ["Kael Drakkel"] = 90 });
        h.Vm.SelectedToolsServer = "frostreaver";
        h.Vm.PlatPeriodIndex = 2;

        Assert.Equal(2, h.Vm.PlatZoneRows.Count);
        Assert.Equal("Crystal Caverns", h.Vm.PlatZoneRows[0].Zone);
        Assert.Equal(MainViewModel.PlatText(41 / ((40 * 60 + 1 + 60) / 3600.0)), h.Vm.PlatZoneRows[0].PlatPerHour);
        Assert.Equal(MainViewModel.PlatText(200), h.Vm.PlatZoneRows[0].Potential);
        Assert.Equal("Kael Drakkel", h.Vm.PlatZoneRows[1].Zone);
        Assert.Equal(string.Empty, h.Vm.PlatZoneRows[1].PlatPerHour);

        string json = JsonSerializer.Serialize(h.Vm.PhoneSection("plat", new Dictionary<string, string> { ["days"] = "all" }, DateTime.UtcNow));
        Assert.Contains("Crystal Caverns", json, StringComparison.Ordinal);
        Assert.Contains("Kael Drakkel", json, StringComparison.Ordinal);
    }
}
