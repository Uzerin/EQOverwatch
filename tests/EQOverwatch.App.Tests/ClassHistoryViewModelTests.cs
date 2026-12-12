using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Roster;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.17.0: the Class History tab in Character Data.</summary>
public class ClassHistoryViewModelTests
{
    private const string Server = "frostreaver";

    private static readonly DateTime[] Fights =
    {
        new(2026, 9, 10, 20, 0, 0, DateTimeKind.Local),
        new(2026, 10, 20, 20, 0, 0, DateTimeKind.Local),
        new(2026, 10, 25, 20, 0, 0, DateTimeKind.Local),
        new(2026, 12, 5, 20, 0, 0, DateTimeKind.Local),
    };

    private static (PlayerRoster Roster, ClassHistoryViewModel Vm) Make()
    {
        var roster = new PlayerRoster();
        roster.LearnPlayer("Testcleric", "Cleric", 60, Server, new DateTime(2026, 9, 2, 19, 4, 0, DateTimeKind.Local));
        var vm = new ClassHistoryViewModel(roster, "Testcleric", Server,
            () => Fights.Select(f => roster.GetClassLabel("Testcleric", Server, f)).ToList());
        return (roster, vm);
    }

    [Fact]
    public void Adding_a_change_lists_it_and_counts_the_fights_it_relabels()
    {
        (_, ClassHistoryViewModel vm) = Make();
        Assert.Single(vm.Rows);
        Assert.Equal("Cleric", vm.NewClass);

        vm.NewDate = new DateTime(2026, 10, 14);
        vm.NewTime = "20:00";
        vm.NewClass = "Shaman";
        vm.AddCommand.Execute(null);

        Assert.Equal(new[] { "Cleric", "Shaman" }, vm.Rows.Select(r => r.Class));
        Assert.Equal("Added by you", vm.Rows[1].SourceText);
        Assert.Contains("3 fights in the Encounter DPS list now show the new class", vm.Message);

        vm.NewDate = new DateTime(2026, 11, 30);
        vm.NewTime = "6:22 PM";
        vm.NewClass = "Cleric";
        vm.AddCommand.Execute(null);
        Assert.Equal(new[] { "Cleric", "Shaman", "Cleric" }, vm.Rows.Select(r => r.Class));
        Assert.Contains("1 fight in the Encounter DPS list now shows the new class", vm.Message);
    }

    [Fact]
    public void Insert_below_sets_the_picker_just_after_the_row_and_remove_takes_it_out()
    {
        (PlayerRoster roster, ClassHistoryViewModel vm) = Make();
        vm.InsertBelowCommand.Execute(vm.Rows[0]);
        Assert.Equal(new DateTime(2026, 9, 2), vm.NewDate);
        Assert.Equal("19:05", vm.NewTime);

        vm.NewClass = "Druid";
        vm.AddCommand.Execute(null);
        Assert.Equal("DRU", roster.GetClassLabel("Testcleric", Server, Fights[0]));

        vm.RemoveCommand.Execute(vm.Rows[1]);
        Assert.Single(vm.Rows);
        Assert.Equal("CLR", roster.GetClassLabel("Testcleric", Server, Fights[0]));
        Assert.Contains("4 fights", vm.Message);
    }

    [Fact]
    public void A_time_that_cannot_be_read_asks_for_one()
    {
        (_, ClassHistoryViewModel vm) = Make();
        vm.NewTime = "soon";
        vm.AddCommand.Execute(null);
        Assert.Single(vm.Rows);
        Assert.Contains("Pick a date and a time", vm.Message);
    }
}
