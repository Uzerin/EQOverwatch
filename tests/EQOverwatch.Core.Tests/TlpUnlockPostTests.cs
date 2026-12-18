using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class TlpUnlockPostTests
{
    private static readonly DateOnly Day = new(2026, 12, 3);

    [Fact]
    public void A_welcome_post_gives_each_named_server_its_expansions()
    {
        Assert.Equal(new[] { new TlpCalendarEvent("vaniki", 31, Day, null) }, TlpUnlockPosts.Parse("[Vaniki] Welcome to Laurion's Song", Day));
        Assert.Equal(new[] { ("teek", 9), ("teek", 10), ("tormax", 9), ("tormax", 10) },
            TlpUnlockPosts.Parse("[Teek & Tormax] Welcome to Omens of War and Dragons of Norrath!", Day).Select(e => (e.Server, e.Expansion)));
        Assert.Equal(new[] { ("aradune", 21) }, TlpUnlockPosts.Parse("[Aradune] & [Rizlona] WElcome to Call of the Forsaken!", Day).Select(e => (e.Server, e.Expansion)));
        Assert.Equal(new[] { 4 }, TlpUnlockPosts.Parse("[Oakwynd] Welcome to Shadows of Luclin!", Day).Select(e => e.Expansion)); // "The" left out
        Assert.Equal(new[] { 27 }, TlpUnlockPosts.Parse("[Yelinak] Welcome to Torment of Velious!", Day).Select(e => e.Expansion)); // not Velious
        Assert.Equal(80, TlpUnlockPosts.Parse("[Vaniki] Welcome to House of Thule and Level 80!", Day).Single().LevelCap);
        Assert.Empty(TlpUnlockPosts.Parse("Favors of Fortune will be launching soon!", Day));
        Assert.Empty(TlpUnlockPosts.Parse("[Fangbreaker] Welcome to Level 55!", Day));
    }

    [Fact]
    public void Every_kept_post_matches_its_servers_schedule()
    {
        foreach (TlpCalendarEvent e in TlpUnlockPosts.Known())
        {
            TlpUnlock? u = TlpServers.FindBuiltIn(e.Server)!.Unlocks.FirstOrDefault(u => u.Expansions.Contains(e.Expansion));
            Assert.True(u?.Date is { } d && Math.Abs(d.DayNumber - e.Date.DayNumber) <= 1, $"{e.Server} {e.Expansion} {e.Date}: {u?.Date}");
        }
    }

    [Fact]
    public void Vaniki_opened_Laurions_Song_with_level_115()
    {
        TlpUnlock ls = TlpServers.FindBuiltIn("vaniki")!.Unlocks.Single(u => u.Expansions.Contains(31));
        Assert.Equal((new DateOnly(2024, 11, 21), 115), (ls.Date!.Value, ls.LevelCap!.Value));
    }

    [Fact]
    public void A_calendar_unlock_the_schedule_lacks_gets_its_own_row()
    {
        TlpServer vaniki = TlpServers.FindBuiltIn("vaniki")!;
        TlpServer without = vaniki with { Unlocks = vaniki.Unlocks.Where(u => !u.Expansions.Contains(34)).ToList() };
        var day = new DateOnly(2026, 12, 1);

        (IReadOnlyList<TlpServer> servers, int applied) = TlpServers.WithEvents(new[] { without }, new[] { new TlpCalendarEvent("vaniki", 34, day, 120) }, calendar: true);

        Assert.Equal(1, applied);
        TlpUnlock added = servers[0].Unlocks[^1];
        Assert.Equal((34, day, 120, true), (added.Expansions.Single(), added.Date!.Value, added.LevelCap!.Value, added.FromCalendar));
    }

    [Fact]
    public void A_calendar_day_moves_one_expansion_out_of_an_undated_row()
    {
        var day = new DateOnly(2025, 12, 2);
        (IReadOnlyList<TlpServer> servers, _) = TlpServers.WithEvents(new[] { TlpServers.FindBuiltIn("vaniki")! }, new[] { new TlpCalendarEvent("vaniki", 33, day, 120) }, calendar: true);

        var unlocks = servers[0].Unlocks;
        Assert.Equal(day, unlocks.Single(u => u.Expansions.Contains(33)).Date);
        Assert.Equal(new[] { 30, 32 }, unlocks.Single(u => u.Expansions.Contains(30)).Expansions);
        Assert.Null(unlocks.Single(u => u.Expansions.Contains(30)).Date);
    }

    [Fact]
    public void A_post_does_not_replace_a_written_day_but_the_calendar_does()
    {
        TlpServer vaniki = TlpServers.FindBuiltIn("vaniki")!;
        TlpUnlock tss = vaniki.Unlocks.Single(u => u.Expansions.Contains(13));
        var late = tss.Date!.Value.AddDays(1);
        var e = new[] { new TlpCalendarEvent("vaniki", 13, late, null) };

        Assert.Equal(tss.Date, TlpServers.WithEvents(new[] { vaniki }, e, calendar: false).Servers[0].Unlocks.Single(u => u.Expansions.Contains(13)).Date);
        Assert.Equal(late, TlpServers.WithEvents(new[] { vaniki }, e, calendar: true).Servers[0].Unlocks.Single(u => u.Expansions.Contains(13)).Date);
    }
}

public sealed class ZonePlatSaleTests
{
    [Fact]
    public void A_sale_counts_for_the_zones_the_item_was_looted_in_not_the_town()
    {
        var day = new DateTime(2026, 12, 10);
        var ledger = new EQOverwatch.Core.Session.LootLedger();
        var first = new EQOverwatch.Core.Session.DayAccumulator("Testchar", ledger: ledger);
        first.Line("You have entered Valdeholm.", day.AddHours(18));
        first.Line("--You have looted 3 Giant Hide from a frost giant's corpse.--", day.AddHours(18).AddMinutes(5));
        first.Line("You have entered Icefall Glacier.", day.AddHours(19));
        first.Line("--You have looted a Giant Hide from a snow wolf's corpse.--", day.AddHours(19).AddMinutes(5));
        first.Line("You receive 2 platinum from the corpse.", day.AddHours(19).AddMinutes(6));

        var next = new EQOverwatch.Core.Session.DayAccumulator("Testchar", ledger: ledger); // the next day carries the loot and the zone
        next.Line("You have entered Guild Lobby.", day.AddDays(1).AddHours(20));
        next.Line("You receive 8 platinum from Trader Bob for the Giant Hide(s).", day.AddDays(1).AddHours(20).AddMinutes(1));
        next.Line("You receive 5 platinum from Trader Bob for the Moon Rock(s).", day.AddDays(1).AddHours(20).AddMinutes(2)); // not looted: no zone
        next.Line("You receive 9 platinum from Trader Bob for the contents of your bag.", day.AddDays(1).AddHours(20).AddMinutes(3)); // the loot since the last bag sale: 3 Valdeholm, 1 Icefall
        next.Line("You have entered Valdeholm.", day.AddDays(1).AddHours(21));
        next.Line("--You have looted 3 Giant Tooth from a frost giant's corpse.--", day.AddDays(1).AddHours(21).AddMinutes(5));
        next.Line("You have entered Icefall Glacier.", day.AddDays(1).AddHours(21).AddMinutes(30));
        next.Line("--You have looted a Wolf Pelt from a snow wolf's corpse.--", day.AddDays(1).AddHours(21).AddMinutes(35));
        next.Line("You receive 20 platinum from Stackprime`s familiar for the contents of your bag.", day.AddDays(1).AddHours(22));
        next.Line("You receive 4 platinum from Stackprime`s familiar for the contents of your bag.", day.AddDays(1).AddHours(22).AddMinutes(1)); // same trip

        var zones = first.Summary(day.AddHours(23)).ZoneCopper!;
        Assert.Equal(2_000, zones["Icefall Glacier"]);
        var sold = next.Summary(day.AddDays(1).AddHours(23));
        Assert.Equal(46_000, sold.Copper); // every sale still counts for the day
        Assert.Equal((6_000 + 6_750 + 18_000, 2_000 + 2_250 + 6_000), (sold.ZoneCopper!["Valdeholm"], sold.ZoneCopper["Icefall Glacier"])); // bags split 3:1 by items looted
        Assert.False(sold.ZoneCopper.ContainsKey("Guild Lobby"));
    }

    [Fact]
    public void A_bag_sale_is_split_by_the_merchants_prices_for_the_items_in_it()
    {
        var day = new DateTime(2026, 12, 17);
        var ledger = new EQOverwatch.Core.Session.LootLedger();
        var acc = new EQOverwatch.Core.Session.DayAccumulator("Testchar", ledger: ledger);
        acc.Line("You have entered Valdeholm.", day.AddHours(18));
        acc.Line("--You have looted a Diamond from a frost giant's corpse.--", day.AddHours(18).AddMinutes(5));
        acc.Line("--You have looted a Diamond from a frost giant's corpse.--", day.AddHours(18).AddMinutes(6));
        acc.Line("You have entered Icefall Glacier.", day.AddHours(19));
        acc.Line("--You have looted an Elegant Adept's Shard from a snow wolf's corpse.--", day.AddHours(19).AddMinutes(5));
        acc.Line("--You have looted 9 Wolf Pelt from a snow wolf's corpse.--", day.AddHours(19).AddMinutes(6)); // many cheap items: a count split would favor these
        acc.Line("You have entered Guild Lobby.", day.AddHours(20));
        DateTime at = day.AddHours(20).AddMinutes(5);
        acc.Line("Testchar`s familiar told you, 'I'll give you 100 platinum per Diamond'", at);
        acc.Line("Testchar`s familiar told you, 'I'll give you 10 platinum for the Elegant Adept's Shard.'", at);
        acc.Line("Testchar`s familiar told you, 'I'll give you 1 gold per Wolf Pelt'", at);
        acc.Line("Testchar`s familiar told you, 'I'll give you 40 platinum for the Moon Rock.'", at); // not looted: counts nowhere
        acc.Line("Testchar`s familiar told you, 'I'll give you absolutely nothing for the Blunt Silvery Key.'", at);
        acc.Line("You receive  250 platinum 9 gold from Testchar`s familiar for the contents of your bag.", at.AddSeconds(3));

        var sold = acc.Summary(day.AddHours(23));
        Assert.Equal(250_900 + 0, sold.Copper);
        Assert.Equal(200_000, sold.ZoneCopper!["Valdeholm"]);
        Assert.Equal(10_900, sold.ZoneCopper["Icefall Glacier"]);
        Assert.False(sold.ZoneCopper.ContainsKey("Guild Lobby"));
    }
}

public sealed class ChartScaleTests
{
    [Fact]
    public void Axis_tops_round_up_to_1_2_2_5_or_5_times_a_power_of_ten()
    {
        Assert.Equal(10_000, EQOverwatch.Core.Drops.ChartScale.NiceTop(5_300));
        Assert.Equal(1_000, EQOverwatch.Core.Drops.ChartScale.NiceTop(880));
        Assert.Equal(250, EQOverwatch.Core.Drops.ChartScale.NiceTop(210));
        Assert.Equal(1, EQOverwatch.Core.Drops.ChartScale.NiceTop(0));
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(("12.5k", "950", "2M"), (EQOverwatch.Core.Drops.ChartScale.Compact(12_500, inv), EQOverwatch.Core.Drops.ChartScale.Compact(950, inv), EQOverwatch.Core.Drops.ChartScale.Compact(2_000_000, inv)));
    }
}
