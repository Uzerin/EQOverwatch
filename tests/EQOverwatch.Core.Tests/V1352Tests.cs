using System.Threading.Channels;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1352Tests
{
    [Theory]
    [InlineData("You slash a large rat for 12 points of damage.", true)]
    [InlineData("You try to slash a large rat, but miss!", true)]
    [InlineData("A large rat bites YOU for 3 points of damage.", true)]
    [InlineData("A large rat tries to bite YOU, but YOU dodge!", true)]
    [InlineData("Testwar`s warder bites a large rat for 9 points of damage.", true)]
    [InlineData("Othertank slashes a large rat for 12 points of damage.", false)]
    [InlineData("Testwarden slashes a large rat for 12 points of damage.", false)]
    [InlineData("A large rat has been slain by Othertank!", false)]
    [InlineData("You healed Othertank for 638 hit points by Complete Heal.", false)]
    [InlineData("You say, 'hello'", false)]
    public async Task Only_a_characters_own_hits_count_as_its_fight(string message, bool counts)
    {
        var activity = new CharacterActivityService();
        var lines = Channel.CreateUnbounded<LogEvent>();
        var at = new DateTime(2027, 1, 1, 20, 0, 0, DateTimeKind.Utc);
        lines.Writer.TryWrite(new LogEvent("Testwar", "[Fri Jan 01 12:00:00 2027] " + message, at, LogRoute.Dps, serverName: "vaniki"));
        lines.Writer.Complete();
        await LogEventProcessor.RunAsync(lines.Reader, null, new LiveCombatClock(), null, CancellationToken.None, activity);

        Assert.Equal(counts ? at : DateTime.MinValue, activity.LastOwnFight("testwar", "Vaniki"));
        Assert.Equal(DateTime.MinValue, activity.LastOwnFight("Testwar", "frostreaver"));
    }
}
