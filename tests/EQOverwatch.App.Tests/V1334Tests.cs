using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_leveling_path_ends_at_the_servers_level_cap()
    {
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        var rows = new[] { 46, 126 }.Select(band => new LevelingRow("Kael Drakkel", band, false, "p1", 7200, 40, 100, Server: "bristle")).ToList();
        h.Vm.SetPooledLeveling(new SharedLeveling(rows, new[] { "Kael Drakkel" }, 1), DateTime.UtcNow);
        h.Vm.LevelingSolo = true;

        int cap = TlpServers.Find("agnarr")!.LevelCap(TlpServers.Today(DateTime.UtcNow))!.Value; // stays at 65
        h.Vm.SelectedLevelingServer = "agnarr";
        h.Vm.LevelingLevel = 46;
        Assert.Equal("46–50", h.Vm.LevelingPathRows[0].Levels);
        Assert.Equal($"{cap - 4}–{cap}", h.Vm.LevelingPathRows[^1].Levels);

        h.Vm.SelectedLevelingServer = "bristle"; // a live server has no cap below the game's
        h.Vm.LevelingLevel = 46;
        Assert.Equal("126–130", h.Vm.LevelingPathRows[^1].Levels);

        // Above the cap: the character's own range is still there.
        Assert.Equal(new[] { 71 }, LevelingRanking.PathPooled(rows, 72, LevelingMode.Solo, null, 65).Select(p => p.Band));
    }

    [Fact]
    public async Task Refused_raid_boss_ticks_are_not_sent_again_every_second()
    {
        using var h = new Harness((s, _) => s.ShareMyDrops = false);
        var marks = new FakeMarks { Fails = true };
        h.Vm.ConfigureRaidBossMarks(marks);
        h.Vm.ShareMyDrops = true; // starts a sync
        Assert.True(h.Vm.SharedUploadsOpen);
        for (int i = 0; i < 5; i++)
        {
            h.Vm.Refresh();
            await h.Vm.BossMarksTask;
        }

        Assert.Equal(1, marks.Uploads);
    }
}
