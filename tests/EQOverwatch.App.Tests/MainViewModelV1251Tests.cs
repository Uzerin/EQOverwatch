using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.25.1–1.25.4: Leveling → Tasks lists every task on the server, and the picked task's reward at each level.</summary>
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
            new SharedTaskRow("vaniki", "A Simple Task", "Kael Drakkel", 75, "p2", 12, 0, 1),
            new SharedTaskRow("vaniki", "A Simple Task", "Kael Drakkel", 77, "p2", 9, 0, 1),
            new SharedTaskRow("vaniki", "A Simple Task", "Kael Drakkel", 85, "p2", 0, 3, 1),
            new SharedTaskRow("frostreaver", "Elsewhere", "Somewhere", 45, "p3", 50, 0, 1),
        });

        Assert.Equal("All servers", h.Vm.TaskServer); // 1.27.2: every server pooled until one is picked
        Assert.Equal("Tasks on all servers (3)", h.Vm.TasksTitle);
        h.Vm.TaskServer = "vaniki";
        Assert.Equal("Tasks on Vaniki (2)", h.Vm.TasksTitle);
        Assert.Equal(new[] { "A Simple Task|73–85|4|1", "Roost, The Grove|45–51|3|1" },
            h.Vm.TaskRows.Select(r => $"{r.Task}|{r.Levels}|{r.Completions}|{r.Players}"));
        Assert.Equal("A Simple Task", h.Vm.SelectedTaskRow?.Task);
        Assert.Equal("79|~6.8%|estimated", h.Vm.TaskLevelRows[0].Level + "|" + h.Vm.TaskLevelRows[0].Reward + "|" + h.Vm.TaskLevelRows[0].Completions);
        Assert.Equal(new[] { 77, 75, 73 }, h.Vm.TaskLevelRows.Where(r => !r.Estimated).Select(r => r.Level));
        Assert.True(h.Vm.HasTaskAa);
        Assert.Equal("85|3|1", Assert.Single(h.Vm.TaskAaRows) is var aa ? $"{aa.Level}|{aa.Reward}|{aa.Completions}" : "");

        h.Vm.SelectedTaskRow = h.Vm.TaskRows[1];
        Assert.Equal("Roost, The Grove: experience by level", h.Vm.TaskLevelsTitle);
        Assert.Equal(new[] { "51|9.0%|1", "45|17.2%|2" }, h.Vm.TaskLevelRows.Select(r => $"{r.Level}|{r.Reward}|{r.Completions}"));
        Assert.False(h.Vm.HasTaskAa);

        h.Vm.TaskFind = "kael";
        Assert.Equal("Tasks on Vaniki (1 of 2)", h.Vm.TasksTitle);
        Assert.Equal("A Simple Task", Assert.Single(h.Vm.TaskRows).Task);

        h.Vm.TaskServer = "frostreaver"; // picked: stays when the Zones tab's server changes
        h.Vm.TaskFind = string.Empty;
        h.Vm.SelectedLevelingServer = "vaniki";
        Assert.Equal("frostreaver", h.Vm.TaskServer);
        Assert.Equal("Elsewhere", Assert.Single(h.Vm.TaskRows).Task);
    }

    [Fact]
    public void Zone_median_hp_uses_the_mobs_in_the_band_and_falls_back_to_the_zone()
    {
        string n(long v) => v.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal(n(30000), EQOverwatch.App.ViewModels.MainViewModel.MedianHpText(new[] { (20000L, true), (30000L, true), (90000L, true), (500000L, false), (0L, true) }));
        Assert.Equal(n(25000), EQOverwatch.App.ViewModels.MainViewModel.MedianHpText(new[] { (20000L, true), (30000L, true) }));
        Assert.Equal(n(500000), EQOverwatch.App.ViewModels.MainViewModel.MedianHpText(new[] { (500000L, false), (0L, true) })); // none known in the band
        Assert.Equal("—", EQOverwatch.App.ViewModels.MainViewModel.MedianHpText(Array.Empty<(long, bool)>()));
    }

    [Fact]
    public void Community_shows_task_completions_overall_and_per_server()
    {
        using var h = new Harness();
        h.Vm.SetCommunity(CommunityStats.Parse("""{"today":1,"week":2,"ever":3,"k":10,"d":20,"i":5,"h":7,"t":1234,"servers":[{"s":"vaniki","today":1,"ever":2,"k":1,"d":1,"i":1,"h":1,"t":33}]}"""));
        Assert.EndsWith("7 leveling hours · " + 1234.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " tasks", h.Vm.CommunityDataText);
        Assert.Equal("33", Assert.Single(h.Vm.CommunityServers).Tasks);
        Assert.Equal(0, CommunityStats.Parse("""{"servers":[{"s":"vaniki"}]}""").Servers[0].Tasks); // an older service
    }
}
