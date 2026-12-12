using System.Net;
using System.Text;
using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Sharing;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class SharedSyncTests
{
    private static readonly DateTime Noon = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true, false, false, true)] // the very first open
    [InlineData(false, true, false, true)] // played while the app was open last time
    [InlineData(false, false, true, true)] // a log grew while the app was closed
    [InlineData(false, false, false, false)] // nothing played since: no download
    public void Opening_downloads_only_after_a_character_was_played(bool first, bool playedLastSession, bool logsGrew, bool expected) =>
        Assert.Equal(expected, SharedSyncRules.DownloadOnOpen(first, playedLastSession, logsGrew));

    [Fact]
    public void A_sync_comes_every_6_hours_only_while_a_character_plays()
    {
        Assert.False(SharedSyncRules.SyncDue(Noon, Noon.AddMinutes(-59), playedSinceLastSync: true));
        Assert.True(SharedSyncRules.SyncDue(Noon, Noon.AddHours(-1), playedSinceLastSync: true));
        Assert.False(SharedSyncRules.SyncDue(Noon, Noon.AddHours(-20), playedSinceLastSync: false));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)] // played without the app, then opened and closed it
    [InlineData(false, false, true, true)] // the last close's upload didn't finish
    public void Closing_uploads_only_when_something_was_played(bool sinceUpload, bool beforeOpen, bool pending, bool expected) =>
        Assert.Equal(expected, SharedSyncRules.UploadOnClose(sinceUpload, beforeOpen, pending));

    [Fact]
    public void A_log_that_grew_shrank_or_is_new_counts_as_played()
    {
        var atClose = new Dictionary<string, long> { ["a"] = 100, ["b"] = 50 };
        Assert.False(SharedSyncRules.LogsChanged(atClose, new Dictionary<string, long> { ["a"] = 100, ["b"] = 50 }));
        Assert.True(SharedSyncRules.LogsChanged(atClose, new Dictionary<string, long> { ["a"] = 120, ["b"] = 50 }));
        Assert.True(SharedSyncRules.LogsChanged(atClose, new Dictionary<string, long> { ["a"] = 10, ["b"] = 50 }));
        Assert.True(SharedSyncRules.LogsChanged(atClose, new Dictionary<string, long> { ["a"] = 100, ["c"] = 5 }));
    }

    [Fact]
    public async Task A_closed_gate_answers_shared_downloads_from_the_last_copy()
    {
        string folder = Path.Combine(Path.GetTempPath(), "eqo-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            DateTime now = Noon;
            var gate = new SharedSyncGate(() => now);
            var service = new CountingHandler();
            using var http = new HttpClient(new SharedDataCacheHandler(gate, folder, service));
            var firsts = new Uri("https://example.test/v1/firsts/frostreaver?me=abc");

            // never downloaded: goes out even while the gate is closed, and is kept
            Assert.Equal("answer 1", await http.GetStringAsync(firsts));
            Assert.Equal("answer 1", await http.GetStringAsync(firsts));
            Assert.Equal(1, service.Calls);

            gate.Open(TimeSpan.FromMinutes(5));
            Assert.Equal("answer 2", await http.GetStringAsync(firsts));
            now = now.AddMinutes(6); // the sync is over
            Assert.Equal("answer 2", await http.GetStringAsync(firsts));
            Assert.Equal(2, service.Calls);

            // other addresses and uploads always go out
            await http.GetStringAsync(new Uri("https://example.test/v1/bonuses/frostreaver?day=x"));
            await http.PutAsync(firsts, new StringContent("{}"));
            Assert.Equal(4, service.Calls);

            service.Offline = true;
            gate.Open(TimeSpan.FromMinutes(5));
            Assert.Equal("answer 2", await http.GetStringAsync(firsts)); // offline: the last copy
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("v1/firsts/frostreaver", true)]
    [InlineData("v1/ranking/frostreaver", true)]
    [InlineData("v1/ranking", true)]
    [InlineData("v1/marks", true)]
    [InlineData("v1/merged", true)]
    [InlineData("v1/merged/frostreaver", false)] // the drop table keeps its own copy
    [InlineData("v1/phone/abc", false)]
    [InlineData("v1/bonuses/frostreaver", false)]
    public void Only_the_shared_data_downloads_are_kept(string path, bool kept) =>
        Assert.Equal(kept, SharedDataCacheHandler.IsShared(new Uri("https://example.test/" + path)));

    [Fact]
    public void The_marked_by_count_uses_your_tick_as_it_is_now()
    {
        IReadOnlyDictionary<string, RaidBossMark> marks = HttpRaidBossMarksService.Parse(
            "{\"mobs\":[{\"m\":\"Lord Bob\",\"n\":3,\"me\":1},{\"m\":\"Talendor\",\"n\":2,\"me\":0},{\"m\":\"\",\"n\":5,\"me\":0}]}");

        Assert.Equal(2, marks.Count);
        Assert.Equal(3, RaidBossMarks.Count(marks, "lord bob", tickedHere: true));
        Assert.Equal(2, RaidBossMarks.Count(marks, "Lord Bob", tickedHere: false)); // unticked since the last upload
        Assert.Equal(3, RaidBossMarks.Count(marks, "Talendor", tickedHere: true));
        Assert.Equal(1, RaidBossMarks.Count(marks, "a gnoll", tickedHere: true));
        Assert.Equal(0, RaidBossMarks.Count(marks, "a gnoll", tickedHere: false));
    }

    [Fact]
    public void The_raid_boss_list_sends_each_name_once()
    {
        string body = HttpRaidBossMarksService.Pack(new[] { "Lord Bob", "lord bob", "Talendor", "" });
        Assert.Contains("\"format\":\"EQOverwatchMarks\"", body);
        Assert.Contains("\"mobs\":[\"Lord Bob\",\"Talendor\"]", body);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public bool Offline { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Offline)
            {
                throw new HttpRequestException("offline");
            }

            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("answer " + Calls.ToString(System.Globalization.CultureInfo.InvariantCulture), Encoding.UTF8, "text/plain"),
            });
        }
    }
}
