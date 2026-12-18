using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.App.Tests;

public sealed class V1262Tests
{
    [Fact]
    public void With_several_mobs_the_dps_overlay_shows_the_one_with_the_lowest_estimated_hp()
    {
        var tracker = new LiveDpsTracker();
        var t = new DateTime(2026, 12, 18, 21, 0, 1);
        tracker.OnCombatEvent(new CombatEvent(t, CombatEventKind.Damage, "Stackprime", "a blizzard spider", 900, DamageKind.Melee, "hit"));
        tracker.OnCombatEvent(new CombatEvent(t.AddSeconds(1), CombatEventKind.Damage, "Stackprime", "a frost wolf", 400, DamageKind.Melee, "hit"));
        tracker.OnCombatEvent(new CombatEvent(t.AddSeconds(2), CombatEventKind.Damage, "Stackprime", "an ice goblin", 300, DamageKind.Melee, "hit"));
        var vm = new DpsOverlayViewModel(() => tracker.Snapshot)
        {
            // The spider takes the most damage, but the wolf is closest to dying; the goblin has no recorded kills.
            Progress = e => e.TargetName switch
            {
                "a blizzard spider" => new FightEstimate(0.30, 120, 4),
                "a frost wolf" => new FightEstimate(0.77, 20, 6),
                _ => null,
            },
            Regen = e => new MobRegen(1.5, 10_000, 3) is var r && e.TargetName == "a frost wolf" ? r : null,
        };

        vm.Tick();

        Assert.Equal("a frost wolf +2", vm.TargetName);
        Assert.Equal("23% HP", vm.HpText); // the bar names no mob: the title does
        Assert.Equal("Estimated from 6 recorded kills of this mob", vm.HpTip);
        Assert.StartsWith("Regen ~1.5/s", vm.RegenText, StringComparison.Ordinal);
    }

    [Fact]
    public void With_several_mobs_and_no_estimates_the_title_names_the_mob_taking_the_most_damage()
    {
        var tracker = new LiveDpsTracker();
        var t = new DateTime(2026, 12, 18, 21, 0, 1);
        tracker.OnCombatEvent(new CombatEvent(t, CombatEventKind.Damage, "Stackprime", "a blizzard spider", 900, DamageKind.Melee, "hit"));
        tracker.OnCombatEvent(new CombatEvent(t.AddSeconds(1), CombatEventKind.Damage, "Stackprime", "a frost wolf", 400, DamageKind.Melee, "hit"));
        var vm = new DpsOverlayViewModel(() => tracker.Snapshot) { Progress = _ => null };

        vm.Tick();

        Assert.Equal("a blizzard spider +1", vm.TargetName);
        Assert.Equal(string.Empty, vm.HpText);
    }

    [Fact]
    public void The_tells_overlay_has_no_count_line_when_nothing_is_waiting()
    {
        var vm = new TellsOverlayViewModel(new EQOverwatch.Core.Progress.TellInbox());

        Assert.Equal(string.Empty, vm.CountText); // the window shows "No unanswered tells" only while unlocked
        Assert.False(vm.HasUnanswered);
    }
}
