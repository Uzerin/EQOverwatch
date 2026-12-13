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
    public void Money_shared_with_split_is_not_loot_but_a_kills_split_is_even_when_written_first()
    {
        var store = new PlatRateStore();
        store.ReadLines("Tankie", "frostreaver", new[]
        {
            L("10:00:00", "You have entered Valdeholm."),
            L("10:00:30", "You have joined the group."),
            L("10:00:31", "Healie has joined the group."),
            L("10:01:00", "You gain party experience!"),
            L("10:01:00", "You receive 1 platinum as your split (with a bonus)."),
            L("10:01:00", "A frost giant was slain by Healie!"),
            L("10:05:00", "You receive 2 platinum as your split (with a bonus)."), // written before the kill line
            L("10:05:01", "A frost giant was slain by Healie!"),
            L("10:20:00", "Healie shares money with the group."),
            L("10:20:00", "You receive 1642 platinum as your split."),
            L("10:20:30", "You receive 126382 platinum as your split."), // your own /split
            L("10:20:35", "You have slain a frost giant!"),
            L("10:20:40", "You receive 5 platinum as your split."), // nowhere near a kill line
            L("10:31:00", "You have slain a frost giant!"),
        });

        PlatZoneRate rate = Assert.Single(store.Rates(null, null, null, listedOnly: false));
        Assert.Equal((1 + 2) * 2 * 1000, rate.CoinCopper); // only the kills' splits, for both of the group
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

public class PlatShareScheduleTests
{
    private static readonly DateOnly Day1 = new(2026, 12, 4);
    private static readonly DateOnly Day2 = new(2026, 12, 5);

    [Fact]
    public void Shares_only_while_playing_at_once_each_day_then_hourly_reads_and_six_hourly_uploads()
    {
        var schedule = new PlatShareSchedule();
        var t = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        string[] none = Array.Empty<string>();
        string[] frost = { "frostreaver" };

        Assert.Equal((false, 0), Count(schedule.Due(t, Day1, none))); // the app is open, nobody plays
        Assert.Equal((true, 1), Count(schedule.Due(t, Day1, frost))); // the first play of the day
        Assert.Equal((false, 0), Count(schedule.Due(t.AddMinutes(30), Day1, frost)));
        Assert.Equal((true, 0), Count(schedule.Due(t.AddHours(1), Day1, frost))); // hourly read
        Assert.Equal((false, 0), Count(schedule.Due(t.AddHours(3), Day1, none)));
        Assert.Equal((true, 1), Count(schedule.Due(t.AddHours(6), Day1, frost))); // 6-hourly upload
        Assert.Equal((true, 1), Count(schedule.Due(t.AddHours(6.5), Day2, frost))); // just after midnight, still playing
        Assert.Equal((false, 0), Count(schedule.Due(t.AddHours(30), Day2, none))); // left open overnight

        static (bool, int) Count((bool Read, IReadOnlyList<string> Upload) due) => (due.Read, due.Upload.Count);
    }

    [Fact]
    public void Uploads_only_when_a_zone_best_day_changed()
    {
        var schedule = new PlatShareSchedule();
        var best = new List<PlatZoneRate> { new("Velketor's Labyrinth", 2.0, 8_824_000, 0) };
        Assert.True(schedule.Changed("frostreaver", best));
        schedule.Uploaded("frostreaver", best);
        Assert.False(schedule.Changed("frostreaver", new List<PlatZoneRate> { new("Velketor's Labyrinth", 2.0, 8_824_000, 0) }));
        Assert.True(schedule.Changed("frostreaver", new List<PlatZoneRate> { new("Velketor's Labyrinth", 2.0, 9_000_000, 0) }));
        Assert.True(schedule.Changed("vaniki", best));
    }
}

public class SharingStatsTests
{
    [Fact]
    public void Sharing_counts_are_read_per_server_and_for_all()
    {
        var stats = EQOverwatch.Core.Drops.SharingStats.Parse(
            "{\"servers\":[{\"s\":\"vaniki\",\"n\":3,\"k\":10,\"d\":9,\"i\":4},{\"n\":1}],\"all\":{\"n\":5,\"k\":20,\"d\":18,\"i\":7}}");
        Assert.Equal(new EQOverwatch.Core.Drops.SharingCounts(3, 10, 9, 4), Assert.Single(stats.Servers).Value);
        Assert.Equal(new EQOverwatch.Core.Drops.SharingCounts(5, 20, 18, 7), stats.All);
    }
}

public class AnonymousSharingSettingsTests
{
    [Theory]
    [InlineData("{\"SharingDefaultsVersion\":1,\"ShareMyDrops\":false,\"ShareMyLeveling\":false,\"ShareMyMobStats\":false,\"ShareResourceBonuses\":false,\"UseSharedDrops\":true}", false)]
    [InlineData("{\"SharingDefaultsVersion\":1,\"ShareMyDrops\":false,\"ShareMyLeveling\":true,\"ShareMyMobStats\":false,\"ShareResourceBonuses\":false,\"UseSharedDrops\":false}", true)]
    public void Older_files_start_anonymous_sharing_on_only_when_something_was_shared(string json, bool expected)
    {
        string path = Path.Combine(Path.GetTempPath(), "eqo-anon-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, json);
            EQOverwatch.Core.Settings.AppSettings s = new EQOverwatch.Core.Settings.AppSettingsService(path).Load();
            Assert.Equal(expected, s.AnonymousSharing);
            Assert.True(new[] { s.UseSharedDrops, s.ShareMyDrops, s.UseSharedLeveling, s.ShareMyLeveling, s.UseSharedMobStats, s.ShareMyMobStats, s.ShareResourceBonuses, s.CountMeIn }
                .All(v => v == expected));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
