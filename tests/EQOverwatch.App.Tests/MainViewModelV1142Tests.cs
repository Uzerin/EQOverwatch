using System.IO;
using EQOverwatch.Core.Discord;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Conqueror_achievement_mobs_are_raid_bosses_that_cannot_be_unticked()
    {
        using var h = new Harness();
        Assert.True(h.Vm.IsRaidBoss("Lord Nagafen"));
        Assert.True(h.Vm.IsRaidBoss("a dracoliche"));

        h.Vm.SetRaidBoss("Lord Nagafen", false);
        Assert.True(h.Vm.IsRaidBoss("Lord Nagafen"));
        Assert.DoesNotContain("Lord Nagafen", h.Vm.BuildSettings().RaidBossesUnticked ?? new List<string>());
    }

    [Fact]
    public void Saved_names_lose_the_systemwide_prefix_and_old_unticks_of_conqueror_mobs_are_dropped()
    {
        using var h = new Harness((s, _) =>
        {
            s.RaidBosses = new List<string> { "<SYSTEMWIDE_MESSAGE>: Warlord Pebbletoe", "Warlord Pebbletoe" };
            s.RaidBossesUnticked = new List<string> { "Lord Nagafen", "<SYSTEMWIDE_MESSAGE>: Captain Fizzwick" };
        });

        Assert.True(h.Vm.IsRaidBoss("Warlord Pebbletoe"));
        Assert.True(h.Vm.IsRaidBoss("Lord Nagafen"));
        var saved = h.Vm.BuildSettings();
        Assert.Equal(new[] { "Warlord Pebbletoe" }, saved.RaidBosses);
        Assert.Equal(new[] { "Captain Fizzwick" }, saved.RaidBossesUnticked);
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public async Task A_mob_marked_later_has_its_old_fight_restored_in_full_and_its_kill_queued_once()
    {
        using var h = new Harness((s, _) =>
        {
            s.ParticipateClassRanking = true;
            s.RankingBackfillRead = 3; // the one-time read of past fights already ran
            s.HistorySightingsRead = s.ClassHistoryUncapped = true; // and the one-time read of old class changes (it would race the re-check)
        });
        string eq = Path.Combine(h.Dir, "EQ");
        Directory.CreateDirectory(Path.Combine(eq, "Resources"));
        Directory.CreateDirectory(Path.Combine(eq, "Logs"));
        File.WriteAllText(Path.Combine(eq, "Resources", "ZoneNames.txt"), "113^Kael Drakkel^25^0^3^3\n");
        var lines = new List<string> { "[Fri Jun 19 22:00:00 2026] You have entered Kael Drakkel." };
        var start = new DateTime(2026, 6, 19, 22, 1, 0);
        for (int i = 0; i <= 75; i++)
        {
            lines.Add($"[{start.AddSeconds(i * 2).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] You slash Warlord Pebbletoe for 100 points of damage.");
        }

        lines.Add("[Fri Jun 19 22:03:31 2026] You have slain Warlord Pebbletoe!");
        lines.Add("[Fri Jun 19 22:10:00 2026] You slash a mossy snail for 10 points of damage."); // the newest fight: the one shown
        lines.Add("[Fri Jun 19 22:10:02 2026] You have slain a mossy snail!");
        string log = Path.Combine(eq, "Logs", "eqlog_Kaelith_frostreaver.txt");
        File.WriteAllLines(log, lines);
        var ranking = new UploadRanking();
        h.Vm.ConfigureClassRanking(ranking);
        h.Pipeline.Roster.Observe("[60 Warrior] Kaelith (Human)");
        await h.Vm.ApplyEqFolderAsync(eq);
        h.Vm.Logs.AddFile(log);
        await h.Vm.StartSessionAsync();
        h.Vm.RecheckLogsCommand.Execute(null);
        await h.Vm.ReloadAllTask;
        h.Pipeline.HistoricalDps.Summarize(_ => true); // kept as a summary, as fights older than 30 days are
        h.Vm.Refresh();
        await h.Vm.BossRecheckTask;

        Assert.Equal(0, h.Vm.RankingPendingCount);
        Assert.True(Fight(h).IsSummary);

        // Queued means waiting for the next sync, or already sent if a sync opened meanwhile.
        int Queued() => h.Vm.RankingPendingCount + ranking.Sent.Count;

        h.Vm.SetRaidBoss("Warlord Pebbletoe", true);
        // A tick skips the recheck while something else reads the logs, and the kill can be queued by the next tick before the
        // recheck runs, so wait for both.
        await RefreshUntilAsync(h, () => Queued() > 0 && !Fight(h).IsSummary);
        await h.Vm.BossRecheckTask;
        h.Vm.Refresh();

        Assert.Equal(1, Queued());
        Assert.False(Fight(h).IsSummary);

        h.Vm.SetRaidBoss("Warlord Pebbletoe", true); // marked again: nothing new to send
        h.Vm.Refresh();
        await h.Vm.BossRecheckTask;
        Assert.Equal(1, Queued());
    }

    /// <summary>Ticks until <paramref name="done"/> (at most 10 seconds), waiting for the background reads between ticks.</summary>
    private static async Task RefreshUntilAsync(Harness h, Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            h.Vm.Refresh();
            await Task.WhenAll(h.Vm.BossRecheckTask, h.Vm.AutoImportTask);
            if (!done())
            {
                await Task.Delay(50);
            }
        }
    }

    private static Core.Models.EncounterSnapshot Fight(Harness h) =>
        h.Pipeline.HistoricalDps.CompletedNow().Concat(h.Pipeline.LiveDps.CompletedNow()).Single(f => f.TargetName == "Warlord Pebbletoe");
}
