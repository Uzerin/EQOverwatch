using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Firsts;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.27.3: the service's list of mobs that aren't raid bosses.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Blocked_mobs_come_off_your_ticks_and_cannot_be_ticked_again()
    {
        using var h = new Harness();
        h.Vm.SetRaidBoss("Eashen of the Sky", true);
        h.Vm.SetRaidBoss("Lord Bob", true);
        Assert.True(h.Vm.IsRaidBoss("Eashen of the Sky"));

        h.Vm.SetRaidBossBlocks(RaidBossBlockList.Parse("{\"blocked\":[{\"m\":\"Eashen of the Sky\",\"z\":\"\"},{\"m\":\"Lord Bob\",\"z\":\"Somewhere Else\"}]}"));
        Assert.False(h.Vm.IsRaidBoss("Eashen of the Sky"));
        Assert.False(h.Vm.IsRankedBoss("Eashen of the Sky"));
        Assert.True(h.Vm.IsRaidBoss("Lord Bob")); // blocked in one zone only

        h.Vm.SetRaidBoss("Eashen of the Sky", true);
        Assert.False(h.Vm.IsRaidBoss("Eashen of the Sky"));
        Assert.Equal("Eashen of the Sky is not a raid boss.", h.Vm.RaidBossListStatus);
    }

    [Fact]
    public void Block_list_reads_zones_and_round_trips_through_settings()
    {
        RaidBossBlockList list = RaidBossBlockList.Parse("{\"blocked\":[{\"m\":\"A Mob\",\"z\":\"\"},{\"m\":\"B Mob\",\"z\":\"Zone One\"}]}");
        Assert.True(list.Everywhere("a mob"));
        Assert.True(list.IsBlocked("A Mob", "Anywhere"));
        Assert.False(list.Everywhere("B Mob"));
        Assert.True(list.IsBlocked("b mob", "zone one"));
        Assert.False(list.IsBlocked("B Mob", "Zone Two"));
        Assert.False(list.IsBlocked("B Mob", null));

        RaidBossBlockList back = RaidBossBlockList.FromSaved(list.ToSaved());
        Assert.Equal(list.Blocks, back.Blocks);
    }
}
