using EQOverwatch.Core.Drops;
using EQOverwatch.Core.History;
using EQOverwatch.Core.PlatRates;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>v1.16.2: blank loot names, the one-pass sell prices and the usual kill's damage.</summary>
public sealed class V1162Tests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Loot_lines_with_a_blank_mob_name_are_skipped_and_do_not_crash()
    {
        var store = new DropStore();
        store.SetZoneProvider((_, _) => "Testzone");
        store.SetPlayerProbe(name => name == "Testchar");
        for (int i = 0; i < 3; i++)
        {
            store.OnLine("Testchar", "testserver", "--You have looted a Bat Wing from 's corpse.--", T0.AddSeconds(i * 20));
            store.OnLine("Testchar", "testserver", "--A Bat Wing was left on 's corpse.--", T0.AddSeconds(i * 20 + 1));
        }

        store.OnLine("Testchar", "testserver", "You have slain a test bat!", T0.AddSeconds(100));
        store.OnLine("Testchar", "testserver", "--You have looted a Bat Wing from a test bat's corpse.--", T0.AddSeconds(101));
        store.ResolveExpired(T0.AddSeconds(200));

        DropMobRow row = Assert.Single(store.Table("testserver", true));
        Assert.Equal("a test bat", row.Mob);
    }

    [Fact]
    public void Sell_prices_for_a_table_match_one_at_a_time_prices()
    {
        var store = new PlatRateStore();
        store.ReadLines("Tankie", "frostreaver", new[]
        {
            "[Thu Dec 10 10:00:00 2026] You receive 1 platinum from Merchant Pella for the Ruby(s).",
            "[Thu Dec 10 10:01:00 2026] You receive 3 platinum from Merchant Pella for the Ruby(s).",
        });
        store.ReadLines("Other", "teek", new[]
        {
            "[Thu Dec 10 10:00:00 2026] You receive 7 platinum from Merchant Pella for the Ruby(s).",
            "[Thu Dec 10 10:00:00 2026] You receive 5 gold from Merchant Pella for the Bat Wing(s).",
        });

        foreach (string? server in new[] { "frostreaver", "teek", null })
        {
            IReadOnlyDictionary<string, long> all = store.SellPrices(server);
            foreach (string item in new[] { "Ruby", "ruby", "Bat Wing" })
            {
                Assert.Equal(store.SellPrice(server, item), all.TryGetValue(item, out long p) ? p : null);
            }
        }
    }

    [Fact]
    public void The_usual_kill_is_the_median_damage_of_two_or_more_kills()
    {
        BossFight Kill(long damage) => new("a test bat", T0, 60, damage, 1, 0, Killed: true);
        Assert.Null(FightProgress.Usual(new[] { Kill(100) }, "a test bat", null));
        Assert.Equal((200.0, 3), FightProgress.Usual(new[] { Kill(100), Kill(200), Kill(900) }, "a test bat", null));
        FightEstimate estimate = FightProgress.Estimate(new[] { Kill(100), Kill(300) }, "a test bat", null, 100, 10)!;
        Assert.Equal(0.5, estimate.Fraction, 3);
        Assert.Equal(10, estimate.SecondsLeft!.Value, 3);
    }
}
