using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.19.0: leveling zones ranked from every server together.</summary>
public class V1190Tests
{
    private static IEnumerable<LevelingRow> Server(string server, double rate)
    {
        for (int p = 1; p <= 3; p++)
        {
            yield return new LevelingRow("Kael Drakkel", 51, false, "p" + p, 7200, 2 * 20 * rate, 100, Server: server);
            yield return new LevelingRow("Sebilis", 51, false, "p" + p, 7200, 2 * 10 * rate, 100, Server: server);
        }
    }

    [Fact]
    public void A_server_s_experience_rate_does_not_change_the_order_or_the_score()
    {
        var slow = LevelingRanking.RankPooled(Server("teek", 0.5), 51, LevelingMode.Solo);
        var both = LevelingRanking.RankPooled(Server("teek", 0.5).Concat(Server("frostreaver", 2)), 51, LevelingMode.Solo);

        Assert.Equal(new[] { "Kael Drakkel", "Sebilis" }, both.Select(r => r.Zone));
        Assert.Equal(slow[0].XpPerHour, both[0].XpPerHour, 6);
        Assert.Equal(133.333, both[0].XpPerHour, 2); // percent of the server's typical rate
        Assert.Equal(6, both[0].Players);
        Assert.True(both[0].Enough);
    }

    [Fact]
    public void Zones_of_closed_expansions_and_other_bands_are_left_out_but_still_set_the_typical_rate()
    {
        var rows = Server("teek", 1).Append(new LevelingRow("Kael Drakkel", 46, false, "p9", 7200, 500, 10, Server: "teek")).ToList();
        var ranked = LevelingRanking.RankPooled(rows, 51, LevelingMode.Solo, zone => zone != "Kael Drakkel");

        Assert.Equal("Sebilis", Assert.Single(ranked).Zone);
        Assert.Equal(66.667, ranked[0].XpPerHour, 2);
        Assert.Equal("Kael Drakkel", LevelingRanking.PathPooled(rows, 54, LevelingMode.Solo)[0].Best?.Zone);
    }

    [Fact]
    public void The_all_servers_download_names_each_row_s_server()
    {
        SharedLeveling all = HttpLevelingService.Parse("""{"rows":[{"v":"Teek","z":"Sebilis","b":51,"g":0,"p":1,"s":3600,"x":10,"k":5,"c":0,"a":0,"q":0}],"zones":["Sebilis"],"players":1}""");
        Assert.Equal("teek", Assert.Single(all.Rows).Server);
    }
}
