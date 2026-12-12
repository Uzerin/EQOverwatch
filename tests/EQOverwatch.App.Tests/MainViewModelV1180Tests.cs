using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.18.0: the What's New window after an update.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void The_built_in_changelog_has_this_version()
    {
        Assert.Contains(MainViewModel.AllReleaseNotes, n => !n.IsFolded && n.First == MainViewModel.CurrentVersion);
    }

    [Fact]
    public void What_is_new_shows_once_per_update_and_not_on_a_first_install()
    {
        using (var first = new Harness())
        {
            Assert.Empty(first.Vm.WhatsNewAfterUpdate(firstRun: true));
            Assert.Equal(MainViewModel.CurrentVersion.ToString(3), first.Vm.BuildSettings().WhatsNewSeenVersion);
        }

        using var h = new Harness((s, _) => s.WhatsNewSeenVersion = "1.16.2");
        Assert.Equal("Everything new since your last version, 1.16.2", h.Vm.WhatsNewSince);
        var notes = h.Vm.WhatsNewAfterUpdate(firstRun: false);
        Assert.Equal(MainViewModel.CurrentVersion, notes[0].First);
        Assert.Contains(notes, n => n.Label == "1.16.x");

        h.Vm.MarkWhatsNewSeen(doNotShowAgain: false);
        Assert.Empty(h.Vm.WhatsNewAfterUpdate(firstRun: false)); // the same version again
    }

    [Fact]
    public void Do_not_show_again_turns_the_window_off_for_later_updates()
    {
        using var h = new Harness((s, _) => s.WhatsNewSeenVersion = "1.17.0");
        Assert.NotEmpty(h.Vm.WhatsNewAfterUpdate(firstRun: false));
        h.Vm.MarkWhatsNewSeen(doNotShowAgain: true);
        Assert.False(h.Vm.BuildSettings().ShowWhatsNew);

        using var later = new Harness((s, _) => { s.WhatsNewSeenVersion = "1.17.0"; s.ShowWhatsNew = false; });
        Assert.Empty(later.Vm.WhatsNewAfterUpdate(firstRun: false));
        Assert.Equal(MainViewModel.CurrentVersion.ToString(3), later.Vm.BuildSettings().WhatsNewSeenVersion);
    }

    [Fact]
    public void An_update_from_before_this_window_existed_shows_recent_changes()
    {
        using var h = new Harness();
        Assert.Equal("The latest changes", h.Vm.WhatsNewSince);
        Assert.NotEmpty(h.Vm.WhatsNewAfterUpdate(firstRun: false));
    }
}
