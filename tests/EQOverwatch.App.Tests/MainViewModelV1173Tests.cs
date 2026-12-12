using System.IO;
using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.17.3: a class fixed in Class History goes to the Server Class Ranking again.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task Fixing_a_class_sends_the_raid_boss_kills_again_with_the_new_class()
    {
        using var h = new Harness((s, _) =>
        {
            s.ParticipateClassRanking = true;
            s.RankingBackfillRead = 3;
            s.HistorySightingsRead = s.ClassHistoryUncapped = true;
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
        h.Vm.SetRaidBoss("Warlord Pebbletoe", true);
        await RefreshUntilAsync(h, () => h.Vm.RankingPendingCount + ranking.Sent.Count > 0);
        await h.Vm.BossRecheckTask;
        h.Vm.Refresh();
        Assert.Equal("WAR", Assert.Single(h.Vm.RankingPendingKills.Concat(ranking.Sent)).Class);

        var history = new ClassHistoryViewModel(h.Pipeline.Roster, "Kaelith", "frostreaver", null,
            () => h.Vm.NoteRankedClasses("Kaelith", "frostreaver"), () => h.Vm.ResendFixedClasses("Kaelith", "frostreaver"))
        {
            NewDate = new DateTime(2026, 6, 1),
            NewTime = "12:00",
            NewClass = "Shaman",
        };
        history.AddCommand.Execute(null);

        Assert.Equal("SHM", Assert.Single(h.Vm.RankingPendingKills).Class);
        Assert.Contains("1 raid boss kill goes to the Server Class Ranking again", history.Message);

        history.AddCommand.Execute(null); // the same change again: nothing new to send
        Assert.Single(h.Vm.RankingPendingKills);
    }
}
