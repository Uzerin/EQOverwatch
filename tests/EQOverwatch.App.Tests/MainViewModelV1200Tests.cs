using System.Globalization;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_community_tab_shows_counts_and_pools_others()
    {
        CultureInfo old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            using var h = new Harness();
            h.Vm.SetCommunity(new CommunityStats(7, 23, 61, "2026-10-03", 412580, 117204, 6310, 1284, 2140, 58, "1.19.2", "2026-12-12",
                new[] { new CommunityServer("frostreaver", 4, 38, 301442, 91783, 5000, 842), new CommunityServer("others", 0, 5, 13660, 105, 40, 41) }));

            Assert.Equal("7 today · 23 this week · 61 all time", h.Vm.CommunityPlayersText);
            Assert.Equal("2,140 · latest v1.19.2 on Dec 12, 2026 · 58 releases", h.Vm.CommunityDownloadsText);
            Assert.Equal("Oct 3, 2026", h.Vm.CommunitySinceText);
            Assert.Equal(new[] { "Frostreaver", "All others" }, h.Vm.CommunityServers.Select(r => r.Server));
            Assert.Equal("301,442", h.Vm.CommunityServers[0].Kills);

            h.Vm.SetCommunity(new CommunityStats(7, 23, 61, "2026-10-03", 1, 1, 1, 1, 1, 1, "1.20.2", "2026-12-12", Array.Empty<CommunityServer>())
            {
                Copper = 196858824, RaidKills = 120, RaidKillsWeek = 9, HeatUtc = Enumerable.Range(0, 168).Select(i => (long)i).ToArray(),
                Growth = new[] { new CommunityWeek("2026-11-16", 4000, 12) },
            });
            Assert.Equal("196,858 pp all time", h.Vm.CommunityPlatinumText);
            Assert.Equal("120 killed all time · 9 last 7 days", h.Vm.CommunityRaidText);
            Assert.Equal(168, h.Vm.CommunityHeat.Count);
            Assert.Single(h.Vm.CommunityGrowth!);
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }
}
