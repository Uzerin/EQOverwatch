using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Progress;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.35.5: What's Next in PoP Flags.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Whats_next_groups_what_each_character_can_do()
    {
        (PopFlagsViewModel vm, ProgressStore store, List<string> copied, _) = PopSetup();
        store.OnLine("Testwar", "vaniki", "Mavuin is grateful to you for taking his case before the Tribunal.  The information", PopNow);
        vm.OnTimer();
        Assert.True(vm.ShowChecklist);
        Assert.Empty(vm.Next);

        vm.ShowNext = true;
        Assert.Equal(new[] { "On your own", "With a group", "Raids that give a flag now", "Raids that need another flag first" }, vm.Next.Where(r => r.IsHead).Select(r => r.What));
        Assert.Equal("Testmonk", vm.Next.Single(r => r.Id == "justice-info").Who);
        Assert.Equal("Testmonk, Testwar", vm.Next.Single(r => r.Id == "disease-ward").Who);
        Assert.Equal("Testwar", vm.Next.Single(r => r.Id == "storms-askr").Who);
        Assert.Equal(new[] { "Testwar", "Testmonk (needs Plane of Justice trial)" }, vm.Next.Where(r => r.Id == "valor-aerindar").Select(r => r.Who));
        Assert.Equal(new[] { "16 flags to go", "15 flags to go" }, vm.Access[0].Cells.Select(c => c.Text));
        Assert.Equal("Never", vm.Access[^1].Cells[0].Text);
        Assert.NotEqual("Never", vm.Access[^1].Cells[1].Text);

        Assert.Equal("/say what ward", vm.Next.Single(r => r.Id == "disease-ward").Copy);
        Assert.False(vm.Next.Single(r => r.Id == "storms-askr").HasCopy);
        vm.CopySeerCommand.Execute(PopFlagsViewModel.SeerList);
        Assert.Equal("/say Guide my meditation", Assert.Single(copied));
    }

    [Fact]
    public void Clicking_something_to_do_opens_it_in_the_checklist_and_the_view_is_remembered()
    {
        (PopFlagsViewModel vm, _, _, _) = PopSetup();
        vm.OnTimer();
        vm.ShowNext = true;
        var settings = new AppSettings();
        vm.Save(settings);
        Assert.True(settings.PopNext);

        vm.GoToCommand.Execute(vm.Next.Single(r => r.Id == "disease-ward"));
        Assert.True(vm.ShowChecklist);
        Assert.True(PopRow(vm, "disease-ward").IsOpen);

        (PopFlagsViewModel again, _, _, _) = PopSetup();
        again.Restore(settings);
        again.OnTimer();
        Assert.True(again.ShowNext);
        Assert.NotEmpty(again.Next);
    }
}
