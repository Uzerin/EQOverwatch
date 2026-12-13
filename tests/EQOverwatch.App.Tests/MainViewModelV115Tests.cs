using EQOverwatch.Core.Discord;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void A_server_kill_message_no_longer_ticks_a_raid_boss_and_ticks_are_saved()
    {
        using var h = new Harness();
        h.Pipeline.LiveDps.OnNonCombatMessage("A treasure chest has been defeated by a group of hardy adventurers! Please join us in congratulating Tankard along with everyone else who participated in this achievement!");
        h.Vm.Refresh();
        Assert.False(h.Vm.IsRaidBoss("A treasure chest"));

        h.Vm.SetRaidBoss("Warlord Pebbletoe", true);
        h.Vm.SetRaidBoss("Warlord Pebbletoe", false);
        h.Vm.SetRaidBoss("Captain Fizzwick", true);
        var saved = h.Vm.BuildSettings();
        Assert.Equal(new[] { "Captain Fizzwick" }, saved.RaidBosses);
        Assert.Equal(new[] { "Warlord Pebbletoe" }, saved.RaidBossesUnticked);
    }

    [Fact]
    public void Each_webhook_has_its_own_key_and_share_automatically_starts_off()
    {
        using var h = new Harness();
        var saved = h.Vm.BuildSettings();
        Assert.True(RaidKey.IsValid(saved.DiscordKillsKey, HookKind.Kills));
        Assert.True(RaidKey.IsValid(saved.DiscordLootKey, HookKind.Loot));
        Assert.True(RaidKey.IsValid(saved.DiscordUnlootedKey, HookKind.Unlooted));
        Assert.False(saved.DiscordKillsAuto || saved.DiscordLootAuto || saved.DiscordUnlootedAuto);
    }
}
