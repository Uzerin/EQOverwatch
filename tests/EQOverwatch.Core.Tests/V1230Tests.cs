using System.Globalization;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.GameNotes;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.23.0: the Game Updates notes, taunt results, recipes that still give skill-ups, and the log interval tip.</summary>
public sealed class V1230Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqc1230-" + Guid.NewGuid().ToString("N"));

    public V1230Tests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Stamp(DateTime t) => "[" + t.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] ";

    [Theory]
    [InlineData("Tankard has captured a shard spider's attention!", "Tankard", "a shard spider", TauntOutcome.Full)]
    [InlineData("You capture A shard spider's attention!", "You", "a shard spider", TauntOutcome.Full)]
    [InlineData("You capture a bandit's attention with your unparalleled reproach!", "You", "a bandit", TauntOutcome.Full)]
    [InlineData("Tankard has captured a death beetle's attention with an unparalleled approach!", "Tankard", "a death beetle", TauntOutcome.Full)]
    [InlineData("Tankard was partially successful in capturing froglok krup knight's attention.", "Tankard", "froglok krup knight", TauntOutcome.Partial)]
    [InlineData("Tankard failed to taunt a death beetle.", "Tankard", "a death beetle", TauntOutcome.Failed)]
    [InlineData("Tankard`s warder failed to taunt a death beetle.", "Tankard`s warder", "a death beetle", TauntOutcome.Failed)]
    [InlineData("You have failed to taunt Qua Senshali Xakra.", "You", "Qua Senshali Xakra", TauntOutcome.Failed)]
    [InlineData("You have failed to capture a decaying skeleton's attention.", "You", "a decaying skeleton", TauntOutcome.Failed)]
    public void Taunt_lines_are_read(string line, string who, string mob, TauntOutcome outcome)
    {
        Assert.True(TauntLineParser.TryParse(line, out string taunter, out string target, out TauntOutcome result));
        Assert.Equal((who, mob, outcome), (taunter, target, result));
    }

    [Theory]
    [InlineData("You already have your target's attention.")]
    [InlineData("You capture 's attention!")]
    [InlineData("You are too far away from your target to taunt.")]
    [InlineData("Tankard says, 'I failed to taunt a shard spider.'")]
    [InlineData("Tankard tells the group, 'has captured a mob's attention!'")]
    public void Other_lines_are_not_taunts(string line) =>
        Assert.False(TauntLineParser.TryParse(line, out _, out _, out _));

    [Fact]
    public async Task Taunts_are_counted_once_per_fight_across_logs()
    {
        var t0 = new DateTime(2026, 12, 1, 20, 0, 0);
        var tank = new List<string>();
        var healer = new List<string>();
        for (int s = 0; s <= 20; s += 2)
        {
            tank.Add(Stamp(t0.AddSeconds(s)) + "A shard spider hits YOU for 100 points of damage.");
            tank.Add(Stamp(t0.AddSeconds(s)) + "You slash a shard spider for 50 points of damage.");
            if (s == 2)
            {
                tank.Add(Stamp(t0.AddSeconds(3)) + "You capture a shard spider's attention!");
            }
            else if (s == 8)
            {
                tank.Add(Stamp(t0.AddSeconds(9)) + "You have failed to taunt a shard spider.");
            }
            else if (s == 14)
            {
                tank.Add(Stamp(t0.AddSeconds(15)) + "Tankard was partially successful in capturing a shard spider's attention.");
            }
        }

        healer.Add(Stamp(t0.AddSeconds(3)) + "Tankard has captured a shard spider's attention!"); // the same taunt seen from another log
        healer.Add(Stamp(t0.AddSeconds(4)) + "A shard spider hits Tankard for 100 points of damage.");

        string tankLog = Path.Combine(_dir, "eqlog_Tankard_frostreaver.txt");
        string healerLog = Path.Combine(_dir, "eqlog_Mendalot_frostreaver.txt");
        File.WriteAllLines(tankLog, tank);
        File.WriteAllLines(healerLog, healer);
        var tracker = new LiveDpsTracker();
        tracker.AddKnownPlayer("Tankard");
        tracker.AddKnownPlayer("Mendalot");
        await new HistoricalLogImporter(tracker).ImportAsync(new[] { tankLog, healerLog }, null, null);

        EncounterSnapshot fight = Assert.Single(tracker.Snapshot.All);
        DamageTakenSnapshot row = Assert.Single(fight.DamageTaken!, t => t.Name == "Tankard");
        Assert.Equal((1, 1, 1), (row.TauntsFull, row.TauntsPartial, row.TauntsFailed));
        Assert.Equal(200.0 / 3, row.TauntPercent, 6);
        Assert.Equal("1 full · 1 partial · 1 failed", row.TauntTip);
    }

    [Fact]
    public void Recipe_files_are_read_per_tradeskill()
    {
        File.WriteAllLines(Path.Combine(_dir, "Crafty_frostreaver-Baking-Recipes.txt"), new[] { "1006\tFish Rolls", "1017\tBatwing Crunchies", "", "1006\tFish Rolls" });
        File.WriteAllLines(Path.Combine(_dir, "Crafty_frostreaver-Pottery-Recipes.txt"), new[] { "2001\tUnfired Pie Tin" });
        File.WriteAllLines(Path.Combine(_dir, "Crafty_oakwynd-Pottery-Recipes.txt"), new[] { "2002\tOther Server" });
        File.WriteAllLines(Path.Combine(_dir, "Craftyer_frostreaver-Pottery-Recipes.txt"), new[] { "2003\tOther Character" });

        IReadOnlyList<KnownRecipe> recipes = RecipeFiles.Read(_dir, "Crafty", "frostreaver");

        Assert.Equal(new[]
        {
            new KnownRecipe("Baking", "Batwing Crunchies"),
            new KnownRecipe("Baking", "Fish Rolls"),
            new KnownRecipe("Pottery", "Unfired Pie Tin"),
        }, recipes);
        Assert.Empty(RecipeFiles.Read(null, "Crafty", "frostreaver"));
    }

    [Fact]
    public void Log_interval_is_read_from_eqclient_ini()
    {
        Assert.Null(EqClientIni.ParseLogInterval(new[] { "[Defaults]", "Log=1" }));
        Assert.Equal(0, EqClientIni.ParseLogInterval(new[] { "[Defaults]", "Log=1", "LogInterval=0" }));
        Assert.Equal(1, EqClientIni.ParseLogInterval(new[] { "loginterval = 1" }.Select(l => l.Replace(" ", string.Empty, StringComparison.Ordinal))));
        File.WriteAllLines(Path.Combine(_dir, "eqclient.ini"), new[] { "[Defaults]", "LogInterval=0" });
        Assert.Equal(0, EqClientIni.LogInterval(_dir));
        Assert.Null(EqClientIni.LogInterval(Path.Combine(_dir, "missing")));
    }

    private static string ListItem(long id, string slug, string title, long unix) =>
        $@"<div class=""structItem structItem--thread js-inlineModContainer js-threadListItem-{id}"" data-author=""Someone"">
            <div class=""structItem-title"">
                <a href=""/index.php?threads/{slug}.{id}/"" class="""" data-tp-primary=""on"">{title}</a>
            </div>
            <ul class=""structItem-parts"">
                <li class=""structItem-startDate""><a href=""/index.php?threads/{slug}.{id}/""><time class=""u-dt"" datetime=""x"" data-time=""{unix}"">x</time></a></li>
            </ul>
            <a href=""/index.php?threads/{slug}.{id}/latest""><time class=""structItem-latestDate u-dt"" data-time=""{unix + 999}"">x</time></a>
        </div>";

    private static string ListPage(int last, params string[] items) =>
        "<html><body>" + string.Concat(items)
        + (last > 1 ? $@"<li class=""pageNav-page ""><a href=""/index.php?forums/game-update-notes-live.9/page-{last}"">{last}</a></li>" : string.Empty)
        + "</body></html>";

    private static string ThreadPage(string bodyHtml) =>
        $@"<article class=""message message--post""><article class=""message-body js-selectToQuote"">
            <div class=""bbWrapper"">{bodyHtml}</div>
            <div class=""js-selectToQuoteEnd"">&nbsp;</div></article></article>";

    [Fact]
    public void List_and_thread_pages_are_read()
    {
        string page = ListPage(3,
            ListItem(100, "game-update-faq", "Game Update FAQ", 1600000000),
            ListItem(205, "hotfix-notes-march-2-2026", "Hotfix Notes - March 2, 2026", 1772500000),
            ListItem(204, "game-update-notes-february-18-2026", "Game Update Notes &amp; More - February 18, 2026", 1771400000));

        IReadOnlyList<GameNoteListing> listed = GameNoteParser.ParseList(page);

        Assert.Equal(new long[] { 100, 205, 204 }, listed.Select(l => l.Id));
        Assert.Equal("Game Update Notes & More - February 18, 2026", listed[2].Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1772500000).UtcDateTime, listed[1].PostedUtc);
        Assert.Equal(3, GameNoteParser.LastPage(page));
        Assert.Equal(GameNoteKind.Hotfix, GameNote.KindOf(listed[1].Title));
        Assert.Equal(GameNoteKind.Patch, GameNote.KindOf(listed[2].Title));
        Assert.Equal(GameNoteKind.Other, GameNote.KindOf(listed[0].Title));

        string? body = GameNoteParser.ParseThreadBody(ThreadPage(
            "<h3>Quests &amp; Events&#8203;</h3><ul>\n<li data-xf-list-type=\"ul\">Fixed the crabs.</li>\n<li>Nested<ul><li>Inner item</li></ul></li></ul><br />\n <br />\n<br />\n<i>- The Team</i>"));

        Assert.Equal("## Quests & Events\n• Fixed the crabs.\n• Nested\n  • Inner item\n\n- The Team", body);
        Assert.Null(GameNoteParser.ParseThreadBody("<html>nothing</html>"));
    }

    [Theory]
    [InlineData("2026-12-14", null, "2026-12-16")]          // this month's third Wednesday is still ahead
    [InlineData("2026-12-14", "2026-12-01", "2027-01-20")]  // this month's update is out already
    [InlineData("2026-12-17", null, "2027-01-20")]          // past this month's third Wednesday
    [InlineData("2026-12-16", null, "2026-12-16")]          // today is the day
    public void Next_patch_is_the_third_Wednesday(string today, string? latest, string expected)
    {
        DateTime? patch = latest is null ? null : DateTime.Parse(latest, CultureInfo.InvariantCulture);
        Assert.Equal(DateTime.Parse(expected, CultureInfo.InvariantCulture),
            GameNoteParser.NextPatchDay(DateTime.Parse(today, CultureInfo.InvariantCulture), patch));
    }

    [Fact]
    public async Task The_first_check_reads_everything_and_later_checks_only_new_notes()
    {
        var pages = new Dictionary<string, string>
        {
            [GameNote.ForumUrl] = ListPage(2,
                ListItem(100, "game-update-faq", "Game Update FAQ", 1600000000),
                ListItem(205, "hotfix-notes-march-2-2026", "Hotfix Notes - March 2, 2026", 1772500000)),
            [GameNote.ForumUrl + "page-2"] = ListPage(2, ListItem(204, "game-update-notes-february-18-2026", "Game Update Notes - February 18, 2026", 1771400000)),
        };
        foreach ((long id, string slug) in new[] { (100L, "game-update-faq"), (205L, "hotfix-notes-march-2-2026"), (204L, "game-update-notes-february-18-2026"), (206L, "hotfix-notes-march-9-2026") })
        {
            pages[$"https://forums.everquest.com/index.php?threads/{slug}.{id}/"] = ThreadPage($"<ul><li>Note {id}</li></ul>");
        }

        var asked = new List<string>();
        Task<string> Get(string url, CancellationToken _)
        {
            asked.Add(url);
            return Task.FromResult(pages[url]);
        }

        string path = Path.Combine(_dir, "gamenotes.json");
        var service = new GameNoteService(Get, path, TimeSpan.Zero);
        Assert.Equal(3, await service.CheckAsync(null, CancellationToken.None));
        Assert.True(service.IsComplete);
        Assert.Equal(new long[] { 205, 204, 100 }, service.Notes.Select(n => n.Id));
        Assert.Equal("• Note 205", service.Notes[0].Body);

        // A new hotfix: only page 1 and the new note are read.
        pages[GameNote.ForumUrl] = ListPage(2,
            ListItem(100, "game-update-faq", "Game Update FAQ", 1600000000),
            ListItem(206, "hotfix-notes-march-9-2026", "Hotfix Notes - March 9, 2026", 1773100000),
            ListItem(205, "hotfix-notes-march-2-2026", "Hotfix Notes - March 2, 2026", 1772500000));
        asked.Clear();
        var again = new GameNoteService(Get, path, TimeSpan.Zero); // loaded from disk
        Assert.Equal(3, again.Notes.Count);
        Assert.Equal(1, await again.CheckAsync(null, CancellationToken.None));
        Assert.Equal(new[] { GameNote.ForumUrl, "https://forums.everquest.com/index.php?threads/hotfix-notes-march-9-2026.206/" }, asked);
        Assert.Equal(206, again.Notes[0].Id);
    }

    [Fact]
    public async Task A_failed_first_check_keeps_what_it_read_and_carries_on_later()
    {
        bool fail = true;
        Task<string> Get(string url, CancellationToken _)
        {
            if (url.Contains("page-2", StringComparison.Ordinal) && fail)
            {
                throw new HttpRequestException("offline");
            }

            return Task.FromResult(url.Contains("threads/", StringComparison.Ordinal) ? ThreadPage("<p>Text</p>")
                : url.EndsWith("page-2", StringComparison.Ordinal) ? ListPage(2, ListItem(204, "b", "Hotfix Notes - B", 1771400000))
                : ListPage(2, ListItem(205, "a", "Hotfix Notes - A", 1772500000)));
        }

        string path = Path.Combine(_dir, "gamenotes.json");
        var service = new GameNoteService(Get, path, TimeSpan.Zero);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckAsync(null, CancellationToken.None));
        Assert.False(service.IsComplete);

        fail = false;
        Assert.Equal(2, await service.CheckAsync(null, CancellationToken.None));
        Assert.True(service.IsComplete);
    }
}
