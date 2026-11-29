using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1_2_1Tests
{
    [Theory]
    [InlineData("1-1-1", "{N}-{N}-{N}", "3-3-3")]
    [InlineData("111", "{N}{N}{N}", "333")]
    [InlineData("CH 1", "CH {N}", "CH 3")]
    [InlineData("A-A-A", "{L}-{L}-{L}", "C-C-C")]
    [InlineData("AAA", "{L}{L}{L}", "CCC")]
    [InlineData("CH A", "CH {L}", "CH C")]
    public void The_first_clerics_call_gives_every_call(string first, string format, string third)
    {
        Assert.Equal(format, ChChainSettings.FormatFromFirstCall(first));
        Assert.Equal(third, ChChainSettings.TagFor(format, 3));
        Assert.Equal(first, ChChainSettings.FirstCall(format));
    }

    [Theory]
    [InlineData("")]
    [InlineData("CAST")]
    [InlineData("go go")]
    public void A_call_without_a_1_or_a_lone_A_is_refused(string first) => Assert.Null(ChChainSettings.FormatFromFirstCall(first));

    [Fact]
    public void Letter_calls_cue_their_position()
    {
        var settings = new ChChainSettings { PositionTagFormat = "{L}{L}{L}" };
        Assert.Equal(3, ChChainService.CuedPosition(settings, "[Sat Nov 28 20:00:00 2026] Brannoc tells the raid, 'CCC CAST NOW'"));
        Assert.Equal(2, ChChainService.CuedPosition(settings, "Brannoc tells the raid, 'bbb cast now!'"));
        Assert.Null(ChChainService.CuedPosition(settings, "Brannoc tells the raid, 'CCC is next'")); // no cue
        Assert.Null(ChChainService.CuedPosition(settings, "Brannoc tells the raid, 'ACCCB CAST NOW'")); // inside a word

        var numbers = new ChChainSettings { PositionTagFormat = "{N}{N}{N}" };
        Assert.Equal(3, ChChainService.CuedPosition(numbers, "Brannoc tells the raid, '333 CAST NOW'"));
        Assert.Null(ChChainService.CuedPosition(numbers, "Brannoc tells the raid, '3-3-3 CAST NOW'"));
    }
}

public class V1_2_2Tests
{
    [Fact]
    public void Calls_count_in_every_ticked_channel()
    {
        var settings = new ChChainSettings { PositionTagFormat = "{N}{N}{N}", Channels = new() { "raid", "auction", "chchain" } };
        Assert.Equal(3, ChChainService.CuedPosition(settings, "Brannoc auctions, '333 CAST NOW'"));
        Assert.Equal(3, ChChainService.CuedPosition(settings, "Brannoc tells the raid, '333 CAST NOW'"));
        Assert.Equal(2, ChChainService.CuedPosition(settings, "Brannoc tells chchain:3, '222 CAST NOW'"));
        Assert.Null(ChChainService.CuedPosition(settings, "Brannoc tells the guild, '333 CAST NOW'")); // not ticked
        Assert.Null(ChChainService.CuedPosition(settings, "Brannoc says out of character, '333 CAST NOW'"));

        var ooc = new ChChainSettings { PositionTagFormat = "{N}{N}{N}", Channels = new() { "ooc", "say" } };
        Assert.Equal(1, ChChainService.CuedPosition(ooc, "Brannoc says out of character, '111 CAST NOW'"));
        Assert.Equal(1, ChChainService.CuedPosition(ooc, "Brannoc says, '111 CAST NOW'"));
    }

    [Fact]
    public void Joined_channels_are_read_from_the_channels_line()
    {
        Assert.Equal(new[] { "newplayers", "general", "warrior", "chchain" },
            ChChainSettings.ChannelsInListLine("Channels: 1=NewPlayers9(233), 2=general9(295), 3=Warrior(203), 4=chchain(12)"));
        var book = new ChatChannelBook();
        book.OnLine("Ream", "Channels: 1=chchain(12)", DateTime.UtcNow);
        Assert.Equal(new[] { "chchain" }, book.Known);
        Assert.Equal(new List<string> { "raid" }, new ChChainSettings { Channels = new() }.Sanitized().Channels);
    }
}
