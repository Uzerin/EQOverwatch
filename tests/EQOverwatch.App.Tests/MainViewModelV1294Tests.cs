using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.29.4: the server and the Leveling level change at a login only, and never once picked by hand.</summary>
public partial class MainViewModelTests
{
    private const string Welcome = "Welcome to EverQuest!";
    private const string Slash = "You slash a rat for 5 points of damage.";

    private static Harness BoxedHarness()
    {
        var h = new Harness();
        AddLog(h, "Kaelith", "frostreaver");
        AddLog(h, "Borvik", "frostreaver");
        AddLog(h, "Tamsin", "oakwynd");
        h.Pipeline.Roster.Observe("[60 Warrior] Kaelith (Human)", "frostreaver");
        h.Pipeline.Roster.Observe("[17 Cleric] Borvik (Dwarf)", "frostreaver");
        h.Pipeline.Roster.Observe("[30 Wizard] Tamsin (Gnome)", "oakwynd");
        return h;
    }

    [Fact]
    public void Leveling_takes_the_lowest_logged_in_level_at_a_login_and_keeps_it()
    {
        using Harness h = BoxedHarness();
        DateTime t = DateTime.UtcNow.AddMinutes(-10);
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Welcome, t);
        h.Vm.Refresh();
        Assert.Equal(("frostreaver", 60), (h.Vm.SelectedLevelingServer, h.Vm.LevelingLevel));

        h.Pipeline.Activity.OnLogLine("Borvik", "frostreaver", Welcome, t.AddSeconds(90));
        h.Vm.Refresh();
        Assert.Equal(17, h.Vm.LevelingLevel);
        Assert.Contains("Borvik", h.Vm.LevelingFollowText);

        h.Pipeline.Roster.Observe("[18 Cleric] Borvik (Dwarf)", "frostreaver"); // a level gained changes nothing
        for (int i = 0; i < 4; i++)
        {
            h.Pipeline.Activity.OnLogLine(i % 2 == 0 ? "Kaelith" : "Borvik", "frostreaver", Slash, t.AddSeconds(100 + i));
            h.Vm.Refresh();
            Assert.Equal(17, h.Vm.LevelingLevel);
        }
    }

    [Fact]
    public void Picks_made_by_hand_stay_through_combat_and_logins()
    {
        using Harness h = BoxedHarness();
        DateTime t = DateTime.UtcNow.AddMinutes(-10);
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Welcome, t);
        h.Pipeline.Activity.OnLogLine("Borvik", "frostreaver", Welcome, t.AddSeconds(5));
        h.Vm.Refresh();

        h.Vm.SelectedToolsServer = "oakwynd";
        h.Vm.MarkServerPickedByHand("Leveling");
        h.Vm.SelectedLevelingServer = "frostreaver";
        h.Vm.LevelingLevel = 44;
        h.Vm.LevelingAa = true;
        foreach ((string who, string server, string line) in new[]
                 {
                     ("Kaelith", "frostreaver", Slash), ("Borvik", "frostreaver", Slash), ("Kaelith", "frostreaver", Slash),
                     ("Borvik", "frostreaver", Welcome), ("Tamsin", "oakwynd", Welcome),
                 })
        {
            t = t.AddMinutes(2);
            h.Pipeline.Activity.OnLogLine(who, server, line, t);
            h.Vm.Refresh();
            Assert.Equal(("oakwynd", "frostreaver", 44, true),
                (h.Vm.SelectedToolsServer, h.Vm.SelectedLevelingServer, h.Vm.LevelingLevel, h.Vm.LevelingAa));
        }

        Assert.True(h.Vm.IsServerPickedByHand("Leveling"));
    }

    [Fact]
    public void Unpicked_server_boxes_follow_a_login_but_not_combat()
    {
        using Harness h = BoxedHarness();
        DateTime t = DateTime.UtcNow.AddMinutes(-10);
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Welcome, t);
        h.Pipeline.Activity.OnLogLine("Tamsin", "oakwynd", Welcome, t.AddSeconds(5));
        h.Vm.Refresh();
        Assert.Equal(("oakwynd", "oakwynd", 30), (h.Vm.SelectedToolsServer, h.Vm.SelectedLevelingServer, h.Vm.LevelingLevel));

        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Slash, t.AddSeconds(200));
        h.Vm.Refresh();
        Assert.Equal(("oakwynd", "oakwynd", 30), (h.Vm.SelectedToolsServer, h.Vm.SelectedLevelingServer, h.Vm.LevelingLevel));

        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Welcome, t.AddSeconds(300));
        h.Vm.Refresh();
        Assert.Equal(("frostreaver", "frostreaver", 60), (h.Vm.SelectedToolsServer, h.Vm.SelectedLevelingServer, h.Vm.LevelingLevel));
    }

    [Fact]
    public void Solo_group_and_aa_are_saved_and_a_server_change_leaves_them()
    {
        using var h = new Harness((s, _) => s.LevelingAa = true);
        Assert.True(h.Vm.LevelingAa);
        h.Vm.SelectedLevelingServer = "teek";
        h.Vm.SelectedLevelingServer = "oakwynd";
        Assert.True(h.Vm.LevelingAa);
        h.Vm.LevelingSolo = true;
        Assert.False(h.Vm.LevelingAa);
    }

    [Fact]
    public void Logins_count_the_welcome_line_and_characters_there_at_the_start()
    {
        var a = new EQOverwatch.Core.Pipeline.CharacterActivityService();
        DateTime t = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        a.OnLogLine("Kaelith", "teek", Slash, t);
        a.OnLogLine("Borvik", "teek", Slash, t.AddSeconds(20));
        Assert.Equal(2, a.Logins.Count);
        a.OnLogLine("Tamsin", "teek", Slash, t.AddMinutes(5)); // idle until a fight: no login
        a.OnLogLine("Kaelith", "teek", Slash, t.AddMinutes(6));
        Assert.Equal(2, a.Logins.Count);
        Assert.Equal(3, a.InGameOn("TEEK", t.AddMinutes(6)).Count);

        a.OnLogLine("Borvik", "teek", "It will take you about 30 seconds to prepare your camp.", t.AddMinutes(7));
        Assert.DoesNotContain("Borvik", a.InGameOn("teek", t.AddMinutes(8)));
        a.OnLogLine("Borvik", "teek", Welcome, t.AddMinutes(9));
        Assert.Equal((3, ("Borvik", "teek")), (a.Logins.Count, a.Logins.Last!.Value));
        Assert.Contains("Borvik", a.InGameOn("teek", t.AddMinutes(9)));
    }
}
