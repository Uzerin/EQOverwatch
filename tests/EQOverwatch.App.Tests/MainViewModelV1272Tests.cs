using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.27.2: Leveling → Tasks pools every server's rewards by default.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Tasks_tab_pools_every_server_and_counts_the_servers_of_each_task()
    {
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.SetSharedTasks(new[]
        {
            new SharedTaskRow("bristle", "Basic Training", "Tutorial", 2, "p1", 14.286, 0, 1),
            new SharedTaskRow("lethar", "Basic Training", "Tutorial", 2, "p2", 14.286, 0, 1),
            new SharedTaskRow("mischief", "Basic Training", "Tutorial", 2, "p3", 21.429, 0, 1),
            new SharedTaskRow("mischief", "Only Here", "Somewhere", 10, "p3", 5, 0, 1),
        });

        Assert.Equal("All servers", h.Vm.TaskServer);
        Assert.Equal("All servers", h.Vm.TaskServers[0]);
        Assert.Equal("Tasks on all servers (2)", h.Vm.TasksTitle);
        TaskListView basic = h.Vm.TaskRows.Single(r => r.Task == "Basic Training");
        Assert.Equal((3, 3), (basic.Players, basic.Servers));
        Assert.Equal(1, h.Vm.TaskRows.Single(r => r.Task == "Only Here").Servers);
        h.Vm.SelectedTaskRow = basic;
        Assert.Equal("14.3%", h.Vm.TaskLevelRows.Single(r => !r.Estimated).Reward.Replace(',', '.')); // the median, so one server's bonus doesn't skew it
    }
}
