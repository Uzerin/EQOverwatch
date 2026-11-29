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
