using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>v1.16.2: the "Not from shared info" bar, held tables and the mob card's HP line.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Tabs_that_use_shared_info_warn_only_when_their_sharing_is_off()
    {
        using var h = new Harness();
        h.Vm.UseSharedDrops = true;
        Assert.False(h.Vm.NotSharedFor(MainViewModel.LootTab, MainViewModel.DropTableTab, 0, 0).Off);

        h.Vm.AnonymousSharing = false;
        Assert.True(h.Vm.NotSharedFor(MainViewModel.LootTab, MainViewModel.DropTableTab, 0, 0).Off);
        Assert.False(h.Vm.NotSharedFor(MainViewModel.LootTab, 0, 0, 0).Off); // the Loot Log has nothing shared
        Assert.True(h.Vm.NotSharedFor(MainViewModel.RaidTab, 0, MainViewModel.ClassRankingRaidTab, 0).Off);
        Assert.True(h.Vm.NotSharedFor(MainViewModel.ProgressTab, 0, 0, MainViewModel.LevelingProgressTab).Off);
        Assert.True(h.Vm.NotSharedFor(MainViewModel.ProgressTab, 0, 0, MainViewModel.ResourceHunterTab).Off);
        Assert.False(h.Vm.NotSharedFor(MainViewModel.EncounterDpsTab, 0, 0, 0).Off);
        Assert.Contains("only the drops your own logs saw", h.Vm.NotSharedFor(MainViewModel.LootTab, MainViewModel.DropTableTab, 0, 0).Text);
    }

    [Fact]
    public void The_prices_window_warns_when_shared_merchants_are_off()
    {
        using var h = new Harness();
        h.Vm.UseSharedMobStats = false;
        Assert.StartsWith("⚠ Not from shared info", h.Vm.ItemPricesText("Bat Wing"), StringComparison.Ordinal);
        h.Vm.UseSharedMobStats = true;
        Assert.StartsWith("Buy:", h.Vm.ItemPricesText("Bat Wing"), StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_are_not_held_without_a_history_load()
    {
        using var h = new Harness();
        Assert.False(h.Vm.HoldTables);
        Assert.False(h.Vm.ShowTablesHeld);
    }

    [Fact]
    public void Mob_card_hp_line_puts_hp_before_regen()
    {
        Assert.Equal("HP ~1.2M", MainViewModel.MobCardHpLine(1_234_567));
        Assert.Equal("HP ~93.6k · Regen ~2.3/s", MainViewModel.MobCardHpLine(93_600, new EQOverwatch.Core.History.MobRegen(2.3, 93_600, 3)));
        Assert.Equal("HP ~450", MainViewModel.MobCardHpLine(450, new EQOverwatch.Core.History.MobRegen(0, 450, 2, RegenKnown: false)));
    }
}
