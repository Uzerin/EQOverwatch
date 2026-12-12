using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Leveling_follows_the_level_of_the_character_played_and_a_login_clears_hand_picked_servers()
    {
        using var h = new Harness();
        AddLog(h, "Kaelith", "frostreaver");
        AddLog(h, "Borvik", "frostreaver");
        AddLog(h, "Tamsin", "oakwynd");
        h.Pipeline.Roster.Observe("[60 Warrior] Kaelith (Human)", "frostreaver");
        h.Pipeline.Roster.Observe("[17 Cleric] Borvik (Dwarf)", "frostreaver");
        h.Pipeline.Roster.Observe("[30 Wizard] Tamsin (Gnome)", "oakwynd");

        h.Vm.MarkServerPickedByHand("Leveling");
        h.Vm.SelectedLevelingServer = "oakwynd";
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", DateTime.UtcNow);
        h.Vm.Refresh();

        Assert.False(h.Vm.IsServerPickedByHand("Leveling"));
        Assert.Equal("frostreaver", h.Vm.SelectedLevelingServer);
        Assert.Equal(60, h.Vm.LevelingLevel);
        Assert.Contains("Kaelith", h.Vm.LevelingFollowText);

        h.Pipeline.Activity.OnLogLine("Borvik", "frostreaver", DateTime.UtcNow.AddSeconds(1));
        h.Vm.Refresh();
        Assert.Equal(17, h.Vm.LevelingLevel);

        h.Pipeline.Roster.Observe("[18 Cleric] Borvik (Dwarf)", "frostreaver");
        h.Vm.Refresh();
        Assert.Equal(18, h.Vm.LevelingLevel);
    }
}
