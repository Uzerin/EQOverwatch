using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Undo_puts_removed_triggers_back_in_place_with_their_settings()
    {
        using var h = new Harness();
        h.Vm.AddRuleCommand.Execute(null);
        h.Vm.AddRuleCommand.Execute(null);
        h.Vm.AddRuleCommand.Execute(null);
        TriggerRuleViewModel middle = h.Vm.Rules[1];
        middle.Name = "Mez";
        middle.Pattern = "You mesmerize";
        middle.ClipboardEnabled = true;
        middle.ClipboardText = "/rs mez";
        Guid id = middle.Id;

        h.Vm.SelectedRule = middle;
        h.Vm.RemoveRuleCommand.Execute(null);
        Assert.Equal(2, h.Vm.Rules.Count);
        Assert.True(h.Vm.CanUndoRemove);
        Assert.Equal("Removed 'Mez'.", h.Vm.UndoRemoveText);

        h.Vm.UndoRemoveCommand.Execute(null);
        Assert.Equal(3, h.Vm.Rules.Count);
        TriggerRuleViewModel back = h.Vm.Rules[1];
        Assert.Equal(id, back.Id);
        Assert.Equal("/rs mez", back.ClipboardText);
        Assert.False(h.Vm.CanUndoRemove);
    }

    [Fact]
    public void Several_picked_triggers_are_removed_and_put_back_together_and_the_offer_ends_after_30_seconds()
    {
        using var h = new Harness();
        for (int i = 0; i < 4; i++)
        {
            h.Vm.AddRuleCommand.Execute(null);
        }

        List<Guid> order = h.Vm.Rules.Select(r => r.Id).ToList();
        h.Vm.SetPickedRules(new[] { h.Vm.Rules[0], h.Vm.Rules[2] });
        h.Vm.RemoveRuleCommand.Execute(null);
        Assert.Equal(2, h.Vm.Rules.Count);
        Assert.Equal("Removed 2 triggers.", h.Vm.UndoRemoveText);

        h.Vm.UndoRemoveCommand.Execute(null);
        Assert.Equal(order, h.Vm.Rules.Select(r => r.Id).ToList());

        h.Vm.SelectedRule = h.Vm.Rules[3];
        h.Vm.SetPickedRules(Array.Empty<TriggerRuleViewModel>());
        h.Vm.RemoveRuleCommand.Execute(null);
        h.Vm.TickTriggerExtras(DateTime.UtcNow.AddSeconds(31));
        Assert.False(h.Vm.CanUndoRemove);
    }

    [Fact]
    public void Snoozing_from_the_overlay_mutes_the_trigger_and_the_editor_can_unsnooze_it()
    {
        using var h = new Harness();
        h.Vm.AddRuleCommand.Execute(null);
        TriggerRuleViewModel rule = h.Vm.Rules[0];
        h.Vm.SelectedRule = rule;

        Assert.True(h.Vm.IsCustomTrigger(rule.Id));
        Assert.False(h.Vm.IsCustomTrigger(Guid.NewGuid()));

        h.Vm.SnoozeTrigger(rule.Id, TimeSpan.FromMinutes(10));
        Assert.True(rule.IsSnoozed);
        Assert.StartsWith("Snoozed until", rule.SnoozeText);
        Assert.NotNull(h.Pipeline.Triggers.SnoozedUntil(rule.Id, DateTime.UtcNow));

        h.Vm.UnsnoozeRuleCommand.Execute(null);
        Assert.False(rule.IsSnoozed);
        Assert.Null(h.Pipeline.Triggers.SnoozedUntil(rule.Id, DateTime.UtcNow));
    }

    [Fact]
    public void A_count_up_bar_fills_and_shows_the_time_so_far()
    {
        DateTime t0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
        var bar = new TimerBarViewModel(1);
        var snapshot = new ActiveTimerSnapshot(1, Guid.NewGuid(), "Watch", "Tester", TimerKind.Countdown, "Watch", t0, t0.AddSeconds(100), 100)
        {
            CountUp = true,
        };

        bar.Update(snapshot, t0.AddSeconds(25));
        Assert.Equal(0.25, bar.Fraction, 3);
        Assert.False(bar.IsUrgent);
        Assert.Contains("25", bar.RemainingText);
    }
}
