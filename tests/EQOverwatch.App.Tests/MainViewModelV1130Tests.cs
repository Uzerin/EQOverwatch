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
}
