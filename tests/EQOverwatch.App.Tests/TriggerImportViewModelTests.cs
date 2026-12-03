using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Sharing.Import;
using Xunit;

namespace EQOverwatch.App.Tests;

public class TriggerImportViewModelTests
{
    private static ForeignTrigger Trigger(string name, string pattern, string folder, bool on = true) =>
        new(new TriggerRule { Name = name, Pattern = pattern, UseRegex = false, IsEnabled = on, Folder = folder }, Array.Empty<string>(), string.Empty);

    private static ForeignTriggerSet Set() => new(ForeignApp.Gina, "test.gtp", new[]
    {
        Trigger("Rampage", "goes on a RAMPAGE", "GINA / Raids / Velious"),
        Trigger("Gaze", "gazes at you", "GINA / Raids / Velious", on: false),
        Trigger("Invis", "starting to appear", "GINA / Common"),
    }, 0);

    [Fact]
    public void The_tree_follows_the_folders_and_ticks_all_but_triggers_already_in_the_app()
    {
        var existing = new[] { new TriggerRule { Name = "Invis", Pattern = "starting to appear" } };
        var vm = new TriggerImportViewModel(existing, (_, _) => { });
        vm.Show(Set());

        Assert.Equal(new[] { "Raids", "Common" }, vm.Tree.Select(n => n.Name));
        TriggerImportNode velious = Assert.Single(vm.Tree[0].Children);
        Assert.Equal("2 triggers", velious.Detail);
        Assert.True(velious.IsChecked);
        TriggerImportNode invis = Assert.Single(vm.Tree[1].Children);
        Assert.True(invis.IsDuplicate);
        Assert.False(invis.IsChecked);
        Assert.Contains("1 already in the app", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Unticking_a_trigger_marks_its_folders_partly_ticked_and_import_adds_the_rest()
    {
        IReadOnlyList<TriggerRule>? added = null;
        var vm = new TriggerImportViewModel(Array.Empty<TriggerRule>(), (rules, _) => added = rules);
        vm.Show(Set());

        TriggerImportNode velious = vm.Tree[0].Children[0];
        velious.Children.Single(c => c.Name == "Gaze").IsChecked = false;
        Assert.Null(velious.IsChecked);
        Assert.Null(vm.Tree[0].IsChecked);

        vm.ImportTurnedOff = true;
        vm.ImportCommand.Execute(null);

        Assert.NotNull(added);
        Assert.Equal(new[] { "Rampage", "Invis" }, added!.Select(r => r.Name));
        Assert.All(added, r => Assert.False(r.IsEnabled));
        Assert.Equal("GINA / Raids / Velious", added[0].Folder);

        vm.Tree[0].IsChecked = false; // a folder's tick sets all of it
        Assert.All(vm.Tree[0].Triggers(), n => Assert.False(n.IsChecked));
    }
}
