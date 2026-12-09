using EQOverwatch.Core.Discord;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class ConquerorBossTests
{
    [Theory]
    [InlineData("Lord Nagafen")]
    [InlineData("Culthor the Gatekeeper")]
    [InlineData("vulak`aerr")]
    [InlineData(" Phara Dar ")]
    public void Conqueror_mobs_are_known(string mob) => Assert.True(ConquerorBosses.Contains(mob));

    [Theory]
    [InlineData("Complete Phase 1")]
    [InlineData("Fishlord Summoning Event")]
    [InlineData("Trydan Faye's Trial")]
    [InlineData("a lava duct crawler")]
    [InlineData("")]
    public void Non_mob_entries_and_other_mobs_are_not(string mob) => Assert.False(ConquerorBosses.Contains(mob));

    [Fact]
    public void Older_announcements_with_the_systemwide_prefix_give_the_plain_name()
    {
        Assert.True(RaidBossAnnouncementParser.TryParse(
            "<SYSTEMWIDE_MESSAGE>: Warlord Pebbletoe has been defeated by a group of hardy adventurers! Please join us in congratulating Tankard along with everyone else who participated in this achievement!",
            out string boss));
        Assert.Equal("Warlord Pebbletoe", boss);
    }
}
