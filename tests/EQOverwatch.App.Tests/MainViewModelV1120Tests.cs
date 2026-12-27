using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Firsts;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static string AddLog(Harness h, string name, string server)
    {
        string path = Path.Combine(h.Dir, $"eqlog_{name}_{server}.txt");
        File.WriteAllLines(path, new[] { "[Wed May 27 12:00:00 2026] Welcome to EverQuest!" });
        h.Vm.Logs.AddFile(path);
        return path;
    }

    [Fact]
    public void The_tabs_server_boxes_follow_the_top_bar_until_picked_by_hand()
    {
        using var h = new Harness();
        AddLog(h, "Kaelith", "frostreaver");
        AddLog(h, "Borvik", "oakwynd");
        h.Vm.Refresh();

        h.Vm.SelectedToolsServer = "oakwynd";
        h.Vm.Refresh();
        Assert.Equal("oakwynd", h.Vm.SelectedFirstsServer);
        Assert.Equal("oakwynd", h.Vm.SelectedRankingServer);

        h.Vm.SelectedFirstsServer = "frostreaver";
        h.Vm.MarkServerPickedByHand("Firsts");
        h.Vm.SelectedToolsServer = "frostreaver";
        h.Vm.Refresh();
        h.Vm.SelectedToolsServer = "oakwynd";
        h.Vm.Refresh();

        Assert.Equal("frostreaver", h.Vm.SelectedFirstsServer); // picked by hand: kept
        Assert.Equal("oakwynd", h.Vm.SelectedRankingServer);
        Assert.True(h.Vm.IsServerPickedByHand("Firsts"));
    }

    [Fact]
    public void The_first_open_downloads_shared_data()
    {
        using var h = new Harness();
        AddLog(h, "Kaelith", "frostreaver");
        h.Vm.Refresh();

        Assert.True(h.Vm.SharedDownloadsOpen);
        Assert.False(h.Vm.SharedUploadsOpen);
    }

    [Fact]
    public void Opening_without_playing_since_the_last_close_downloads_nothing_and_closing_uploads_nothing()
    {
        string? log = null;
        using var h = new Harness((s, dir) =>
        {
            log = Path.Combine(dir, "eqlog_Kaelith_frostreaver.txt");
            File.WriteAllText(log, "[Wed May 27 12:00:00 2026] Welcome to EverQuest!\n");
            s.ShareMyDrops = true;
            s.SharedSyncClosedUtc = DateTime.UtcNow.AddHours(-3);
            s.SharedSyncPlayedLastSession = false;
            s.SharedSyncLogSizes = new Dictionary<string, long> { [log] = new FileInfo(log).Length };
        });
        h.Vm.Logs.AddFile(log!);
        h.Vm.Refresh();

        Assert.False(h.Vm.SharedDownloadsOpen);
        Assert.False(h.Vm.NeedsCloseSync);
    }

    [Fact]
    public void A_log_that_grew_while_the_app_was_closed_downloads_on_open_and_uploads_on_close()
    {
        string? log = null;
        using var h = new Harness((s, dir) =>
        {
            log = Path.Combine(dir, "eqlog_Kaelith_frostreaver.txt");
            File.WriteAllText(log, "[Wed May 27 12:00:00 2026] Welcome to EverQuest!\n");
            s.ShareMyDrops = true;
            s.SharedSyncClosedUtc = DateTime.UtcNow.AddHours(-3);
            s.SharedSyncLogSizes = new Dictionary<string, long> { [log] = 5 }; // played since
        });
        h.Vm.Logs.AddFile(log!);
        h.Vm.Refresh();

        Assert.True(h.Vm.SharedDownloadsOpen);
        Assert.True(h.Vm.NeedsCloseSync);
        Assert.True(h.Vm.BuildSettings().SharedSyncClosedUtc is not null);
    }

    [Fact]
    public async Task Closing_sends_what_was_played_and_remembers_when()
    {
        string? log = null;
        using var h = new Harness((s, dir) =>
        {
            log = Path.Combine(dir, "eqlog_Kaelith_frostreaver.txt");
            File.WriteAllText(log, "[Wed May 27 12:00:00 2026] Welcome to EverQuest!\n");
            s.ParticipateClassRanking = true;
            s.RankingBackfillRead = 1;
            s.SharedSyncClosedUtc = DateTime.UtcNow.AddHours(-3);
            s.SharedSyncLogSizes = new Dictionary<string, long> { [log] = 5 };
        });
        var marks = new FakeMarks();
        h.Vm.ConfigureRaidBossMarks(marks);
        h.Vm.Logs.AddFile(log!);
        h.Vm.SetRaidBoss("Lord Bob", true);
        h.Vm.Refresh();

        Assert.True(await h.Vm.SyncOnCloseAsync(MainViewModel.CloseSyncLimit));
        Assert.Equal(new[] { "Lord Bob" }, marks.Sent);
        Assert.False(h.Vm.NeedsCloseSync); // once per close
    }

    [Fact]
    public async Task A_mob_two_installs_ticked_counts_for_the_ranking_unless_you_unticked_it()
    {
        using var h = new Harness((s, _) => s.ShareMyDrops = true);
        h.Vm.ConfigureRaidBossMarks(new FakeMarks
        {
            Counts = { ["Lord Bob"] = new RaidBossMark("Lord Bob", 2, 0), ["a gnoll"] = new RaidBossMark("a gnoll", 1, 0) },
        });
        h.Vm.Refresh();
        await h.Vm.BossMarksTask;

        Assert.True(h.Vm.IsRankedBoss("Lord Bob"));
        Assert.False(h.Vm.IsRankedBoss("a gnoll"));

        h.Vm.SetRaidBoss("Lord Bob", false);
        Assert.False(h.Vm.IsRankedBoss("Lord Bob"));
    }

    private sealed class FakeMarks : IRaidBossMarksService
    {
        public bool Fails { get; init; }

        public int Uploads { get; private set; }

        public Dictionary<string, RaidBossMark> Counts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Sent { get; } = new();

        public Task UploadAsync(string id, string key, IReadOnlyCollection<string> mobs, CancellationToken cancellation = default)
        {
            Uploads++;
            if (Fails)
            {
                throw new System.Net.Http.HttpRequestException("The raid boss list answered 403.");
            }

            Sent.Clear();
            Sent.AddRange(mobs);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<string, RaidBossMark>> DownloadAsync(string id, CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyDictionary<string, RaidBossMark>>(Counts);
    }
}
