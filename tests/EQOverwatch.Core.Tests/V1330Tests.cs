using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Events;
using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.33.0: the in-game calendar's events, read from /calendar exports on top of the dates that come with the app.</summary>
public sealed class V1330Tests
{
    private static string Ics(params (string Start, string End, string Title, string Text)[] events) =>
        "BEGIN:VCALENDAR\r\n" + string.Concat(events.Select(e =>
            $"BEGIN:VEVENT\r\nDTSTART:{e.Start}\r\nDTEND:{e.End}\r\nSUMMARY:{e.Title}\r\nDESCRIPTION:{e.Text}\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n";

    [Fact]
    public void Everything_but_expansion_unlocks_is_an_event()
    {
        IReadOnlyList<GameEvent> events = GameEvents.Parse(Ics(
            ("20270204T140000", "20270204T200000", "Fangbreaker: The Serpent's Spine Unlocks", "x"),
            ("20261201T140000", "20261201T200000", "Vaniki: Favors of Fortune Unlocks and Level Cap Remains at 120", "x"),
            ("20270206T120000", "20270206T130000", "FOF: Raid Tier 2 Unlock", "x"),
            ("20270207T000000", "20270220T230000", "Erollisi: Erollisi Day Celebration", "It is here!<br><br>Seek out <c \"#F07F00\">A Friend</c> in <c \"#66CCFF\">Town</c>\\, or  not."),
            ("20270101T000000", "20270331T230000", "Hot Zones: Find the latest Hot Zone for your level!", "x"),
            ("20261118T060000", "20261118T100000", "Update: Monthly Game Update", "x")), TlpPacific);

        Assert.Equal(new[] { "FOF: Raid Tier 2 Unlock", "Erollisi Day Celebration", "Hot Zones: Find the latest Hot Zone for your level!", "Monthly Game Update" },
            events.Select(e => e.Title));
        Assert.Equal(new[] { false, true, false, false }, events.Select(e => e.Reminds));
        Assert.Equal((new DateOnly(2027, 2, 7), new DateOnly(2027, 2, 20)), (events[1].First, events[1].Last));
        Assert.Equal("It is here!\n\nSeek out A Friend in Town, or not.", events[1].Text);
    }

    private static readonly TimeZoneInfo TlpPacific = TimeZoneInfo.TryFindSystemTimeZoneById("America/Los_Angeles", out TimeZoneInfo? z) ? z
        : TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");

    [Fact]
    public void An_export_replaces_the_built_in_dates_and_adds_the_description()
    {
        IReadOnlyList<GameEvent> all = GameEvents.Combine(new[] { new GameEvent("Erollisi Day Celebration", new DateOnly(2027, 2, 9), new DateOnly(2027, 2, 21), "Text") });
        GameEvent moved = Assert.Single(all, e => e.Title == "Erollisi Day Celebration");
        Assert.Equal((new DateOnly(2027, 2, 9), "Text"), (moved.First, moved.Text));
        Assert.Equal(GameEvents.BuiltIn.Count, all.Count);
        Assert.Equal(2, all.Count(e => e.Title == "Frostfell Celebration")); // this winter's and the next
        Assert.Equal(4, all.Count(e => e.Title.StartsWith("Hot Zones", StringComparison.Ordinal)));
        Assert.All(all, e => Assert.True(e.Last >= e.First));
        Assert.DoesNotContain(all, e => e.Title.Contains("Unlocks", StringComparison.Ordinal));
    }

    [Fact]
    public void Achievements_go_with_their_event_and_keep_their_steps()
    {
        List<AchievementEntry> read = CharacterOutputParser.ParseAchievements(new[]
        {
            "General: Keys", "C\tA Key", "C\t\tA Key",
            "Events: Anniversary", "I\t13th Anniversary Raid", "I\t\tWin", "C\t14th Anniversary Tasks", "C\t\tDo it", "I\t22nd Anniversary Tasks", "I\t\tDo it",
            "Events: Holiday", "I\t2026 Live Events", "I\t\tAchievement: x",
            "I\tFrostfell: Lost Toymakers", "C\t\tZoog in The Great Divide - One", "I\t\tZoog in The Great Divide - Two",
            "Events: Seasonal", "I\tStone Cold Summer Tasks", "I\t\tOnly", "Events: Collections", "I\tFrostfell: Dolls", "I\t\tDoll",
        });
        Assert.Null(read[0].StepList);
        string[] For(string title) => GameEvents.AchievementsFor(new GameEvent(title, default, default), read).Select(a => a.Name).ToArray();
        Assert.Equal(new[] { "Frostfell: Lost Toymakers" }, For("Frostfell Celebration"));
        Assert.Equal(new[] { "13th Anniversary Raid" }, For("5th-13th Anniversary Events"));
        Assert.Equal(new[] { "14th Anniversary Tasks" }, For("14th to 21st Anniversary Events"));
        Assert.Equal(new[] { "22nd Anniversary Tasks" }, For("22nd-Current Anniversary Events"));
        Assert.Equal(new[] { "Stone Cold Summer Tasks" }, For("Stone Cold Summer"));
        Assert.Empty(For("Anniversary: Overseer Quests"));
        Assert.Equal(new[] { new AchievementStep("Zoog in The Great Divide - One", true), new AchievementStep("Zoog in The Great Divide - Two", false) },
            read.Single(a => a.Name == "Frostfell: Lost Toymakers").StepList);
    }

    [Fact]
    public void Saved_achievements_without_their_steps_are_read_again_once()
    {
        string dir = Directory.CreateTempSubdirectory("eqo-events").FullName;
        try
        {
            string file = Path.Combine(dir, "Tester_frostreaver-Achievements.txt");
            File.WriteAllLines(file, new[] { "Events: Holiday", "I\tFrostfell: Lost Toymakers", "I\t\tZoog in The Great Divide - One" });
            var store = new CharacterDataStore();
            Assert.True(store.Import(file));
            Assert.False(store.Import(file));
            CharacterData data = store.Find("Tester", "frostreaver")!;
            data.Achievements = data.Achievements.Select(a => a with { StepList = null }).ToList(); // as 1.32.4 saved it
            Assert.True(store.Import(file));
            Assert.Single(store.Find("Tester", "frostreaver")!.Achievements[0].StepList!);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
