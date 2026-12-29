using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.34.0: experience by level and zone, and the zones' modifiers.</summary>
public sealed class V1340Tests
{
    private static readonly int Day = new DateOnly(2026, 12, 20).DayNumber;

    // What a kill gives alone at a pair of levels, before the zone's modifier.
    private static double Base(int level, int mob) => 0.3 * Math.Pow(0.85, level - 77) * (1 + ((mob - 78) * 0.07));

    private static DayKillRow Row(string server, int level, int mob, string zone, double modifier, int kills = 6, int? day = null, int group = 5) =>
        new(server, "Tester", new DayKill(level, mob, zone, group, day ?? Day), kills, kills * modifier * Base(level, mob) * GroupShare.FullFactor / GroupShare.ToAlone(group));

    private static IReadOnlyList<ExpCell> Cells(IEnumerable<DayKillRow> rows, Func<string, string, int, ZoneHeat>? heat = null, string player = "you", bool perk = false) =>
        ExpByLevel.Cells(rows, player, perk, heat ?? ((_, _, _) => ZoneHeat.Normal), (_, _, _) => false);

    [Fact]
    public void Zones_are_compared_through_each_other_and_an_odd_amount_does_not_pull_them()
    {
        var rows = new List<DayKillRow>();
        foreach (int level in new[] { 77, 78 })
        {
            foreach (int mob in new[] { 77, 78, 79 })
            {
                rows.Add(Row("bristle", level, mob, "Middle", 1));
                rows.Add(Row("bristle", level, mob, "Low", 0.8));
            }

            foreach (int mob in new[] { 81, 82, 83 }) // High shares no levels with Middle, only with Low
            {
                rows.Add(Row("bristle", level, mob, "Low", 0.8, group: 2));
                rows.Add(Row("bristle", level, mob, "High", 1.5));
            }
        }

        rows.Add(Row("bristle", 79, 83, "Middle", 4, kills: 2)); // a potion
        rows.Add(Row("bristle", 79, 83, "High", 1.5));
        rows.Add(Row("bristle", 70, 78, "Alone", 1));
        ZoneModifiers fit = ExpByLevel.Fit(Cells(rows));

        double middle = fit.Of("middle", ZoneHeat.Normal)!.Value;
        Assert.Equal(1, middle, 2);
        Assert.InRange(fit.Of("Low", ZoneHeat.Normal)!.Value / middle, 0.79, 0.81);
        Assert.InRange(fit.Of("High", ZoneHeat.Normal)!.Value / middle, 1.48, 1.52);
        Assert.False(fit.Of("Alone", ZoneHeat.Normal)!.Known);
    }

    [Fact]
    public void A_bigger_group_of_barely_compared_zones_does_not_hide_the_known_ones()
    {
        var rows = new[] { 77, 78, 79 }.SelectMany(m => new[] { Row("bristle", 77, m, "Middle", 1), Row("bristle", 77, m, "Low", 0.8) })
            .Concat(Enumerable.Range(1, 6).Select(i => Row("bristle", 72, 78, "Rare " + i, 1)));
        ZoneModifiers fit = ExpByLevel.Fit(Cells(rows));
        Assert.True(fit.Of("Middle", ZoneHeat.Normal)!.Known && fit.Of("Low", ZoneHeat.Normal)!.Known);
        Assert.False(fit.Of("Rare 1", ZoneHeat.Normal)!.Known);
    }

    [Fact]
    public void Servers_are_compared_at_a_normal_rate_and_one_without_a_published_rate_once_its_own_is_known()
    {
        int day = new DateOnly(2027, 5, 10).DayNumber;
        double rate = ExpByLevel.RateOn("frostreaver", day)!.Value;
        Assert.NotEqual(1, rate, 2);
        Assert.Null(ExpByLevel.RateOn("bristle", day));

        var frost = new[] { 77, 78, 79, 80 }.SelectMany(m => new[] { Row("frostreaver", 77, m, "Here", rate, day: day), Row("frostreaver", 77, m, "There", rate * 1.2, day: day) });
        var bristle = new[] { 77, 78, 79, 80 }.Select(m => Row("bristle", 77, m, "Here", 2.2, day: day));
        IReadOnlyList<ExpCell> cells = Cells(frost).Concat(Cells(bristle, player: "p1")).ToList();
        ZoneModifiers fit = ExpByLevel.Fit(cells);

        Assert.Equal(2.2, fit.Offsets[("bristle", "p1")], 1);
        var all = ExpByLevel.Table(cells, fit, null, "Here", hot: false);
        Assert.Equal(Base(77, 78), all[(77, 78)].Average, 2);
        Assert.Equal(12, all[(77, 78)].Kills);
        Assert.Equal(2.2 * Base(77, 78), ExpByLevel.Table(cells, fit, "bristle", "Here", hot: false)[(77, 78)].Average, 3);
    }

    [Fact]
    public void The_perk_and_a_bonus_weekend_are_left_out()
    {
        Assert.Equal(Base(77, 78) / 1.05, Assert.Single(Cells(new[] { Row("vaniki", 77, 78, "Here", 1) }, perk: true)).Average * ExpByLevel.RateOn("vaniki", Day) ?? Base(77, 78) / 1.05, 4);

        var rows = Enumerable.Range(0, 5).Select(d => Row("bristle", 77, 78, "Here", d == 2 ? 1.5 : 1, day: Day + d)).ToList();
        Assert.Equal(4, ExpByLevel.WithoutOddDays(rows).Count);
        Assert.Equal(Base(77, 78), Assert.Single(Cells(rows)).Average, 4);
        Assert.Equal(2, ExpByLevel.WithoutOddDays(rows.Skip(1).Take(2).ToList()).Count); // two days don't tell which is the odd one
    }

    [Fact]
    public void Hot_zones_are_known_from_one_game_update_to_the_next()
    {
        long At(int month, int d) => new DateTimeOffset(2026, month, d, 20, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var days = new HotZoneDays(new[] { new HotZoneSighting("bristle", 80, "Valdeholm", At(12, 20), 0) }, new[] { new DateOnly(2026, 11, 18), new DateOnly(2026, 12, 16) });

        Assert.Equal(ZoneHeat.Hot, days.On("bristle", "Valdeholm", new DateOnly(2026, 12, 17).DayNumber)); // seen later in the same period
        Assert.Equal(ZoneHeat.Normal, days.On("bristle", "Fortress Mechanotus", new DateOnly(2026, 12, 17).DayNumber));
        Assert.Equal(ZoneHeat.Unknown, days.On("bristle", "Valdeholm", new DateOnly(2026, 12, 1).DayNumber));
        Assert.Equal(ZoneHeat.Unknown, days.On("teek2", "Valdeholm", new DateOnly(2026, 12, 17).DayNumber));
        Assert.Equal(ZoneHeat.Normal, days.On("bristle", "Gyrospire Beza", new DateOnly(2026, 12, 1).DayNumber)); // in no rotation
        Assert.Equal(new DateOnly(2026, 10, 21), days.Since(new DateOnly(2026, 11, 1))); // before the updates known: the third Wednesday
    }

    [Fact]
    public void Hot_and_normal_kills_of_a_zone_give_the_hot_zone_bonus()
    {
        var rows = new[] { 77, 78, 79 }.SelectMany(m => new[] { Row("bristle", 77, m, "Link", 1), Row("bristle", 77, m, "Turns", 1.1), Row("bristle", 77, m, "Turns", 1.1 * 1.4, day: Day + 40) });
        ZoneModifiers fit = ExpByLevel.Fit(Cells(rows, (_, zone, day) => zone == "Turns" && day > Day ? ZoneHeat.Hot : ZoneHeat.Normal));
        Assert.Equal(1.4, fit.HotBonus!.Value, 2);
    }

    [Fact]
    public void A_shared_file_comes_back_the_same()
    {
        IReadOnlyList<ExpCell> cells = Cells(new[] { Row("bristle", 77, 78, "Here", 1), Row("bristle", 77, 79, "Here", 1) });
        using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(ExpByLevel.Pack(cells)), System.IO.Compression.CompressionMode.Decompress);
        using var doc = System.Text.Json.JsonDocument.Parse(gzip);
        string answer = "{\"players\":[{\"v\":\"bristle\",\"r\":" + doc.RootElement.GetProperty("rated") + ",\"rows\":" + doc.RootElement.GetProperty("rows").GetRawText() + "}]}";
        IReadOnlyList<ExpCell> back = ExpByLevel.Parse(answer);
        Assert.Equal(2, back.Count);
        Assert.Equal((77, 78, "Here", 6, false), (back[0].Level, back[0].MobLevel, back[0].Zone, back[0].Kills, back[0].Rated));
        Assert.Equal(cells[0].Average, back[0].Average, 3);
    }

    [Theory]
    [InlineData("You have entered the Drunken Monkey stance adequately.", null)]
    [InlineData("You have entered The Bazaar.", "The Bazaar")]
    public void A_monk_stance_is_no_zone(string line, string? zone) => Assert.Equal(zone, ZoneTracker.ParseZone(line));

    [Fact]
    public void Only_conned_normal_kills_are_kept_per_day_and_stay_when_the_log_is_read_again()
    {
        string dir = Path.Combine(Path.GetTempPath(), "v1340-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "eqlog_Tester_bristle.txt");
            string Con(string mob, int level, string at, string mark = "") => $"[Sun Dec 20 {at} 2026] {mob}{mark} scowls at you, ready to attack -- looks like quite a gamble. (Lvl: {level})";
            string[] Kill(string mob, string at) => new[] { $"[Sun Dec 20 {at} 2026] You have slain {mob}!", $"[Sun Dec 20 {at} 2026] You gain experience! (0.500%)" };
            File.WriteAllLines(log, new[] { "[Sun Dec 20 11:59:00 2026] You have entered Test Hollow." }
                .Append(Con("A dusty rat", 12, "12:00:00")).Concat(Kill("a dusty rat", "12:00:20"))
                .Append(Con("A dusty rat", 12, "12:01:00")).Append("[Sun Dec 20 12:01:00 2026] This creature looks relatively weak.").Concat(Kill("a dusty rat", "12:07:20"))
                .Append(Con("Old Whiskers", 12, "12:10:00", " - a rare creature -")).Concat(Kill("Old Whiskers", "12:10:20"))
                .Concat(Kill("a plain bat", "12:20:00")));
            var store = new MobExperienceStore();
            store.SetStoragePath(Path.Combine(dir, "mobexperience.json"));
            store.ScanLog(log, "Tester", "bristle", 12);
            DayKillRow row = Assert.Single(store.DayKills());
            Assert.Equal((12, "Test Hollow", 1, 0.5), (row.Kill.MobLevel, row.Kill.Zone, row.Kills, Math.Round(row.Percent, 3)));
            store.Flush();

            File.WriteAllLines(log, new[] { "[Tue Dec 22 11:59:00 2026] You have entered Test Hollow.", Con("A dusty rat", 13, "12:00:00").Replace("Sun Dec 20", "Tue Dec 22", StringComparison.Ordinal) }
                .Concat(Kill("a dusty rat", "12:00:20").Select(l => l.Replace("Sun Dec 20", "Tue Dec 22", StringComparison.Ordinal))));
            var again = new MobExperienceStore();
            again.SetStoragePath(Path.Combine(dir, "mobexperience.json"));
            Assert.Single(again.DayKills());
            again.ScanLog(log, "Tester", "bristle", 12);
            Assert.Equal(new[] { 12, 13 }, again.DayKills().Select(d => d.Kill.MobLevel).Order()); // the older day was moved to the archive
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
