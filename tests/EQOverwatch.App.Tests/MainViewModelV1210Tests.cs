using System.Globalization;
using System.Text.Json;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>v1.21.0: the phone view's Community tab.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Phone_view_community_shows_the_community_tab_counts_once_read()
    {
        CultureInfo old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            using var h = new Harness();
            var none = new Dictionary<string, string>();
            DateTime now = new(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc);
            Assert.Contains("\"ready\":false", JsonSerializer.Serialize(h.Vm.PhoneSection("community", none, now)), StringComparison.Ordinal);

            h.Vm.SetCommunity(new CommunityStats(9, 25, 74, "2026-10-03", 1, 1, 1, 1, 687, 209, "1.20.6", "2026-12-13",
                new[] { new CommunityServer("frostreaver", 7, 38, 1, 1, 1, 1), new CommunityServer("others", 1, 5, 1, 1, 1, 1) })
            {
                Copper = 196858824, RaidKills = 104, RaidKillsWeek = 2, HeatUtc = Enumerable.Range(0, 168).Select(i => (long)i).ToArray(),
                Growth = new[] { new CommunityWeek("2026-11-29", 4000, 12), new CommunityWeek("2026-12-06", 5000, 20) },
                Raw = """{"today":9,"week":25,"ever":74,"copper":196858824,"servers":[{"s":"frostreaver","today":7,"ever":38},{"s":"others","today":1,"ever":5}]}""",
            });

            // The phone gets the service's answer as it came and draws it with the shared Community script (Phone/PhoneCommunity.js).
            string json = JsonSerializer.Serialize(h.Vm.PhoneSection("community", none, now));
            Assert.Contains("\"ready\":true", json, StringComparison.Ordinal);
            JsonElement c = JsonSerializer.Deserialize<JsonElement>(json).GetProperty("c");
            Assert.Equal(74, c.GetProperty("ever").GetInt32());
            Assert.Equal(196858824, c.GetProperty("copper").GetInt64());
            Assert.Equal("others", c.GetProperty("servers")[1].GetProperty("s").GetString());
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }
}
