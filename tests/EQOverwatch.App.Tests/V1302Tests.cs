using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.30.2: anonymous data is never deleted; Server First and the class ranking need it and delete their data when turned off.</summary>
public partial class MainViewModelTests
{
    private sealed class NamedService : IServerFirstService, IClassRankingService
    {
        public Exception? Error { get; set; }

        public List<string> Deleted { get; } = new();

        private Task Delete(string what)
        {
            if (Error is { } error)
            {
                return Task.FromException(error);
            }

            Deleted.Add(what);
            return Task.CompletedTask;
        }

        Task IServerFirstService.DeleteAsync(string server, string id, string key, CancellationToken cancellation) => Delete("firsts " + server + " " + id);

        Task IClassRankingService.DeleteAsync(string server, string id, string key, CancellationToken cancellation) => Delete("ranking " + server + " " + id);

        public Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<FirstFight> fights, CancellationToken cancellation = default) => Task.FromResult(true);

        public Task<ServerFirsts> DownloadAsync(string server, string id, CancellationToken cancellation = default) => Task.FromResult(ServerFirsts.Empty);

        public Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<RankingKill> kills, CancellationToken cancellation = default) => Task.FromResult(true);

        public Task<RankingBoard> DownloadAsync(string server, int expansion, string id, CancellationToken cancellation = default) => Task.FromResult(RankingBoard.Empty);
    }

    private const string NamedId = "named-id-0123456789";

    private static (Harness H, NamedService Service) NamedHarness(bool anonymous, bool firsts, bool ranking)
    {
        var h = new Harness((s, _) =>
        {
            (s.LevelingId, s.LevelingKey) = (NamedId, "named-key");
            s.SharingDefaultsVersion = AppSettings.CurrentSharingDefaults;
            s.AnonymousSharing = s.CountMeIn = s.UseSharedDrops = s.ShareMyDrops = s.UseSharedLeveling = s.ShareMyLeveling
                = s.UseSharedMobStats = s.ShareMyMobStats = s.ShareResourceBonuses = anonymous;
            s.ShareServerFirsts = firsts;
            s.ParticipateClassRanking = ranking;
        });
        h.Dialogs.LogFiles = new[] { h.CreateLog("Kaelith", string.Empty) };
        h.Vm.AddLogCommand.Execute(null); // a Frostreaver log
        var service = new NamedService();
        h.Vm.ConfigureServerFirsts(service);
        h.Vm.ConfigureClassRanking(service);
        h.Dialogs.Questions.Clear();
        return (h, service);
    }

    [Fact]
    public async Task Turning_one_off_deletes_only_its_own_data_after_asking()
    {
        (Harness h, NamedService service) = NamedHarness(anonymous: true, firsts: true, ranking: true);
        using Harness _ = h;

        h.Dialogs.ConfirmAnswer = false;
        h.Vm.ShareServerFirsts = false;
        h.Vm.ParticipateClassRanking = false;
        Assert.True(h.Vm.ShareServerFirsts && h.Vm.ParticipateClassRanking); // No keeps both
        Assert.Empty(service.Deleted);

        h.Dialogs.ConfirmAnswer = true;
        h.Vm.ShareServerFirsts = false;
        await h.Vm.NamedDeleteTask;
        Assert.Equal(new[] { "firsts frostreaver " + NamedId }, service.Deleted);
        Assert.True(h.Vm.ParticipateClassRanking);
        Assert.Equal("Not sharing Server Firsts.", h.Vm.FirstsShareSummary);

        h.Vm.ParticipateClassRanking = false;
        await h.Vm.NamedDeleteTask;
        Assert.Equal("ranking frostreaver " + NamedId, service.Deleted[^1]);
        Assert.Equal(2, service.Deleted.Count);
        Assert.True(h.Vm.AnonymousSharing);
    }

    [Fact]
    public void Turning_one_on_turns_anonymous_sharing_on()
    {
        (Harness h, NamedService _) = NamedHarness(anonymous: false, firsts: false, ranking: false);
        using Harness __ = h;

        h.Dialogs.ConfirmAnswer = false;
        h.Vm.ParticipateClassRanking = true;
        Assert.False(h.Vm.ParticipateClassRanking || h.Vm.AnonymousSharing);

        h.Dialogs.ConfirmAnswer = true;
        h.Vm.ParticipateClassRanking = true;
        Assert.True(h.Vm.ParticipateClassRanking && h.Vm.AnonymousSharing && h.Vm.ShareMyDrops && h.Vm.CountMeIn);
        Assert.Equal(2, h.Dialogs.Questions.Count); // one question each time
    }

    [Fact]
    public async Task Turning_anonymous_sharing_off_turns_both_off_and_deletes_only_their_data()
    {
        (Harness h, NamedService service) = NamedHarness(anonymous: true, firsts: true, ranking: true);
        using Harness _ = h;

        h.Dialogs.ConfirmAnswer = false;
        h.Vm.AnonymousSharing = false;
        Assert.True(h.Vm.AnonymousSharing && h.Vm.ShareMyDrops && h.Vm.ShareServerFirsts);

        h.Dialogs.ConfirmAnswer = true;
        h.Vm.AnonymousSharing = false;
        h.Vm.Refresh();
        await h.Vm.NamedDeleteTask;
        Assert.False(h.Vm.AnonymousSharing || h.Vm.ShareMyDrops || h.Vm.ShareServerFirsts || h.Vm.ParticipateClassRanking);
        Assert.Equal(new[] { "Turn off Anonymous Sharing?", "Turn off Anonymous Sharing?" }, h.Dialogs.Questions);
        Assert.Contains("firsts frostreaver " + NamedId, service.Deleted);
        for (int i = 0; i < 3; i++)
        {
            h.Vm.Refresh();
            await h.Vm.NamedDeleteTask;
        }

        Assert.Equal(2, service.Deleted.Count);

        // With neither on, there is nothing to ask.
        h.Vm.AnonymousSharing = true;
        h.Dialogs.Questions.Clear();
        h.Vm.AnonymousSharing = false;
        Assert.Empty(h.Dialogs.Questions);
    }

    [Fact]
    public async Task Delete_my_data_that_fails_is_kept_and_tried_again()
    {
        (Harness h, NamedService service) = NamedHarness(anonymous: true, firsts: false, ranking: true);
        using Harness _ = h;
        h.Dialogs.ConfirmAnswer = true;
        service.Error = new System.Net.Http.HttpRequestException("down");

        h.Vm.DeleteMyDataCommand.Execute(null);
        await h.Vm.NamedDeleteTask;
        AppSettings saved = h.Vm.BuildSettings();
        Assert.True(saved.FirstsDeletePending && saved.RankingDeletePending); // also fights shared before Server First was turned off
        Assert.False(saved.ParticipateClassRanking);
        Assert.True(saved.AnonymousSharing);
        Assert.True(h.Vm.HasSharingProblem);
        Assert.Equal("Off. Your characters are being deleted from the ranking.", h.Vm.RankingShareSummary);

        service.Error = null;
        await h.Vm.RetrySharingCommand.ExecuteAsync(null);
        await h.Vm.NamedDeleteTask;
        Assert.Equal(new[] { "firsts frostreaver " + NamedId, "ranking frostreaver " + NamedId }, service.Deleted);
        saved = h.Vm.BuildSettings();
        Assert.False(saved.FirstsDeletePending || saved.RankingDeletePending);
        Assert.Equal("Not taking part in the Server Class Ranking.", h.Vm.RankingShareSummary);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_up_asks_once_when_named_sharing_is_on_without_anonymous(bool answer)
    {
        (Harness h, NamedService service) = NamedHarness(anonymous: false, firsts: true, ranking: false);
        using Harness _ = h;
        h.Dialogs.ConfirmAnswer = answer;

        h.Vm.AskForAnonymousSharing();
        h.Vm.AskForAnonymousSharing();
        await h.Vm.NamedDeleteTask;

        Assert.Equal(new[] { "Turn on Anonymous Sharing?" }, h.Dialogs.Questions);
        Assert.Equal(answer, h.Vm.AnonymousSharing);
        Assert.Equal(answer, h.Vm.ShareServerFirsts);
        Assert.Equal(answer ? 0 : 1, service.Deleted.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Raid_boss_ticks_are_sent_only_with_anonymous_sharing(bool anonymous)
    {
        (Harness h, NamedService _) = NamedHarness(anonymous, firsts: false, ranking: true);
        using Harness __ = h;
        var marks = new FakeMarks();
        h.Vm.ConfigureRaidBossMarks(marks);
        h.Vm.SetRaidBoss("Lord Bob", true);
        h.Vm.Refresh();
        await h.Vm.BossMarksTask;
        await h.Vm.SyncOnCloseAsync(MainViewModel.CloseSyncLimit);

        Assert.Equal(anonymous ? new[] { "Lord Bob" } : Array.Empty<string>(), marks.Sent);
    }
}
