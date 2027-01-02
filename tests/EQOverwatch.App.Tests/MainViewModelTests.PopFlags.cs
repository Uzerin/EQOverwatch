using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Progress;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static readonly DateTime PopNow = new(2027, 2, 5, 20, 0, 0, DateTimeKind.Utc);

    private static (PopFlagsViewModel Vm, ProgressStore Store, List<string> Copied, Func<int, DateTime> At) PopSetup()
    {
        var store = new ProgressStore();
        var copied = new List<string>();
        DateTime now = PopNow;
        var vm = new PopFlagsViewModel(new PopHost
        {
            Progress = store,
            Characters = () => new[] { ("Testwar", "vaniki"), ("Testmonk", "vaniki"), ("Testcleric", "frostreaver") },
            IsActive = name => name == "Testwar",
            Copy = copied.Add,
            Save = () => { },
            UtcNow = () => now,
        });
        return (vm, store, copied, s => now = PopNow.AddSeconds(s));
    }

    private static PopRowView PopRow(PopFlagsViewModel vm, string id) => vm.Rows.Single(r => r.Id == id);

    [Fact]
    public void Pop_flags_show_each_own_character_and_who_still_needs_a_step()
    {
        (PopFlagsViewModel vm, ProgressStore store, _, _) = PopSetup();
        store.OnLine("Testwar", "vaniki", "You have entered The Plane of Tranquility.", PopNow);
        store.OnLine("Testwar", "vaniki", "You say, 'what ward'", PopNow);
        store.OnLine("Testwar", "vaniki", "You've received a character flag!", PopNow);
        vm.OnTimer();

        Assert.Equal("vaniki", vm.Server); // the one who is playing
        Assert.Equal(new[] { "Testmonk", "Testwar" }, vm.Columns);
        Assert.Equal(new[] { "0 of 2", "1 of 2" }, vm.Rows[0].Cells.Select(c => c.Text));
        PopRowView ward = PopRow(vm, "disease-ward");
        Assert.Equal(new[] { "missing", "log" }, ward.Cells.Select(c => c.Kind));
        Assert.Equal("Testmonk", ward.StillNeed);

        vm.ToggleCommand.Execute(ward.Cells[0]);
        Assert.Equal("hand", PopRow(vm, "disease-ward").Cells[0].Kind);
        vm.OnlyMissing = true;
        Assert.DoesNotContain(vm.Rows, r => r.Id == "disease-ward");
        vm.OnlyMissing = false;

        vm.ToggleCommand.Execute(PopRow(vm, "disease-ward").Cells[1]); // off, then back to what the log says
        Assert.Equal("missing", PopRow(vm, "disease-ward").Cells[1].Kind);
        vm.ToggleCommand.Execute(PopRow(vm, "disease-ward").Cells[1]);
        Assert.Equal("log", PopRow(vm, "disease-ward").Cells[1].Kind);

        vm.Characters[0].IsShown = false;
        Assert.Equal(new[] { "Testwar" }, vm.Columns);
        var saved = new AppSettings();
        vm.Save(saved);
        Assert.Equal(new[] { "Testmonk|vaniki" }, saved.PopHidden);
    }

    [Fact]
    public void A_pop_walkthrough_follows_the_conversation()
    {
        (PopFlagsViewModel vm, ProgressStore store, List<string> copied, Func<int, DateTime> at) = PopSetup();
        void Log(int second, string line) => store.OnLine("Testwar", "vaniki", line, PopNow.AddSeconds(second));
        PopDetailView Detail() => PopRow(vm, "storms-askr").Detail!;
        PopLineView Line(string text) => Detail().Lines.First(l => l.Text == text && l.Kind != "done");

        Log(0, "You have entered The Plane of Storms.");
        vm.OnTimer();
        vm.OpenCommand.Execute(PopRow(vm, "storms-askr"));
        Assert.Equal("Testwar", vm.Walker);
        Assert.Equal("next", Line("Hand in the Storm Giant Head").Kind);
        Assert.Equal("Don't hand in yet: 3 steps to go first", Line("Hand in Askr's Sealed Bag of Verity").Status);
        Assert.Empty(Detail().Note);

        Log(1, "You offered 1 Storm Giant Head to Askr the Lost.");
        Log(3, "You say, 'continue'");
        at(4);
        vm.OnTimer();
        Assert.Equal("Waiting for an answer", Line("Say \"continue\"").Status);
        Assert.StartsWith("You haven't finished this conversation. Stay in Plane of Storms", Detail().Note);
        at(9);
        vm.OnTimer();
        Assert.Equal("No answer yet: say it again", Line("Say \"continue\"").Status);
        vm.CopyLineCommand.Execute(Line("Say \"continue\""));
        Assert.Equal("/say continue", Assert.Single(copied));

        Log(10, "You say, 'continue'");
        Log(11, "Askr the Lost says 'To the south of Grenidor lay Srerendi.'");
        vm.OnTimer();
        Assert.Contains(Detail().Lines, l => l.Status.StartsWith("Askr the Lost answered, ", StringComparison.Ordinal));

        Log(20, "You have entered The Plane of Tranquility.");
        vm.OnTimer();
        Assert.StartsWith("You left Plane of Storms before the conversation was finished. You stopped at Askr the Lost: Say \"continue\".", Detail().Note);

        vm.OpenCommand.Execute(PopRow(vm, "storms-askr"));
        Assert.Null(PopRow(vm, "storms-askr").Detail);
    }

    [Fact]
    public void The_pop_flags_tab_is_remembered()
    {
        using var h = new Harness((s, _) => { s.LastProgressTab = MainViewModel.PopFlagsProgressTab; s.PopOnlyMissing = true; });
        Assert.Equal(MainViewModel.PopFlagsProgressTab, h.Vm.SelectedProgressTab);
        Assert.True(h.Vm.PopFlags.OnlyMissing);
    }
}
