using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.32.2: the Drop Table of a server with special loot shows its own rate.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task A_special_loot_server_shows_only_its_own_rate()
    {
        using var h = new Harness();
        var service = new FakeSharedDrops();
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.ShareMyDrops = false;
        long morning = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        service.LastMerge = morning;
        foreach ((string server, int kills) in new[] { ("tormax", 40), ("vaniki", 10), ("teek", 50) })
        {
            service.Merged[server] = (morning, 2, MergedFile(kills));
            service.Servers.Add(new MergedServer(server, 2, kills));
        }

        h.Pipeline.Drops.ImportMerged("vaniki", morning, 2, MergedFile(10));
        h.Vm.UseSharedDrops = false;
        h.Vm.UseSharedDrops = true;
        await h.Vm.SharedDropsTask;
        Assert.Equal(new[] { "tormax" }, h.Vm.PoolFor("vaniki"));
        Assert.Contains("vaniki", h.Vm.PoolFor("tormax"));
        Assert.Equal(new[] { "tormax", "vaniki" }, h.Vm.PoolFor("teek").Order()); // known drops only
        Assert.DoesNotContain("teek", h.Vm.PoolFor("tormax").Concat(h.Vm.PoolFor("vaniki")));

        h.Vm.SelectedDropServer = "vaniki";
        DropRowView pawn = h.Vm.DropRows.First(r => r.Name == "orc pawn");
        h.Vm.SelectedDropRow = pawn;
        Assert.Equal("10", pawn.Kills);
        Assert.Equal("100.0%", Assert.Single(h.Vm.DropDetailRows).Rate);
        Assert.StartsWith("The rates are Vaniki's own.", h.Vm.DropPoolText, StringComparison.Ordinal);

        h.Vm.SelectedDropServer = MainViewModel.AllOtherServers;
        Assert.Equal("40", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);
    }
}
