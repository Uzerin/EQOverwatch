using EQOverwatch.Core.Firsts;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.29.3: mobs the service locks as raid bosses, and Fabled versions of raid bosses.</summary>
public partial class MainViewModelTests
{
    private static RaidBossBlockList Lists(string blocked, string locked) =>
        RaidBossBlockList.Parse($"{{\"blocked\":[{blocked}],\"locked\":[{locked}]}}");

    [Fact]
    public void Locked_mobs_are_raid_bosses_that_cannot_be_unticked()
    {
        using var h = new Harness();
        Assert.False(h.Vm.IsRaidBoss("*Sister of the Spire"));
        h.Vm.SetRaidBossBlocks(Lists("", "{\"m\":\"*Sister of the Spire\",\"z\":\"\"},{\"m\":\"Lord Bob\",\"z\":\"Zone One\"}"));
        Assert.True(h.Vm.IsRaidBoss("*sister of the spire"));
        h.Vm.SetRaidBoss("*Sister of the Spire", false);
        Assert.True(h.Vm.IsRankedBoss("*Sister of the Spire"));
        Assert.True(h.Vm.IsRaidBoss("Lord Bob", "Zone One"));
        Assert.False(h.Vm.IsRaidBoss("Lord Bob", "Zone Two"));

        h.Vm.SetRaidBossBlocks(RaidBossBlockList.Empty);
        Assert.False(h.Vm.IsRaidBoss("*Sister of the Spire"));
    }

    [Theory]
    [InlineData("The Fabled Trakanon")]
    [InlineData("The Fabled Avatar of War")]
    [InlineData("The Fabled Fennin Ro, The Tyrant of Fire")]
    [InlineData("The Fabled Warlord, Rallos Zek")]
    [InlineData("The Fabled Dracoliche")]
    public void Fabled_versions_of_built_in_bosses_are_raid_bosses(string mob)
    {
        using var h = new Harness();
        Assert.True(h.Vm.IsRaidBoss(mob));
        Assert.True(h.Vm.AlwaysRaidBoss(mob));
    }

    [Fact]
    public void Fabled_versions_follow_ticks_locks_and_blocks_of_the_normal_mob()
    {
        using var h = new Harness();
        Assert.False(h.Vm.IsRaidBoss("The Fabled Lord Bob"));
        h.Vm.SetRaidBoss("Lord Bob", true);
        Assert.True(h.Vm.IsRaidBoss("The Fabled Lord Bob"));
        h.Vm.SetRaidBoss("The Fabled Lord Bob", false);
        Assert.False(h.Vm.IsRaidBoss("The Fabled Lord Bob"));
        Assert.True(h.Vm.IsRaidBoss("Lord Bob"));

        h.Vm.SetRaidBossBlocks(Lists("{\"m\":\"Trakanon\",\"z\":\"\"}", "{\"m\":\"Lord Bob\",\"z\":\"\"}"));
        Assert.False(h.Vm.IsRaidBoss("The Fabled Trakanon"));
        Assert.True(h.Vm.IsRaidBoss("The Fabled Lord Bob"));
    }

    [Fact]
    public void An_entry_for_a_zone_wins_over_one_for_every_zone()
    {
        RaidBossBlockList list = Lists("{\"m\":\"A\",\"z\":\"\"},{\"m\":\"B\",\"z\":\"Two\"}", "{\"m\":\"A\",\"z\":\"One\"},{\"m\":\"B\",\"z\":\"\"}");
        Assert.True(list.IsLocked("a", "one"));
        Assert.False(list.IsBlocked("A", "One"));
        Assert.True(list.IsBlocked("A", "Two"));
        Assert.True(list.Everywhere("A"));
        Assert.True(list.IsBlocked("B", "Two"));
        Assert.True(list.IsLocked("B", "One"));
        RaidBossBlockList back = RaidBossBlockList.FromSaved(list.ToSaved(), list.LocksToSaved());
        Assert.Equal(list.Blocks, back.Blocks);
        Assert.Equal(list.Locks, back.Locks);
    }
}
