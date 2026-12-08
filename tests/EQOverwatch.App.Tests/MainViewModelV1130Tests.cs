using System.IO;
using EQOverwatch.Core.Settings;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Firsts;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public async Task The_all_servers_ranking_lists_classes_and_shows_the_picked_class_top_10_with_your_rank_and_each_server()
    {
        using var h = new Harness();
        AddLog(h, "Kaelith", "frostreaver");
        var ranking = new FakeRanking();
        h.Vm.ConfigureClassRanking(ranking);
        h.Vm.Refresh();
        await h.Vm.RankingTask;

        Assert.Equal(new[] { MainViewModel.AllServers, "frostreaver" }, h.Vm.RankingServers);
        h.Vm.SelectedRankingServer = MainViewModel.AllServers;
        h.Vm.MarkServerPickedByHand("Ranking");
        h.Vm.Refresh();
        await h.Vm.RankingTask;

        Assert.Equal("all", ranking.LastServer);
        Assert.True(h.Vm.IsAllRankingServers);
        Assert.Equal(new[] { "CLR", "WAR" }, h.Vm.RankingClasses.Select(c => c.Class));
        h.Vm.SelectedRankingClass = h.Vm.RankingClasses.Single(c => c.Class == "WAR");

        Assert.Equal(12, h.Vm.ClassRankingRows.Count); // the top 10, a gap, and yours at 14
        Assert.Equal(("1", "Player1", "Oakwynd"), (h.Vm.ClassRankingRows[0].Rank, h.Vm.ClassRankingRows[0].Name, h.Vm.ClassRankingRows[0].Server));
        Assert.Equal("⋯", h.Vm.ClassRankingRows[10].Rank);
        Assert.True(h.Vm.ClassRankingRows[11].IsMine);
        Assert.Equal("14", h.Vm.ClassRankingRows[11].Rank);
        Assert.Equal("WAR · top 10 of 27", h.Vm.RankingTableTitle);
        Assert.Equal(new[] { "Oakwynd", "Frostreaver" }, h.Vm.RankingServerRows.Select(r => r.Server));
        Assert.True(h.Vm.RankingSummaryPaneHeight.Value > 0);

        h.Vm.SelectedRankingServer = "frostreaver";
        Assert.Equal(0, h.Vm.RankingSummaryPaneHeight.Value); // one server: no summary pane
    }

    [Fact]
    public async Task Sync_now_works_once_a_calendar_day_and_settings_show_the_last_sync()
    {
        using var h = new Harness((s, _) =>
        {
            s.ShareMyDrops = true;
            s.SharedSyncLastDoneUtc = DateTime.UtcNow.AddHours(-2);
        });
        AddLog(h, "Kaelith", "frostreaver");
        h.Vm.Refresh();

        Assert.Equal("Syncing…", h.Vm.LastSyncedText); // the first open's download
        for (int i = 0; i < 20 && !h.Vm.CanSyncNow; i++)
        {
            await Task.WhenAll(h.Vm.SharedDropsTask, h.Vm.LevelingTask, h.Vm.MobStatsTask, h.Vm.FirstsTask, h.Vm.RankingTask, h.Vm.BossMarksTask);
            h.Vm.Refresh();
        }

        Assert.DoesNotContain("2h ago", h.Vm.LastSyncedText, StringComparison.Ordinal); // finished just now
        Assert.True(h.Vm.CanSyncNow, h.Vm.LastSyncedText + "|" + h.Vm.SyncNowHint + "|" + h.Vm.SharedDropsTask.Status + h.Vm.LevelingTask.Status + h.Vm.MobStatsTask.Status + h.Vm.FirstsTask.Status + h.Vm.RankingTask.Status + h.Vm.BossMarksTask.Status);
        await h.Vm.SyncNowCommand.ExecuteAsync(null);
        Assert.False(h.Vm.CanSyncNow); // used today
        Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), h.Vm.BuildSettings().SharedSyncManualDay);
    }

    [Fact]
    public void Sync_now_used_today_waits_until_tomorrow_after_a_restart()
    {
        using var h = new Harness((s, _) =>
        {
            s.ShareMyDrops = true;
            s.SharedSyncManualDay = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            s.SharedSyncLastDoneUtc = DateTime.UtcNow.AddHours(-2);
        });
        h.Vm.Refresh();

        Assert.False(h.Vm.CanSyncNow);
        Assert.EndsWith("(2h ago)", h.Vm.LastSyncedText, StringComparison.Ordinal);
        Assert.Equal("Used today; available again tomorrow.", h.Vm.SyncNowHint);
    }

    private sealed class FakeRanking : IClassRankingService
    {
        public string? LastServer { get; private set; }

        public Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<RankingKill> kills, CancellationToken cancellation = default) => Task.FromResult(true);

        public Task<RankingBoard> DownloadAsync(string server, int expansion, string id, CancellationToken cancellation = default)
        {
            LastServer = server;
            RankingPlayer P(int rank, string name, string sv, int me = 0) =>
                new(name, 100 - rank, 400 - rank, 3, new RankingBestFight("Lord Bob", 500 - rank, 1), 1, me, rank, rank) { Server = sv };
            var war = Enumerable.Range(1, 10).Select(i => P(i, "Player" + i, i % 2 == 1 ? "oakwynd" : "frostreaver"))
                .Append(P(14, "Kaelith", "frostreaver", me: 1)).ToList();
            var classes = new List<RankingClass>
            {
                new("WAR", 27, war) { Servers = new[] { new RankingServerSummary("oakwynd", 9, 89.1), new RankingServerSummary("frostreaver", 11, 87.6) } },
                new("CLR", 3, new[] { P(1, "Healz", "teek") }),
            };
            return Task.FromResult(new RankingBoard(3, new[] { 3 }, classes, 1));
        }

        public Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default) => Task.CompletedTask;
    }

    [Fact]
    public void After_a_forced_stop_without_playing_the_next_open_downloads_nothing_and_a_played_log_still_downloads()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1132-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "eqlog_Kaelith_frostreaver.txt");
            File.WriteAllText(log, "[Wed May 27 12:00:00 2026] Welcome to EverQuest!\n");
            AppSettings saved;
            using (var first = new Harness((s, _) => s.ShareMyDrops = true)) // first open: downloads
            {
                first.Vm.Logs.AddFile(log);
                first.Vm.Refresh();
                Assert.True(first.Vm.SharedDownloadsOpen);
                saved = first.Vm.BuildSettings(); // a routine save; then the app is stopped without its close
            }

            Assert.NotNull(saved.SharedSyncClosedUtc);
            AppSettings Copy(AppSettings s)
            {
                s.ShareMyDrops = true;
                s.SharedSyncClosedUtc = saved.SharedSyncClosedUtc;
                s.SharedSyncPlayedLastSession = saved.SharedSyncPlayedLastSession;
                s.SharedSyncUploadPending = saved.SharedSyncUploadPending;
                s.SharedSyncLogSizes = saved.SharedSyncLogSizes;
                return s;
            }

            using (var idle = new Harness((s, _) => Copy(s)))
            {
                idle.Vm.Logs.AddFile(log);
                idle.Vm.Refresh();
                Assert.False(idle.Vm.SharedDownloadsOpen);
                Assert.False(idle.Vm.NeedsCloseSync);
            }

            File.AppendAllText(log, "[Wed May 27 13:00:00 2026] You have entered Greater Faydark.\n"); // played without the app
            using var played = new Harness((s, _) => Copy(s));
            played.Vm.Logs.AddFile(log);
            played.Vm.Refresh();
            Assert.True(played.Vm.SharedDownloadsOpen);
            Assert.True(played.Vm.NeedsCloseSync);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Joining_the_ranking_sends_kills_from_every_old_log_at_once()
    {
        using var h = new Harness((s, _) =>
        {
            s.ParticipateClassRanking = true;
            s.RankingBackfillRead = 2; // sent before v1.14.0: sent again from the kept fights
        });
        string eq = Path.Combine(h.Dir, "EQ");
        Directory.CreateDirectory(Path.Combine(eq, "Resources"));
        Directory.CreateDirectory(Path.Combine(eq, "Logs"));
        File.WriteAllText(Path.Combine(eq, "Resources", "ZoneNames.txt"), "113^Kael Drakkel^25^0^3^3\n");
        var lines = new List<string> { "[Fri Jun 19 22:00:00 2026] You have entered Kael Drakkel." };
        var start = new DateTime(2026, 6, 19, 22, 1, 0);
        for (int i = 0; i <= 75; i++)
        {
            lines.Add($"[{start.AddSeconds(i * 2).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] You slash Lord Bob for 100 points of damage.");
        }

        lines.Add("[Fri Jun 19 22:03:31 2026] You have slain Lord Bob!");
        string log = Path.Combine(eq, "Logs", "eqlog_Kaelith_frostreaver.txt");
        File.WriteAllLines(log, lines);
        var ranking = new UploadRanking();
        h.Vm.ConfigureClassRanking(ranking);
        h.Pipeline.Roster.Observe("[60 Warrior] Kaelith (Human)");
        h.Vm.SetRaidBoss("Lord Bob", true);
        await h.Vm.ApplyEqFolderAsync(eq);
        h.Vm.Logs.AddFile(log);
        await h.Vm.StartSessionAsync();
        h.Vm.RecheckLogsCommand.Execute(null); // the read of the logs that the start-up begins
        await h.Vm.ReloadAllTask;

        h.Vm.Refresh(); // queues the kept fights for the ranking
        await h.Vm.AutoImportTask;
        await h.Vm.RankingTask;
        for (int i = 0; i < 200 && ranking.Sent.Count == 0; i++)
        {
            await Task.Delay(10); // the reload that follows the read refreshes, which sends at once: the open only downloads
        }

        await h.Vm.RankingTask;

        Assert.False(h.Vm.SharedUploadsOpen);

        RankingKill kill = Assert.Single(ranking.Sent);
        Assert.Equal(("Kaelith", "Lord Bob", 3), (kill.Name, kill.Mob, kill.Expansion));
    }

    private sealed class UploadRanking : IClassRankingService
    {
        public List<RankingKill> Sent { get; } = new();

        public Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<RankingKill> kills, CancellationToken cancellation = default)
        {
            Sent.AddRange(kills);
            return Task.FromResult(true);
        }

        public Task<RankingBoard> DownloadAsync(string server, int expansion, string id, CancellationToken cancellation = default) =>
            Task.FromResult(new RankingBoard(3, new[] { 3 }, new List<RankingClass>(), 0));

        public Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default) => Task.CompletedTask;
    }
}
