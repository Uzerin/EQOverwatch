using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Phone;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class SharedCommunityTests
{
    [Fact]
    public void Both_phone_pages_draw_the_community_tab_from_the_one_shared_file()
    {
        Assert.Contains("function eqoCommunity(c)", PhoneViewPage.CommunityScript);
        Assert.Contains(PhoneViewPage.CommunityScript, PhoneViewPage.Html);
        Assert.DoesNotContain("/*COMMUNITY*/", PhoneViewPage.Html);
        Assert.Contains("last 7 days · ", PhoneViewPage.CommunityScript); // the same words as the app's tab
        Assert.Contains("start Monday at midnight Pacific", PhoneViewPage.CommunityScript);
        Assert.DoesNotContain("`", PhoneViewPage.CommunityScript); // pasted into the service page's template literal
        Assert.DoesNotContain("${", PhoneViewPage.CommunityScript);

        // The drops service's phone page imports the same file (when the service's source is next to the app's).
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "server", "drops-worker", "src", "phone.js")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        if (dir is not null)
        {
            string phone = File.ReadAllText(Path.Combine(dir, "server", "drops-worker", "src", "phone.js"));
            Assert.Contains("src/EQOverwatch.Core/Phone/PhoneCommunity.js", phone);
            Assert.Contains("eqoCommunity(c)", phone);
        }
    }

    [Fact]
    public void This_weeks_counts_and_new_players_are_read()
    {
        CommunityStats stats = CommunityStats.Parse("""{"today":3,"week":9,"ever":40,"weekKills":1200,"weekRaids":2,"weekNew":4,"new30":11,"servers":[]}""");
        Assert.Equal((1200L, 2, 4, 11), (stats.WeekKills, stats.WeekRaids, stats.WeekNewPlayers, stats.NewPlayers30));
        Assert.Contains("\"new30\":11", stats.Raw);
    }
}
