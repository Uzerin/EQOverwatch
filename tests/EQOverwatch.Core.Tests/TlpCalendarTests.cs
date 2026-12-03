using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class TlpCalendarTests
{
    private const string December = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Daybreak Game Company//NONSGML EQEvent//EN\r\n" +
        "BEGIN:VEVENT\r\nDTSTART:20261201T140000\r\nDTEND:20261201T200000\r\nSUMMARY:Vaniki: Favors of Fortune Unlocks and Level Cap Remains at 120\r\n" +
        "DESCRIPTION:Favors of Fortune unlocks and the level cap remains at 120 today on the Vaniki server!\r\nEND:VEVENT\r\n" +
        "BEGIN:VEVENT\r\nDTSTART:20261210T140000\r\nDTEND:20261210T200000\r\nSUMMARY:Fangbreaker: Prophecy of Ro Unlocks\r\nEND:VEVENT\r\n" +
        "BEGIN:VEVENT\r\nDTSTART:20261203T140000\r\nSUMMARY:Yelinak: Torment of Velious Unlocks\r\nEND:VEVENT\r\n" +
        "BEGIN:VEVENT\r\nDTSTART:20261224T140000\r\nSUMMARY:Holiday Hijinks begin!\r\nEND:VEVENT\r\n" +
        "END:VCALENDAR\r\n";

    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.TryFindSystemTimeZoneById("America/Los_Angeles", out TimeZoneInfo? z) ? z
        : TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");

    [Fact]
    public void The_games_calendar_export_gives_each_servers_unlock_day()
    {
        var events = TlpCalendar.Parse(December).OrderBy(e => e.Date).ToList();

        Assert.Equal(3, events.Count); // the holiday event names no server
        DateOnly expected(int day) => TlpCalendar.PacificDay($"202612{day:00}T140000")!.Value; // local time on this machine
        Assert.Equal(new TlpCalendarEvent("vaniki", 34, expected(1), 120), events[0]);
        Assert.Equal(new TlpCalendarEvent("yelinak", 27, expected(3), null), events[1]); // Torment of Velious, not Velious
        Assert.Equal(("fangbreaker", 12), (events[2].Server, events[2].Expansion));
    }

    [Fact]
    public void Local_times_become_the_pacific_day()
    {
        TimeZoneInfo sydney = TimeZoneInfo.CreateCustomTimeZone("Plus10", TimeSpan.FromHours(10), "Plus10", "Plus10");
        Assert.Equal(new DateOnly(2026, 12, 10), TlpCalendar.PacificDay("20261210T140000", Pacific));
        Assert.Equal(new DateOnly(2026, 12, 9), TlpCalendar.PacificDay("20261210T140000", sydney)); // 2 PM there is the evening before in California
        Assert.Equal(new DateOnly(2026, 12, 10), TlpCalendar.PacificDay("20261210"));
    }

    [Fact]
    public void A_calendar_day_replaces_the_built_in_one_and_moves_the_worked_out_days_after_it()
    {
        TlpServer before = TlpServers.FindBuiltIn("fangbreaker")!;
        int i = before.Unlocks.ToList().FindIndex(u => u.Expansions.Contains(12));
        DateOnly day = (before.Unlocks[i].Date ?? new DateOnly(2026, 12, 1)).AddDays(3);

        (IReadOnlyList<TlpServer> servers, int applied) = TlpServers.WithCalendar(new[] { new TlpCalendarEvent("fangbreaker", 12, day, null) });
        TlpServer after = servers.Single(s => s.Key == "fangbreaker");

        Assert.Equal(1, applied);
        Assert.Equal((day, false, true), (after.Unlocks[i].Date!.Value, after.Unlocks[i].Estimated, after.Unlocks[i].FromCalendar));
        if (before.Unlocks[i].Date is not null && i + 1 < before.Unlocks.Count && before.Unlocks[i + 1] is { Estimated: true, Date: { } next })
        {
            Assert.Equal(next.AddDays(3), after.Unlocks[i + 1].Date);
        }

        Assert.Equal(0, TlpServers.WithCalendar(new[] { new TlpCalendarEvent("nowhere", 12, day, null) }).Applied);
    }
}
