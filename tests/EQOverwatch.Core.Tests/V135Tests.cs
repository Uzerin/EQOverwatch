using EQOverwatch.Core.Roster;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V135Tests
{
    [Fact]
    public void A_player_tip_shows_level_class_and_guild_from_who()
    {
        var roster = new PlayerRoster();
        var guilds = new GuildBook();
        roster.LearnFromDump(new[] { ("Quillwick", "Magician", 65) }, "frostreaver");
        guilds.OnLine("Me", "frostreaver", "[65 Arch Convoker (Magician)] Quillwick (Gnome) <Quiet Lantern> ZONE: potranquility", DateTime.UtcNow);

        Assert.Equal("Quillwick · 65 Magician · <Quiet Lantern>", PlayerTip.Text(roster, guilds, "Quillwick"));
        Assert.Equal("Quillwick · 65 Magician · <Quiet Lantern>", PlayerTip.Text(roster, guilds, "Quillwick (pets)"));
        Assert.Null(PlayerTip.Text(roster, guilds, "Brannoc"));
        Assert.Null(PlayerTip.Text(roster, guilds, "a sarnak overseer"));
        Assert.Null(PlayerTip.Text(roster, guilds, null));
    }
}
