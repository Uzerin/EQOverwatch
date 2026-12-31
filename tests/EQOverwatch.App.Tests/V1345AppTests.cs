using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Progress;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.34.5: a right-click on a tell marks it read.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Right_clicking_a_tell_on_the_overlay_marks_only_that_one_read()
    {
        DateTime now = new(2026, 12, 30, 20, 0, 0, DateTimeKind.Utc);
        var inbox = new TellInbox { KeepDays = 0 };
        inbox.OnLine("Stackprime", "frostreaver", "Jannder tells you, 'hi'", now);
        inbox.OnLine("Stackprime", "frostreaver", "Jannder tells you, 'got a minute?'", now.AddSeconds(5));
        var vm = new TellsOverlayViewModel(inbox, () => now.AddMinutes(1));
        vm.Tick();
        Assert.Equal(2, vm.Rows.Count);

        TellOverlayRow clicked = vm.Rows.Single(r => r.Text == "hi");
        vm.MarkRead(clicked);
        Assert.Equal("got a minute?", Assert.Single(vm.Rows).Text); // at once, without waiting for the next refresh
        Assert.Equal("1 unanswered", vm.CountText);
        TellEntry read = inbox.All().Single(t => t.Text == "hi");
        Assert.True(read.Read);
        Assert.False(read.Answered);
        Assert.False(inbox.MarkRead(clicked.Tell)); // a second click changes nothing
    }

    [Fact]
    public void A_tell_marked_read_stays_read_after_a_restart()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqc-tells-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var inbox = new TellInbox { KeepDays = 0 };
            inbox.SetStoragePath(path);
            inbox.OnLine("Stackprime", "frostreaver", "Jannder tells you, 'hi'", new DateTime(2026, 12, 30, 20, 0, 0, DateTimeKind.Utc));
            Assert.True(inbox.MarkRead(inbox.All().Single()));
            inbox.Flush();

            var again = new TellInbox { KeepDays = 0 };
            again.SetStoragePath(path);
            Assert.Equal(0, again.UnansweredCount());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Right_clicking_a_tell_on_the_tab_marks_it_read()
    {
        using var h = new Harness();
        h.Pipeline.TellInbox.OnLine("Stackprime", "frostreaver", "Jannder tells you, 'hi'", DateTime.UtcNow);
        h.Vm.Refresh();
        TellRowView row = Assert.Single(h.Vm.TellRows);
        Assert.True(row.IsUnanswered);

        h.Vm.MarkTellRead(row);
        Assert.Equal(0, h.Pipeline.TellInbox.UnansweredCount());
        Assert.DoesNotContain(h.Vm.TellRows, r => r.IsUnanswered);
        Assert.Equal("No unanswered tells.", h.Vm.TellStatus);
    }
}
