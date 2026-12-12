using EQOverwatch.App.Presentation;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>v1.16.5: the header's player count and the Server picker's players per server.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void The_header_shows_all_players_today_and_the_picker_shows_each_servers_players()
    {
        using var h = new Harness();
        static Dictionary<string, int> Servers(params (string S, int N)[] rows) => rows.ToDictionary(r => r.S, r => r.N, StringComparer.OrdinalIgnoreCase);
        h.Vm.SetPlayerStats(new PlayerStats(6, Servers(("frostreaver", 4), ("vaniki", 2)), Servers(("frostreaver", 20)))
        {
            Active30Days = 58,
            Servers30Days = Servers(("frostreaver", 31), ("vaniki", 15), ("oakwynd", 9)),
        });

        Assert.Equal("6 players today", h.Vm.PlayersText);
        var converter = new ServerPlayersConverter();
        string Label(string server) => (string)converter.Convert(new object[] { server, h.Vm.ServerPlayers }, typeof(string), null!,
            System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal("Frostreaver · 31 players · 4 today", Label("frostreaver"));
        Assert.Equal("Oakwynd · 9 players", Label("oakwynd"));
        Assert.Equal("Tormax", Label("tormax"));
        Assert.Equal("All servers · 58 players · 6 today", Label(MainViewModel.AllServers));

        // An older service without 30-day counts: the last 7 days stand in.
        h.Vm.SetPlayerStats(new PlayerStats(1, Servers(("frostreaver", 1)), Servers(("frostreaver", 3))));
        Assert.Equal(("1 player today", "Frostreaver · 3 players · 1 today"), (h.Vm.PlayersText, Label("frostreaver")));
    }
}
