using EQOverwatch.Core.PlatRates;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class PlatRateTests
{
    private static string L(string time, string message) => $"[Fri Dec 04 {time} 2026] {message}";

    [Fact]
    public void Coin_and_sold_loot_count_over_hunting_time_with_splits_for_the_whole_group()
    {
        var store = new PlatRateStore();
        store.ReadLines("Tankie", "frostreaver", new[]
        {
            L("10:00:00", "You have entered Crystal Caverns."),
            L("10:00:30", "You have joined the group."),
            L("10:00:31", "Healie has joined the group."),
            L("10:00:32", "Slowie has joined the group."),
            L("10:01:00", "You have slain a crystalline spider!"),
            L("10:01:01", "You receive 2 platinum as your split."),
            L("10:01:02", "--You have looted 2 Crystal Shard from a crystalline spider's corpse.--"),
            L("10:06:00", "You have slain a crystalline spider!"),
            L("10:12:00", "You have slain a crystalline spider!"),
            L("10:18:00", "You have slain a crystalline spider!"),
            L("10:24:00", "You have slain a crystalline spider!"),
            L("10:31:00", "You gain party experience!"),
            L("10:31:01", "You receive 1 platinum and 5 gold from the corpse."),
            L("12:00:00", "You receive 6 gold from Merchant Pella for the Crystal Shard(s)."), // the stack of 2 looted since
            L("12:01:00", "Merchant Pella told you, 'I'll give you 2 platinum for the Ice Gem.'"),
        });

        PlatZoneRate rate = Assert.Single(store.Rates(null, null, null));
        Assert.Equal("Crystal Caverns", rate.Zone);
        Assert.Equal(6000 + 1500, rate.CoinCopper); // 2p split among 3, plus a whole corpse
        Assert.Equal(2 * 300, rate.LootCopper); // the sale was for both
        Assert.Equal((30 * 60 + 1 + 60) / 3600.0, rate.Hours, 4); // 10:01:00 to 10:31:01, plus a minute for the first kill
        Assert.Equal(300, store.Price("frostreaver", "Crystal Shard"));
        Assert.Equal(2000, store.Price("frostreaver", "Ice Gem")); // a merchant's quote is the price of one
        Assert.Null(store.Price("frostreaver", "Spider Silk"));
    }

    [Fact]
    public void Idle_gaps_raids_and_short_zones_are_left_out()
    {
        var store = new PlatRateStore();
        var lines = new List<string> { L("09:00:00", "You have entered The Great Divide.") };
        for (int i = 0; i < 40; i++)
        {
            lines.Add(L($"09:{i:00}:00", "You have slain a frost giant!"));
        }

        lines.Add(L("11:00:00", "You have slain a frost giant!")); // after an idle hour: a new stretch
        lines.Add(L("11:00:05", "You receive 10 platinum from the corpse."));
        lines.Add(L("12:00:00", "You have joined the raid."));
        lines.Add(L("12:01:00", "You have slain a frost giant!"));
        lines.Add(L("12:01:01", "You receive 50 platinum as your split."));
        lines.Add(L("12:30:00", "You have entered Velketor's Labyrinth."));
        lines.Add(L("12:30:30", "You have left the raid."));
        lines.Add(L("12:31:00", "You have slain an ice goblin!"));
        lines.Add(L("12:31:05", "You receive 99 platinum from the corpse."));
        store.ReadLines("Tankie", "frostreaver", lines);

        PlatZoneRate divide = Assert.Single(store.Rates(null, null, null));
        Assert.Equal("The Great Divide", divide.Zone);
        Assert.Equal(10000, divide.CoinCopper);
        Assert.Equal((41 * 60 + 5) / 3600.0, divide.Hours, 4); // 09:00 to 09:39 and 11:00:00 to 11:00:05, a minute more for each
        Assert.Equal(2, store.Rates(null, null, null, listedOnly: false).Count);
        Assert.Single(store.BestDays("frostreaver"));
    }

    [Fact]
    public void Prices_are_kept_per_server_read_per_item_quotes_and_use_the_median_sale()
    {
        var store = new PlatRateStore();
        store.ReadLines("Tester", "test", new[]
        {
            L("09:00:00", "Minstrel Eoweril told you, 'I'll give you 238 platinum 9 silver 5 copper per Blue Diamond'"),
            L("09:00:01", "You receive 238095 platinum from Minstrel Eoweril for the Blue Diamond(s)."),
        });
        store.ReadLines("Tankie", "frostreaver", new[]
        {
            L("10:00:00", "You receive 1 platinum from Merchant Pella for the Ruby(s)."),
            L("10:01:00", "You receive 3 platinum from Merchant Pella for the Ruby(s)."),
            L("10:02:00", "You receive 900 platinum from Merchant Pella for the Ruby(s)."),
        });

        Assert.Equal(238095, store.Price("test", "Blue Diamond")); // the quote, not the stack's total
        Assert.Null(store.Price("frostreaver", "Blue Diamond")); // another server's sale doesn't price it
        Assert.Equal(3000, store.Price("frostreaver", "Ruby")); // the median, so one odd sale can't skew it
    }

    [Fact]
    public void Coin_amounts_add_up()
    {
        Assert.Equal(1234, PlatRateStore.Copper("1 platinum, 2 gold, 3 silver and 4 copper"));
        Assert.Equal(0, PlatRateStore.Copper("nothing"));
    }
}
