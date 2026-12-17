using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.25.1: Leveling → Tasks lists every task on the server, and the picked task's reward at each level.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Tasks_tab_lists_tasks_a_to_z_and_the_picked_tasks_levels_highest_first()
    {
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.MarkServerPickedByHand("Leveling");
        h.Vm.SelectedLevelingServer = "vaniki";
        h.Vm.SetSharedTasks(new[]
        {
            new SharedTaskRow("vaniki", "Roost, The Grove", "Blackfeather Roost", 45, "p1", 34.4, 0, 2),
            new SharedTaskRow("vaniki", "Roost, The Grove", "Blackfeather Roost", 51, "p1", 9, 0, 1),
            new SharedTaskRow("vaniki", "A Simple Task", "Kael Drakkel", 73, "p2", 19.5, 0, 1),
            new SharedTaskRow("frostreaver", "Elsewhere", "Somewhere", 45, "p3", 50, 0, 1),
        });

        Assert.Equal("vaniki", h.Vm.TaskServer);
        Assert.Equal("Tasks on Vaniki (2)", h.Vm.TasksTitle);
        Assert.Equal(new[] { "A Simple Task|73|1|1", "Roost, The Grove|45–51|3|1" },
            h.Vm.TaskRows.Select(r => $"{r.Task}|{r.Levels}|{r.Completions}|{r.Players}"));
        Assert.Equal("A Simple Task", h.Vm.SelectedTaskRow?.Task);

        h.Vm.SelectedTaskRow = h.Vm.TaskRows[1];
        Assert.Equal("Roost, The Grove by level", h.Vm.TaskLevelsTitle);
        Assert.Equal(new[] { "51|9.0%|1", "45|17.2%|2" }, h.Vm.TaskLevelRows.Select(r => $"{r.Level}|{r.Xp}|{r.Completions}"));

        h.Vm.TaskFind = "kael";
        Assert.Equal("Tasks on Vaniki (1 of 2)", h.Vm.TasksTitle);
        Assert.Equal("A Simple Task", Assert.Single(h.Vm.TaskRows).Task);

        h.Vm.TaskServer = "frostreaver"; // picked by hand: stays when the Zones tab's server changes
        h.Vm.TaskFind = string.Empty;
        h.Vm.SelectedLevelingServer = "vaniki";
        Assert.Equal("frostreaver", h.Vm.TaskServer);
        Assert.Equal("Elsewhere", Assert.Single(h.Vm.TaskRows).Task);
    }
}
