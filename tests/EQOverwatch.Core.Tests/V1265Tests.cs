using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class TlpLiveLaunchTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);

    [Fact]
    public void Every_unlock_of_the_newest_expansions_has_a_level_cap()
    {
        foreach (TlpServer s in TlpServers.All)
        {
            foreach (TlpUnlock u in s.Unlocks.Where(u => u.Expansions.Contains(33) || u.Expansions.Contains(34)))
            {
                Assert.True(u.LevelCap is not null || u.OpenUndated, $"{s.Name}: {u.Title}");
            }
        }
    }

    [Fact]
    public void No_worked_out_day_comes_before_the_expansions_live_launch()
    {
        foreach (TlpServer s in TlpServers.All)
        {
            foreach (TlpUnlock u in s.Unlocks.Where(u => u.Estimated && u.Date is not null))
            {
                Assert.False(u.Expansions.Contains(34) && u.Date < new DateOnly(2026, 12, 1), $"{s.Name}: {u.Title} {u.Date}");
                Assert.False(u.Expansions.Contains(33) && u.Date < new DateOnly(2025, 12, 2), $"{s.Name}: {u.Title} {u.Date}");
            }
        }
    }

    [Fact]
    public void A_worked_out_day_that_passed_without_news_is_not_announced_and_not_open()
    {
        TlpServer aradune = TlpServers.FindBuiltIn("aradune")!;
        TlpUnlock fof = aradune.Unlocks.Single(u => u.Expansions.Contains(34));
        Assert.True(fof.IsUnannounced(Today));
        Assert.DoesNotContain(34, aradune.OpenExpansions(Today));
        Assert.Contains(33, aradune.OpenExpansions(Today));
        Assert.Equal(130, aradune.LevelCap(Today));
        Assert.Same(fof, aradune.Next(Today));
    }
}
