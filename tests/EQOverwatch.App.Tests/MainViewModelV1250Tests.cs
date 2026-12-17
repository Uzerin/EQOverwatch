using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.25.0: the Leveling tab lists the task experience of the picked server and level.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Leveling_tab_lists_task_experience_for_the_server_and_level()
    {
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.MarkServerPickedByHand("Leveling");
        h.Vm.SelectedLevelingServer = "vaniki";
        h.Vm.LevelingLevel = 45;
        h.Vm.SetSharedTasks(new[]
        {
            new SharedTaskRow("vaniki", "Roost, The Grove", "Blackfeather Roost", 45, "p1", 34.4, 0, 2),
            new SharedTaskRow("vaniki", "Roost, The Ledge", "Blackfeather Roost", 44, "p2", 8.3, 0, 1),
            new SharedTaskRow("frostreaver", "Elsewhere", "Somewhere", 45, "p3", 50, 0, 1),
        });

        Assert.Equal("Task experience at levels 43–47", h.Vm.LevelingTasksTitle);
        Assert.Equal(new[] { "Roost, The Grove|17.2%|45|2|1", "Roost, The Ledge|8.3%|44|1|1" },
            h.Vm.LevelingTaskRows.Select(r => $"{r.Task}|{r.Xp}|{r.Levels}|{r.Completions}|{r.Players}"));

        h.Vm.LevelingLevel = 60;
        Assert.Empty(h.Vm.LevelingTaskRows);
        Assert.StartsWith("No task rewards seen at levels 58–62", h.Vm.LevelingTasksTitle);
    }
}
