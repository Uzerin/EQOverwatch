using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.History;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public async Task The_raid_bosses_window_lists_known_bosses_by_expansion_and_adds_and_removes_your_own()
    {
        using var h = new Harness();
        string eq = Path.Combine(h.Dir, "EQ");
        Directory.CreateDirectory(Path.Combine(eq, "Resources"));
        File.WriteAllText(Path.Combine(eq, "Resources", "ZoneNames.txt"), "158^Vex Thal^0^0^4^4\n70^Grieg's End^0^0^4^4\n72^The Plane of Fear^25^0^1^1\n");
        await h.Vm.ApplyEqFolderAsync(eq);

        h.Vm.OpenRaidBossesCommand.Execute(null);
        RaidBossExpansionChoice luclin = h.Vm.RaidBossExpansionChoices.Single(c => c.Expansion == 4);
        Assert.StartsWith("The Shadows of Luclin (", luclin.Text);
        h.Vm.SelectedRaidBossExpansion = luclin;
        Assert.Contains(h.Vm.RaidBossListRows, r => r.Name == "Aten Ha Ra" && r.AddedBy == "Built in" && !r.CanRemove);
        Assert.DoesNotContain(h.Vm.RaidBossListRows, r => r.Name == "Lady Vox");
        Assert.Equal(new[] { "Grieg's End", "Vex Thal" }, h.Vm.RaidBossZoneChoices);

        Assert.False(h.Vm.AddRaidBossCommand.CanExecute(null));
        h.Vm.RaidBossAddZone = "Grieg's End";
        h.Vm.RaidBossAddName = "Lord Grimwald";
        h.Vm.AddRaidBossCommand.Execute(null);
        Assert.True(h.Vm.IsRaidBoss("Lord Grimwald"));
        RaidBossListRow grieg = Assert.Single(h.Vm.RaidBossListRows, r => r.Name == "Lord Grimwald");
        Assert.Equal(("Grieg's End", "The Shadows of Luclin", "You", true), (grieg.Zone, grieg.Expansion, grieg.AddedBy, grieg.CanRemove));

        h.Vm.RaidBossSearch = "grimwald";
        Assert.Single(h.Vm.RaidBossListRows);
        h.Vm.RaidBossSearch = string.Empty;

        h.Vm.RemoveRaidBossCommand.Execute(grieg);
        Assert.False(h.Vm.IsRaidBoss("Lord Grimwald"));
        Assert.DoesNotContain(h.Vm.RaidBossListRows, r => r.Name == "Lord Grimwald");
        h.Vm.RemoveRaidBossCommand.Execute(h.Vm.RaidBossListRows.Single(r => r.Name == "Aten Ha Ra"));
        Assert.True(h.Vm.IsRaidBoss("Aten Ha Ra")); // built-in bosses stay
    }

    [Fact]
    public void Kills_count_once_across_characters_and_the_most_fought_zone_wins()
    {
        var start = new DateTime(2026, 11, 23, 20, 44, 35);
        var fights = new[]
        {
            new BossFight("Aten Ha Ra", start, 300, 2_000_000, 30, 0, true, "Kaelith", "frostreaver", "Vex Thal"),
            new BossFight("Aten Ha Ra", start.AddSeconds(2), 300, 2_000_000, 30, 0, true, "Brinna", "frostreaver", "Vex Thal"),
            new BossFight("Aten Ha Ra", start.AddDays(-1), 30, 20_000, 17, 5, false, "Kaelith", "frostreaver", "Vex Thal"),
            new BossFight("Aten Ha Ra", start.AddDays(7), 300, 2_000_000, 30, 0, true, "Kaelith", "frostreaver", "Vex Thal"),
        };

        (Dictionary<string, string> zones, Dictionary<string, int> kills) = MainViewModel.RaidBossFightFacts(fights);
        Assert.Equal("Vex Thal", zones["Aten Ha Ra"]);
        Assert.Equal(2, kills["Aten Ha Ra"]);
    }
}
