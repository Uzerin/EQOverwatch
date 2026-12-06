using System.IO;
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

public partial class MainViewModelTests
{
    [Fact]
    public void All_servers_shows_every_server_shared_data_and_the_picker_counts_players_sharing()
    {
        using var h = new Harness();
        h.Vm.UseSharedDrops = true;
        h.Vm.SelectedToolsServer = MainViewModel.AllServers;
        h.Vm.SetSharing(new EQOverwatch.Core.Drops.SharingStats(
            new Dictionary<string, EQOverwatch.Core.Drops.SharingCounts>(StringComparer.OrdinalIgnoreCase)
            {
                ["frostreaver"] = new(18, 100, 90, 40),
                ["vaniki"] = new(9, 50, 45, 20),
            },
            new EQOverwatch.Core.Drops.SharingCounts(25, 150, 135, 55)));

        Assert.Equal("· Shared data: 150 kills · 135 drops · 55 items", h.Vm.SharedDropsText);
        Assert.Equal(25, h.Vm.ServerSharers[MainViewModel.AllServers]);
        var converter = new EQOverwatch.App.Presentation.ServerSharersConverter();
        Assert.Equal("Frostreaver · 18 sharing", converter.Convert(new object[] { "frostreaver", h.Vm.ServerSharers }, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Tormax", converter.Convert(new object[] { "tormax", h.Vm.ServerSharers }, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture));
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void One_anonymous_sharing_switch_turns_every_anonymous_share_on_and_off()
    {
        using var h = new Harness();
        h.Vm.AnonymousSharing = false;
        Assert.False(h.Vm.UseSharedDrops || h.Vm.ShareMyDrops || h.Vm.UseSharedLeveling || h.Vm.ShareMyLeveling
            || h.Vm.UseSharedMobStats || h.Vm.ShareMyMobStats || h.Vm.ShareResourceBonuses || h.Vm.CountMeIn);
        h.Vm.AnonymousSharing = true;
        Assert.True(h.Vm.UseSharedDrops && h.Vm.ShareMyDrops && h.Vm.UseSharedLeveling && h.Vm.ShareMyLeveling
            && h.Vm.UseSharedMobStats && h.Vm.ShareMyMobStats && h.Vm.ShareResourceBonuses && h.Vm.CountMeIn);
        Assert.True(h.Saved().AnonymousSharing);
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void Another_pcs_log_lines_are_watched_and_written_to_a_copy_once()
    {
        using var h = new Harness();
        string dir = Path.Combine(Path.GetTempPath(), "eqo-remote-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "Laptop", "Logs", "eqlog_Remotehealer_frostreaver.txt");
        try
        {
            h.Vm.OnSyncLogLines("Laptop", path, new[] { "[Sat Dec 05 21:00:00 2026] You begin casting Complete Heal." });
            h.Vm.OnSyncLogLines("Laptop", path, new[] { "[Sat Dec 05 21:00:10 2026] You healed Tankie for 7000 hit points by Complete Heal." });

            var log = Assert.Single(h.Vm.Logs, l => l.CharacterName == "Remotehealer");
            Assert.True(log.IsTriggerEnabled);
            Assert.Equal(2, File.ReadAllLines(path).Length);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
