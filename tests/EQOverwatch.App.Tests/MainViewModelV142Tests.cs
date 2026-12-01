using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_dps_overlay_shows_the_mobs_hp_left_and_time_left_in_its_red_bar()
    {
        var tracker = new LiveDpsTracker();
        tracker.OnCombatEvent(new CombatEvent(new DateTime(2026, 11, 30, 21, 0, 1), CombatEventKind.Damage, "Stackprime", "Lord Yelinak", 900, DamageKind.Melee, "hit"));
        var vm = new DpsOverlayViewModel(() => tracker.Snapshot) { Progress = _ => new FightEstimate(0.62, 100, 3) };

        vm.Tick();

        Assert.Equal(0.38, vm.HpLeftFraction, 6);
        Assert.Equal("38% HP", vm.HpText);
        Assert.Equal("about 1:40 left", vm.TimeLeftText);
        Assert.Equal("Estimated from 3 recorded kills of this mob", vm.HpTip);
    }

    [Fact]
    public void The_mob_hp_bar_color_is_edited_in_the_colors_window_and_saved()
    {
        using var h = new Harness();
        Assert.Equal(MainViewModel.DefaultMobHpBarHex, h.Vm.MobHpBarHex);
        string? told = null;
        h.Vm.MobHpBarColorChanged += hex => told = hex;

        h.Vm.OverlayColors.Single().HexText = "#AA1111";

        Assert.Equal("#AA1111", told);
        Assert.Equal("#AA1111", h.Saved().MobHpBarColor);
    }

    [Fact]
    public void The_loot_unlock_bar_names_the_mob() =>
        Assert.Equal("Loot unlocks: Lord Yelinak", MainViewModel.LootUnlockLabel("Lord Yelinak"));
}
