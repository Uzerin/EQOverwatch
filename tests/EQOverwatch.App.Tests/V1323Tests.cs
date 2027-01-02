using EQOverwatch.App.Presentation;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.32.3: the Drop Table's server list has normal loot servers and random loot servers as one entry each.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task The_drop_table_groups_normal_and_random_loot_servers()
    {
        using var h = new Harness();
        var service = new FakeSharedDrops();
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.ShareMyDrops = false;
        long morning = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        service.LastMerge = morning;
        foreach ((string server, int kills) in new[] { ("oakwynd", 5), ("tormax", 40), ("vaniki", 10), ("teek", 50), ("frostreaver", 7), ("lethar", 3), ("fangbreaker", 2) })
        {
            service.Merged[server] = (morning, 2, MergedFile(kills));
            service.Servers.Add(new MergedServer(server, 2, kills));
        }

        h.Pipeline.Drops.ImportMerged("vaniki", morning, 2, MergedFile(10));
        h.Pipeline.Drops.ImportMerged("teek", morning, 2, MergedFile(50));
        h.Vm.UseSharedDrops = false;
        h.Vm.UseSharedDrops = true;
        await h.Vm.SharedDropsTask;
        Assert.Equal(new[] { "others", "random", "fangbreaker", "lethar", "vaniki" }, h.Vm.DropServers);
        Assert.Equal(new[] { "fangbreaker", "lethar", "oakwynd", "teek", "tormax", "vaniki" }, h.Vm.PoolFor("frostreaver").Order()); // all feed known drops
        Assert.Equal(new[] { "fangbreaker", "lethar", "tormax", "vaniki" }, h.Vm.PoolFor("oakwynd").Order());

        string Kills(string server)
        {
            h.Vm.SelectedDropServer = server;
            return h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills;
        }

        Assert.Equal("45", Kills("others"));
        Assert.Equal("57", Kills("frostreaver")); // with Teek, and no kills of the others
        Assert.Equal("random", h.Vm.SelectedDropServer);
        Assert.StartsWith("From Frostreaver and Teek. Grey", h.Vm.DropPoolText, StringComparison.Ordinal);
        Assert.Equal("10", Kills("vaniki"));
    }

    [Fact]
    public void The_server_groups_show_their_players()
    {
        PlayerStats stats = PlayerStats.Parse("""{"activeToday":1,"serversToday":[],"servers7Days":[],"groupsEver":[{"s":"random","n":70}],"groupsToday":[{"s":"random","n":8}]}""");
        var players = new Dictionary<string, ServerPlayerCount> { ["random"] = new(stats.GroupsEver["random"], stats.GroupsToday["random"]) };
        Assert.Equal("Random Loot Servers · 70 players · 8 today",
            new ServerPlayersConverter().Convert(new object[] { "random", players }, typeof(string), "", System.Globalization.CultureInfo.InvariantCulture));
    }
}
