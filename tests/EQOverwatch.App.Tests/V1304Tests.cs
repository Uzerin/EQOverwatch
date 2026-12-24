using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Session;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.30.4: the lists by character follow the Server box, and a name on two servers is told apart.</summary>
public partial class MainViewModelTests
{
    private static Harness TwoServers() => new((settings, dir) =>
    {
        foreach (string log in new[] { "Alba_frostreaver", "Alba_vaniki", "Corwin_vaniki" })
        {
            string path = Path.Combine(dir, $"eqlog_{log}.txt");
            File.WriteAllText(path, "[Wed Dec 23 10:00:00 2026] Welcome to EverQuest!\r\n");
            settings.WatchedLogs.Add(new WatchedLogSettings { FilePath = path });
        }
    });

    [Fact]
    public void Tells_sessions_hours_played_and_log_search_show_the_server_picked_at_the_top()
    {
        using Harness h = TwoServers();
        h.Vm.SelectedToolsServer = MainViewModel.AllServers;
        h.Pipeline.TellInbox.OnLine("Alba", "frostreaver", "Dessa tells you, 'hi'", DateTime.UtcNow);
        h.Pipeline.TellInbox.OnLine("Alba", "vaniki", "Elric tells you, 'hello'", DateTime.UtcNow);
        h.Vm.Refresh();
        SessionSummary Played(string who, string server, double hours) => new(who, hours * 3600, 0, 0, 1, 0, Array.Empty<ZoneStretch>(), Server: server);
        SessionSummary[] today = { Played("Alba", "frostreaver", 3), Played("Alba", "vaniki", 2), Played("Corwin", "vaniki", 1) };
        h.Vm.ShowDayStats(today, Array.Empty<SpellDayRow>(), Array.Empty<ResistDayRow>());
        Dictionary<DateTime, double> Day(double hours) => new() { [h.Now.Date] = hours * 3600 };
        h.Vm.SetPlaytime(new MainViewModel.PlayedDays[]
        {
            new("Alba", "frostreaver", Day(3)), new("Alba", "vaniki", Day(2)), new("Corwin", "vaniki", Day(1)),
        });
        h.Vm.RefreshLogSearchCharactersCommand.Execute(null);

        string[] all = { "All characters", "Alba (Frostreaver)", "Alba (Vaniki)", "Corwin" };
        Assert.Equal(all, h.Vm.PlaytimeCharacters);
        Assert.Equal(all, h.Vm.LogSearchCharacters);
        Assert.Equal(all[1..], h.Vm.SessionRows.Select(r => r.Character));
        Assert.Equal(all[..3], h.Vm.TellCharacters);
        h.Vm.TellCharacter = "Alba (Vaniki)";
        Assert.Equal(("Alba (Vaniki)", "Elric"), (Assert.Single(h.Vm.TellRows).To, h.Vm.TellRows[0].From));

        h.Vm.SelectedToolsServer = "vaniki";
        string[] here = { "All characters", "Alba", "Corwin" };
        Assert.Equal(here, h.Vm.PlaytimeCharacters);
        Assert.Equal(here, h.Vm.LogSearchCharacters);
        Assert.Equal(here[1..], h.Vm.SessionRows.Select(r => r.Character));
        Assert.StartsWith("3 h in 4 weeks", h.Vm.PlaytimeSummary, StringComparison.Ordinal);
        Assert.Equal("Elric", Assert.Single(h.Vm.TellRows).From);
        Assert.StartsWith("1 unanswered tell.", h.Vm.TellStatus, StringComparison.Ordinal);
        h.Vm.MarkAllTellsReadCommand.Execute(null);

        h.Vm.SelectedToolsServer = "frostreaver";
        Assert.Equal("Dessa", Assert.Single(h.Vm.TellRows).From);
        Assert.Equal("Alba", Assert.Single(h.Vm.SessionRows).Character);
    }

    [Fact]
    public void An_aggro_alert_goes_by_the_class_on_the_server_of_the_fight()
    {
        using Harness h = TwoServers();
        h.Vm.Logs.Single(l => l.CharacterName == "Alba" && l.ServerName == "frostreaver").ClassName = "Warrior";
        h.Vm.Logs.Single(l => l.CharacterName == "Alba" && l.ServerName == "vaniki").ClassName = "Rogue";
        h.Vm.BoxAlertClock = () => FightStart;
        int Alerts() => h.Pipeline.Triggers.Snapshot.Timers.Count(t => t.Text.StartsWith("Alba is being attacked", StringComparison.Ordinal));

        h.Pipeline.LiveDps.OnLogServer("frostreaver");
        StartFight(h);
        MobHits(h, "Emperor Ssraeshza", "Alba", 1);
        Assert.Equal(0, Alerts());

        h.Pipeline.LiveDps.OnLogServer("vaniki");
        StartFight(h, "a gnoll", 2);
        MobHits(h, "a gnoll", "Alba", 3);
        Assert.Equal(1, Alerts());
    }
}
