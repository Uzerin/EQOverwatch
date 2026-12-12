using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1200Tests
{
    [Fact]
    public void Community_stats_read_the_service_answer()
    {
        CommunityStats s = CommunityStats.Parse("""
            {"today":7,"week":23,"ever":61,"since":"2026-10-03","k":412580,"d":117204,"i":6310,"h":1284,"downloads":2140,"releases":58,
             "latest":"1.19.2","latestDate":"2026-12-12","servers":[{"s":"frostreaver","today":4,"ever":38,"k":301442,"d":91783,"i":5000,"h":842},
             {"s":"others","today":0,"ever":5,"k":13660,"d":105,"i":40,"h":41}]}
            """);
        Assert.Equal((7, 23, 61, 2140L, "1.19.2"), (s.PlayersToday, s.PlayersWeek, s.PlayersEver, s.Downloads, s.Latest));
        Assert.Equal(2, s.Servers.Count);
        Assert.Equal(new CommunityServer("frostreaver", 4, 38, 301442, 91783, 5000, 842), s.Servers[0]);
        Assert.Equal("Oct 3, 2026", CommunityStats.Day(s.Since));
    }

    [Fact]
    public void Missing_parts_read_as_zero()
    {
        CommunityStats s = CommunityStats.Parse("{}");
        Assert.Equal(0, s.PlayersEver);
        Assert.Empty(s.Servers);
        Assert.Equal("", s.Latest);
    }
}
