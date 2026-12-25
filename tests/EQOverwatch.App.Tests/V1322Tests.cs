using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.32.2: the Drop Table of a server with special loot shows its own rate next to the normal one.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task A_special_loot_server_shows_its_own_rate_next_to_the_normal_one()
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
        Assert.Empty(h.Vm.PoolFor("teek"));

        h.Vm.SelectedDropServer = "vaniki";
        DropRowView pawn = h.Vm.DropRows.First(r => r.Name == "orc pawn");
        h.Vm.SelectedDropRow = pawn;
        Assert.True(h.Vm.ShowNormalRate);
        Assert.Equal("Rate Here", h.Vm.DropRateHeader);
        Assert.Equal("10", pawn.Kills);
        Assert.All(h.Vm.DropDetailRows, r => Assert.EndsWith("%", r.NormalRate, StringComparison.Ordinal));
        Assert.StartsWith("Same drops as every server without random loot.", h.Vm.DropPoolText, StringComparison.Ordinal);

        h.Vm.SelectedDropServer = MainViewModel.AllOtherServers;
        Assert.False(h.Vm.ShowNormalRate);
        Assert.Equal("Rate", h.Vm.DropRateHeader);
        Assert.Equal("50", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);
        Assert.Contains("Vaniki's double drops count as single.", h.Vm.DropPoolText, StringComparison.Ordinal);
    }
}
