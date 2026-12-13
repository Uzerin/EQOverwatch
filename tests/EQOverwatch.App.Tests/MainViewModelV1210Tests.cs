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
            });

            string json = JsonSerializer.Serialize(h.Vm.PhoneSection("community", none, now));
            Assert.Contains("\"ready\":true", json, StringComparison.Ordinal);
            Assert.Contains("9 today · 25 this week · 74 all time", JsonSerializer.Deserialize<JsonElement>(json).GetProperty("players").GetString(), StringComparison.Ordinal);
            JsonElement d = JsonSerializer.Deserialize<JsonElement>(json);
            Assert.Equal("196,858 pp all time", d.GetProperty("platinum").GetString());
            Assert.Equal(2, d.GetProperty("servers").GetArrayLength());
            Assert.Equal("All others", d.GetProperty("servers")[1].GetProperty("name").GetString());
            Assert.Equal(2, d.GetProperty("growth").GetArrayLength());
            Assert.Equal(168, d.GetProperty("heat").GetArrayLength());
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }
}
