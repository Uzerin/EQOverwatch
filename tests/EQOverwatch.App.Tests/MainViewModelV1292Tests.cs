using System.Globalization;
using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.29.2: the Procs tab reads fights saved before procs from the logs.</summary>
public partial class MainViewModelTests
{
    private static async Task<string> OldProcFightsAsync(Harness h, bool summaries = false)
    {
        string eq = Path.Combine(h.Dir, "EQ");
        Directory.CreateDirectory(Path.Combine(eq, "Logs"));
        var lines = new List<string>();
        DateTime start = DateTime.Today.AddDays(summaries ? -60 : -3).AddHours(20); // older than 30 days: kept as summaries
        string At(int s) => "[" + start.AddSeconds(s).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] ";
        foreach ((string mob, int from, bool procs) in new[] { ("a mossy snail", 0, true), ("a sandy crab", 300, true), ("a plain rat", 600, false) })
        {
            for (int i = 0; i < 20; i++)
            {
                lines.Add(At(from + i * 2) + $"You slash {mob} for 100 points of damage.");
                if (procs && i % 5 == 0)
                {
                    lines.Add(At(from + i * 2) + $"You hit {mob} for 50 points of poison damage by Injection of Poison.");
                }
            }

            lines.Add(At(from + 40) + $"You have slain {mob}!");
        }

        string log = Path.Combine(eq, "Logs", "eqlog_Kaelith_frostreaver.txt");
        File.WriteAllLines(log, lines);
        await h.Vm.ApplyEqFolderAsync(eq);
        h.Vm.Logs.AddFile(log);
        await h.Vm.StartSessionAsync();
        h.Vm.RecheckLogsCommand.Execute(null);
        await h.Vm.ReloadAllTask;
        h.Vm.SelectedEncounter = null;
        foreach (Core.Services.DpsTrackerService tracker in new Core.Services.DpsTrackerService[] { h.Pipeline.HistoricalDps, h.Pipeline.LiveDps })
        {
            // as saved by a version before 1.28.0
            tracker.ReplaceMany(tracker.CompletedNow().Select(f => (f, f with { Procs = EncounterSnapshot.NoProcs, ProcsRead = false })).ToList());
            if (summaries)
            {
                tracker.Summarize(_ => true);
            }
        }

        h.Vm.Refresh();
        return log;
    }

    private static EncounterRowViewModel Row(Harness h, string mob) => h.Vm.Encounters.Single(r => r.TargetName == mob);

    private static async Task SettleAsync(Harness h, Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            await h.Vm.ProcsReadTask;
            if (!done())
            {
                await Task.Delay(25);
            }
        }

        Assert.True(done(), $"note '{h.Vm.ProcsNote}', procs {h.Vm.HasProcs}, " + string.Join("; ", h.Vm.Encounters.Select(r => $"{r.TargetName} read={r.Snapshot!.ProcsRead} summary={r.Snapshot.IsSummary} n={r.Snapshot.Procs.Count}")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opening_an_older_fight_reads_its_procs_from_the_log(bool summaries)
    {
        using var h = new Harness();
        await OldProcFightsAsync(h, summaries);
        EncounterSnapshot before = Row(h, "a mossy snail").Snapshot!;
        Assert.Equal(summaries, before.IsSummary);
        Assert.False(before.ProcsRead);

        h.Vm.SelectedEncounter = Row(h, "a mossy snail");
        await SettleAsync(h, () => h.Vm.HasProcs && !h.Vm.HasProcsNote);
        EncounterSnapshot after = Row(h, "a mossy snail").Snapshot!;
        Assert.Equal(4, Assert.Single(after.Procs).Count);
        Assert.True(after.ProcsRead);
        if (!summaries)
        {
            Assert.Equal(before, after with { Procs = before.Procs, ProcsRead = false }); // nothing else changed
        }
    }

    [Fact]
    public async Task A_fight_without_procs_is_read_once()
    {
        using var h = new Harness();
        await OldProcFightsAsync(h);
        h.Vm.SelectedEncounter = Row(h, "a plain rat");
        await SettleAsync(h, () => Row(h, "a plain rat").Snapshot!.ProcsRead && !h.Vm.HasProcsNote);
        Assert.True(h.Vm.NoProcs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Picked_fights_are_all_read_and_stay_picked(bool summaries)
    {
        using var h = new Harness();
        await OldProcFightsAsync(h, summaries);
        h.Vm.SelectedEncounter = Row(h, "a plain rat");
        h.Vm.SetPickedEncounters(new[] { Row(h, "a mossy snail"), Row(h, "a sandy crab"), Row(h, "a plain rat") });
        await SettleAsync(h, () => h.Vm.HasProcs && !h.Vm.HasProcsNote);
        Assert.Equal(8, h.Vm.CurrentEncounter()!.Procs.Sum(p => p.Count));
        h.Vm.Refresh();
        Assert.True(h.Vm.IsCombinedPick);
    }

    [Fact]
    public async Task A_fight_whose_log_is_gone_says_so()
    {
        using var h = new Harness();
        string log = await OldProcFightsAsync(h);
        File.WriteAllText(log, string.Empty);
        h.Vm.SelectedEncounter = Row(h, "a mossy snail");
        await SettleAsync(h, () => h.Vm.ProcsNote.Contains("can't be read", StringComparison.Ordinal));
        Assert.False(h.Vm.NoProcs);
        Assert.False(h.Vm.HasProcs);
    }
}
