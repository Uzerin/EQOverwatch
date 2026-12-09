using EQOverwatch.Core.Discord;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Conqueror_achievement_mobs_are_raid_bosses_that_cannot_be_unticked()
    {
        using var h = new Harness();
        Assert.True(h.Vm.IsRaidBoss("Lord Nagafen"));
        Assert.True(h.Vm.IsRaidBoss("a dracoliche"));

        h.Vm.SetRaidBoss("Lord Nagafen", false);
        Assert.True(h.Vm.IsRaidBoss("Lord Nagafen"));
        Assert.DoesNotContain("Lord Nagafen", h.Vm.BuildSettings().RaidBossesUnticked);
    }

    [Fact]
    public void Saved_names_lose_the_systemwide_prefix_and_old_unticks_of_conqueror_mobs_are_dropped()
    {
        using var h = new Harness((s, _) =>
        {
            s.RaidBosses = new List<string> { "<SYSTEMWIDE_MESSAGE>: Warlord Pebbletoe", "Warlord Pebbletoe" };
            s.RaidBossesUnticked = new List<string> { "Lord Nagafen", "<SYSTEMWIDE_MESSAGE>: Captain Fizzwick" };
        });

        Assert.True(h.Vm.IsRaidBoss("Warlord Pebbletoe"));
        Assert.True(h.Vm.IsRaidBoss("Lord Nagafen"));
        var saved = h.Vm.BuildSettings();
        Assert.Equal(new[] { "Warlord Pebbletoe" }, saved.RaidBosses);
        Assert.Equal(new[] { "Captain Fizzwick" }, saved.RaidBossesUnticked);
    }
}
