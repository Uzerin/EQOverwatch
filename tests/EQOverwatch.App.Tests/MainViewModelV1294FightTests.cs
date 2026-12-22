using System.Windows.Controls;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.29.4: picked fights and players stay picked while fights come in.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Picked_fights_stay_picked_when_fights_come_in_live_or_from_history()
    {
        using var h = new Harness();
        static CombatEvent At(int minute, string mob) => Hit("Kaelith", mob, 100 + minute, 0) with { Timestamp = new DateTime(2026, 10, 20, 1, 0, 0).AddMinutes(minute) };
        for (int n = 0; n < 20; n++)
        {
            h.Pipeline.LiveDps.OnCombatEvent(At(n * 2, "a rat"));
        }

        h.Vm.Refresh();
        var list = h.Vm.Encounters;
        EncounterRowViewModel first = list[^1], second = list[^3];
        h.Vm.SelectedEncounter = first;
        h.Vm.SetPickedEncounters(new[] { first, second });
        EncounterSnapshot sample = h.Pipeline.LiveDps.Snapshot.Completed[0];
        for (int n = 0; n < 5; n++)
        {
            h.Pipeline.LiveDps.OnCombatEvent(At(100 + n * 2, "a bat"));
            h.Pipeline.HistoricalDps.Restore(new[] { sample with { TargetName = "a snake", StartTime = sample.StartTime.AddHours(-1 - n), EndTime = sample.EndTime.AddHours(-1 - n) } });
            h.Vm.Refresh();
            Assert.Same(list, h.Vm.Encounters); // never swapped for a few fights: the grid keeps every picked row
            Assert.Same(first, h.Vm.SelectedEncounter);
            Assert.True(h.Vm.IsCombinedPick);
        }

        Assert.Equal(30, list.Count);
    }

    [Fact]
    public void A_tables_picked_row_stays_picked_when_its_rows_are_replaced()
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                var grid = new DataGrid { AutoGenerateColumns = false };
                grid.Columns.Add(new DataGridTextColumn { Binding = new System.Windows.Data.Binding("Zone") });
                Presentation.SortKeeper.SetKeep(grid, true);
                grid.ItemsSource = new[] { new ZoneKills("Sebilis", 1), new ZoneKills("Chardok", 2) };
                grid.SelectedIndex = 1;
                grid.ItemsSource = new[] { new ZoneKills("Kael", 9), new ZoneKills("Sebilis", 1), new ZoneKills("Chardok", 3) };
                Assert.Equal(new ZoneKills("Chardok", 3), grid.SelectedItem);
                grid.UnselectAll();
                grid.ItemsSource = new[] { new ZoneKills("Chardok", 4) };
                Assert.Null(grid.SelectedItem); // unpicked by hand
            }
            catch (Exception ex)
            {
                failed = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failed);
    }

    private sealed record ZoneKills(string Zone, int Kills);

    [Fact]
    public void The_map_does_not_change_zones_when_boxed_characters_take_turns()
    {
        using Harness h = BoxedHarness();
        DateTime t = DateTime.UtcNow.AddMinutes(-5);
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Welcome, t);
        h.Pipeline.Activity.OnLogLine("Borvik", "frostreaver", Welcome, t.AddSeconds(5));
        h.Vm.Refresh();
        Assert.Equal("Borvik", h.Vm.MapCharacter()?.CharacterName);
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Slash, t.AddSeconds(90));
        h.Vm.Refresh();
        Assert.Equal("Borvik", h.Vm.MapCharacter()?.CharacterName);
    }

    [Fact]
    public void A_players_row_stays_with_the_player_when_the_ranks_change()
    {
        using var h = new Harness();
        h.Pipeline.LiveDps.OnCombatEvent(Hit("Kaelith", "a rat", 100, 1));
        h.Pipeline.LiveDps.OnCombatEvent(Hit("Borvik", "a rat", 50, 2));
        h.Vm.Refresh();
        ParticipantRowViewModel borvik = h.Vm.Participants[1];
        h.Pipeline.LiveDps.OnCombatEvent(Hit("Tamsin", "a rat", 900, 3));
        h.Pipeline.LiveDps.OnCombatEvent(Hit("Borvik", "a rat", 500, 4));
        h.Vm.Refresh();
        Assert.Equal(new[] { "Tamsin", "Borvik", "Kaelith" }, h.Vm.Participants.Select(p => p.Name));
        Assert.Same(borvik, h.Vm.Participants[1]);
        Assert.Equal(550, borvik.TotalDamage);
    }
}
