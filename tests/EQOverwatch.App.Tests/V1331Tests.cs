using System.Globalization;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.33.1: Community's "Latest version" row with the clients updated to it.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Community_shows_the_latest_version_and_the_clients_updated()
    {
        using var h = new Harness();
        h.Vm.SetCommunity(CommunityStats.Parse("""{"ever":1092,"latest":"1.33.1","latestDate":"2026-12-25","latestDownloads":2}"""));
        Assert.Equal("v1.33.1 on Dec 25, 2026 - Clients updated 2/" + 1092.ToString("N0", CultureInfo.CurrentCulture), h.Vm.CommunityLatestText);

        h.Vm.SetCommunity(CommunityStats.Parse("""{"ever":92,"latest":"1.33.1","latestDate":"2026-12-25","latestDownloads":0}"""));
        Assert.EndsWith("Clients updated 0/92", h.Vm.CommunityLatestText);

        h.Vm.SetCommunity(CommunityStats.Parse("""{"ever":92,"latest":"1.33.0","latestDate":"2026-12-25"}""")); // an older service
        Assert.Equal("v1.33.0 on Dec 25, 2026", h.Vm.CommunityLatestText);

        h.Vm.SetCommunity(CommunityStats.Parse("""{"ever":92}""")); // GitHub couldn't be read
        Assert.Equal("—", h.Vm.CommunityLatestText);
    }
}
