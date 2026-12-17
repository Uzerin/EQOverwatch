using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.24.3: boxed characters taking turns in a fight don't change the Leveling tab's Solo/Group/AA choice.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Leveling_keeps_a_hand_picked_choice_while_boxed_characters_take_turns()
    {
        using var h = new Harness();
        AddLog(h, "Kaelith", "frostreaver");
        AddLog(h, "Borvik", "frostreaver");
        AddLog(h, "Tamsin", "oakwynd");
        h.Pipeline.Roster.Observe("[60 Warrior] Kaelith (Human)", "frostreaver");
        h.Pipeline.Roster.Observe("[58 Cleric] Borvik (Dwarf)", "frostreaver");
        h.Pipeline.Roster.Observe("[30 Wizard] Tamsin (Gnome)", "oakwynd");
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", DateTime.UtcNow);
        h.Vm.Refresh();
        Assert.Equal("frostreaver", h.Vm.SelectedLevelingServer);

        h.Vm.LevelingAa = true; // the AA button
        for (int i = 1; i <= 4; i++)
        {
            h.Pipeline.Activity.OnLogLine(i % 2 == 1 ? "Borvik" : "Kaelith", "frostreaver", DateTime.UtcNow.AddSeconds(i));
            h.Vm.Refresh();
            Assert.True(h.Vm.LevelingAa, h.Vm.SelectedLevelingServer + "/" + h.Vm.LevelingLevel + "/" + h.Vm.SelectedToolsServer + "/" + i);
        }

        h.Vm.LevelingGroupChoice = true; // the Group button
        for (int i = 5; i <= 8; i++)
        {
            h.Pipeline.Activity.OnLogLine(i % 2 == 1 ? "Borvik" : "Kaelith", "frostreaver", DateTime.UtcNow.AddSeconds(i));
            h.Vm.Refresh();
            Assert.True(h.Vm.LevelingGroupChoice);
            Assert.False(h.Vm.LevelingAa);
        }

        Assert.Equal(60, h.Vm.LevelingLevel); // the level still follows the character played
        h.Vm.LevelingAa = true;
        h.Vm.SelectedLevelingServer = "oakwynd"; // another server: picked again for it
        Assert.False(h.Vm.LevelingAa);
    }
}
