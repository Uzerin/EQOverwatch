using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Dkp;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Session;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static (WatchedLogConfig Old, WatchedLogConfig Main) TwoCharacters(Harness h)
    {
        h.Dialogs.LogFiles = new[] { h.CreateLog("Tankard", Array.Empty<string>()), h.CreateLog("Mainchar", Array.Empty<string>()) };
        h.Vm.AddLogCommand.Execute(null);
        return (h.Vm.Logs.Single(l => l.CharacterName == "Tankard"), h.Vm.Logs.Single(l => l.CharacterName == "Mainchar"));
    }

    [Fact]
    public void A_retired_character_leaves_the_other_tabs_until_it_is_unretired()
    {
        using var h = new Harness();
        (WatchedLogConfig old, WatchedLogConfig main) = TwoCharacters(h);
        DateTime day = h.Now.Date;
        SessionSummary Played(WatchedLogConfig c) => new(c.CharacterName, 3600, 1, 1000, 4, 0, Array.Empty<ZoneStretch>(), Server: c.ServerName);
        h.Vm.ShowDayStats(new[] { Played(old), Played(main) },
            new[] { new SpellDayRow("Tankard", "Gate", 4, 0, 0, 0, string.Empty), new SpellDayRow("Mainchar", "Gate", 5, 0, 0, 0, string.Empty) },
            new[] { new ResistDayRow("Tankard", "Root", "a rat", 1, 1) },
            new[] { (day, Played(old)), (day, Played(main)) });
        h.Vm.SetPlaytime(new[] { old, main }.Select(c => new MainViewModel.PlayedDays(c.CharacterName, c.ServerName, new() { [day] = 7200 })).ToList());
        h.Pipeline.TellInbox.OnLine("Tankard", old.ServerName, "Friendly tells you, 'hello there'", DateTime.UtcNow);
        h.Vm.PopFlags.Server = old.ServerName;
        h.Vm.SpellStatCharacter = "Tankard";
        h.Vm.PlaytimeCharacter = "Tankard";

        void Shown(bool shown)
        {
            h.Vm.PopFlags.OnTimer();
            h.Vm.RefreshLogSearchCharactersCommand.Execute(null);
            string[] both = { "Mainchar", "Tankard" }, one = { "Mainchar" };
            string[] want = shown ? both : one;
            Assert.Equal(want, h.Vm.PopFlags.Columns);
            Assert.Equal(want, h.Vm.SessionRows.Select(r => r.Character).Order());
            Assert.Equal(want, h.Vm.SessionWeekRows.Select(r => r.Character).Order());
            Assert.Equal(want, h.Vm.SpellStatCharacters.Skip(1));
            Assert.Equal(want, h.Vm.SpellStatRows.Select(r => r.Character).Order());
            Assert.Equal(shown ? 1 : 0, h.Vm.ResistStatRows.Count);
            Assert.Equal(want, h.Vm.PlaytimeCharacters.Skip(1));
            Assert.Equal(want, h.Vm.LogSearchCharacters.Skip(1));
            Assert.Equal(want, h.Vm.PlatCharacters.Skip(1));
            Assert.Equal(shown, h.Vm.SearchEverything("Tankard").Any(x => x.Kind == "Characters"));
            Assert.Equal(shown, h.Vm.TellCharacters.Contains("Tankard"));
            Assert.Single(h.Vm.TellRows); // the tell itself stays
        }

        h.Vm.RetireLogCommand.Execute(old);
        Shown(false);
        h.Vm.ShowRetired = true; // only the Characters tab
        Shown(false);
        h.Vm.RetireLogCommand.Execute(old);
        Shown(true);
    }

    [Fact]
    public void Retiring_is_kept_after_a_restart()
    {
        using var h = new Harness();
        (WatchedLogConfig old, _) = TwoCharacters(h);
        h.Vm.RetireLogCommand.Execute(old);
        Assert.Equal(new[] { "Tankard" }, h.Saved().WatchedLogs.Where(l => l.IsRetired).Select(l => EQOverwatch.Core.Parsing.LogFileName.GetCharacterName(l.FilePath)));
    }

    [Fact]
    public void A_retired_character_that_fights_is_unretired_at_once()
    {
        using var h = new Harness();
        (WatchedLogConfig old, _) = TwoCharacters(h);
        h.Pipeline.Activity.OnOwnFight("Tankard", old.ServerName, DateTime.UtcNow.AddSeconds(-5));
        h.Vm.RetireLogCommand.Execute(old);
        h.Pipeline.Activity.OnLogLine("Tankard", old.ServerName, DateTime.UtcNow.AddSeconds(1));
        h.Pipeline.Activity.OnOwnFight("Tankard", "elsewhere", DateTime.UtcNow.AddSeconds(1));
        h.Vm.Refresh();
        Assert.True(old.IsRetired); // logged in, or the fight came before it was retired

        h.Pipeline.Activity.OnOwnFight("Tankard", old.ServerName, DateTime.UtcNow.AddSeconds(1));
        h.Vm.Refresh();
        Assert.False(old.IsRetired);
        Assert.True(old.IsTriggerEnabled);
        Assert.Contains(old, h.Vm.SortedCharacters);
    }
}
