using System.Net;
using System.Text;
using EQOverwatch.Core.GameNotes;
using EQOverwatch.Core.Sharing;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1260Tests
{
    private static string ListItem(long id, string title, DateTime started, DateTime lastReply) =>
        $@"<div class=""structItem structItem--thread js-threadListItem-{id}"" data-author=""Someone"">
            <div class=""structItem-title""><a href=""/index.php?threads/post-{id}.{id}/"" class="""">{title}</a></div>
            <ul class=""structItem-parts""><li class=""structItem-startDate""><a href=""#""><time class=""u-dt"" data-time=""{new DateTimeOffset(started).ToUnixTimeSeconds()}"">x</time></a></li></ul>
            <a href=""#""><time class=""structItem-latestDate u-dt"" dir=""auto"" data-time=""{new DateTimeOffset(lastReply).ToUnixTimeSeconds()}"">x</time></a>
        </div>";

    private static string NewsPage(int last, params string[] items) =>
        "<html><body>" + string.Concat(items)
        + $@"<li class=""pageNav-page ""><a href=""/index.php?forums/news-and-announcements.2/page-{last}"">{last}</a></li>"
        + @"<a href=""/index.php?forums/game-update-notes-live.9/page-99"">elsewhere</a></body></html>";

    [Fact]
    public async Task News_reads_only_the_last_year_stops_past_it_and_keeps_only_opening_posts()
    {
        DateTime now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
        var pages = new Dictionary<string, string>
        {
            // a pinned thread from 2024 on top, then posts by last reply
            [GameNote.NewsUrl] = NewsPage(83,
                ListItem(1, "Pinned FAQ", new DateTime(2024, 1, 5, 0, 0, 0, DateTimeKind.Utc), new DateTime(2024, 1, 5, 0, 0, 0, DateTimeKind.Utc)),
                ListItem(10, "News about Augments", now.AddDays(-1), now.AddHours(-2)),
                ListItem(9, "Old thread, new reply", now.AddDays(-500), now.AddDays(-3))),
            [GameNote.NewsUrl + "page-2"] = NewsPage(83, ListItem(8, "Spring event", now.AddDays(-200), now.AddDays(-200))),
            [GameNote.NewsUrl + "page-3"] = NewsPage(83, ListItem(7, "Last year", now.AddDays(-400), now.AddDays(-390))),
        };
        var asked = new List<string>();
        var service = new GameNoteService((url, _) =>
        {
            asked.Add(url);
            return Task.FromResult(pages.TryGetValue(url, out string? html) ? html
                : $@"<article class=""message""><div class=""bbWrapper""><p>Opening post {url}</p></div><div class=""js-selectToQuoteEnd""></div></article>");
        }, null, TimeSpan.Zero, GameNote.NewsUrl, TimeSpan.FromDays(365), () => now);

        Assert.Equal(2, await service.CheckAsync(null, CancellationToken.None));
        Assert.Equal(new[] { "News about Augments", "Spring event" }, service.Notes.Select(n => n.Title));
        Assert.DoesNotContain(asked, u => u.EndsWith("page-4", StringComparison.Ordinal)); // page 3 was all older than a year
        Assert.StartsWith("Opening post", service.Notes[0].Body);
        Assert.Equal(83, GameNoteParser.LastPage(pages[GameNote.NewsUrl], GameNote.NewsUrl)); // not the other board's page-99
    }

    private const string Feed = """
        {"eq":{"Beta":{"Beta":{"region_code":"beta","title":"EverQuest","status":"locked","ageSeconds":67}},
        "Live":{"Frostreaver":{"status":"high","ageSeconds":58},"Antonius Bayle (EU)":{"status":"low","ageSeconds":58},"Cazic-Thule":{"status":"down","ageSeconds":3700}},
        "Test":{"Test":{"status":"medium","ageSeconds":58}}}}
        """;

    [Fact]
    public void Server_status_lists_live_first_and_reads_each_status()
    {
        IReadOnlyList<ServerStatus> list = ServerStatus.Parse(Feed);
        Assert.Equal(new[] { "Antonius Bayle (EU)|Up|Low", "Cazic-Thule|Down|—", "Frostreaver|Up|High", "Beta|Locked|—", "Test|Up|Medium" },
            list.Select(s => $"{s.Name}|{s.StatusText}|{s.Population}"));
        Assert.Equal("antoniusbayle", list[0].Key);
        Assert.Equal("cazicthule", list[1].Key);
        Assert.True(list.Single(s => s.Name == "Beta").IsUp);
        Assert.Throws<InvalidDataException>(() => ServerStatus.Parse("""{"eq":{}}"""));
    }

    [Fact]
    public void Only_your_servers_going_down_or_coming_up_are_changes()
    {
        IReadOnlyList<ServerStatus> before = ServerStatus.Parse(Feed);
        IReadOnlyList<ServerStatus> after = ServerStatus.Parse(Feed.Replace("\"high\"", "\"down\"").Replace("\"status\":\"down\",\"ageSeconds\":3700", "\"status\":\"low\",\"ageSeconds\":5"));
        Assert.Empty(ServerStatus.Changes(null, after, new[] { "frostreaver" })); // nothing on the first reading
        var changes = ServerStatus.Changes(before, after, new[] { "frostreaver", "cazic" }); // logs use short names
        Assert.Equal(new[] { "Cazic-Thule up", "Frostreaver down" }, changes.Select(c => $"{c.Server.Name} {(c.CameUp ? "up" : "down")}"));
        Assert.Empty(ServerStatus.Changes(before, after, new[] { "vaniki" }));
        Assert.True(new ServerStatus("The Rathe", "Live", "low", 0).IsOneOf(new[] { "rathe" }));
        Assert.True(new ServerStatus("Antonius Bayle (EU)", "Live", "low", 0).IsOneOf(new[] { "antonius" }));
        Assert.False(new ServerStatus("Test", "Test", "low", 0).IsOneOf(new[] { "teek" }));
    }
    private sealed class Answer : HttpMessageHandler
    {
        private readonly HttpStatusCode _code;
        private readonly string _body;

        public Answer(HttpStatusCode code, string body)
        {
            _code = code;
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(_code) { Content = new StringContent(_body, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public async Task ServerErrorsCarryTheRequestAndTheServersOwnError()
    {
        using var http = new HttpClient(new SharingFailureHandler(new Answer(HttpStatusCode.InternalServerError,
            "{\"error\":\"Something went wrong on the server (a database error).\",\"detail\":\"D1_ERROR: D1 DB is overloaded.\"}")));
        SharingServerException ex = await Assert.ThrowsAsync<SharingServerException>(() =>
            http.PutAsync("https://example.test/v1/mobs/frostreaver/0123456789abcdef0123", new StringContent("{}")));
        Assert.Equal("Something went wrong on the server (a database error).", ex.Message);
        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
        Assert.Equal("PUT mobs/frostreaver", ex.Request); // the install id is left out
        Assert.Equal("D1_ERROR: D1 DB is overloaded.", ex.Detail);

        // Other answers reach the caller as before.
        using var ok = new HttpClient(new SharingFailureHandler(new Answer(HttpStatusCode.Forbidden, "{\"error\":\"No.\"}")));
        Assert.Equal(HttpStatusCode.Forbidden, (await ok.GetAsync("https://example.test/v1/leveling/vaniki")).StatusCode);
    }

    [Fact]
    public void ErrorReportsKeepRequestCodeAndDetailApart()
    {
        var store = new SharingErrorStore();
        DateTime now = new(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);
        store.Add("Mob stats", "Something went wrong.", new[] { "Tankerton" }, "v1.26.0", "EQ Overwatch", now, 500, "GET mobs/frostreaver", "D1_ERROR: overloaded");
        store.Add("Mob stats", "Something went wrong.", new[] { "Tankerton" }, "v1.26.0", "EQ Overwatch", now, 500, "GET mobs/frostreaver", "D1_ERROR: overloaded");
        store.Add("Mob stats", "Something went wrong.", new[] { "Tankerton" }, "v1.26.0", "EQ Overwatch", now, 500, "PUT mobs/frostreaver", "Tankerton timed out");
        IReadOnlyList<SharingError> pending = store.Pending();
        Assert.Equal(2, pending.Count);
        Assert.Equal(2, pending[0].Count);
        Assert.Equal(500, pending[0].Status);
        Assert.Equal("GET mobs/frostreaver", pending[0].Request);
        Assert.Equal("<name> timed out", pending[1].Detail); // names are taken out of the detail too
        Assert.Contains("\"req\":\"GET mobs/frostreaver\"", System.Text.Json.JsonSerializer.Serialize(pending[0]));
    }
}
