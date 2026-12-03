using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class BystanderTickTests
{
    private static readonly DateTime T0 = new(2026, 12, 2, 16, 23, 0);

    private static CombatEvent Parse(string message)
    {
        Assert.True(CombatLineParser.TryParse("[Wed Dec 02 16:23:05 2026] " + message, T0, "Brisa", out CombatEvent e));
        return e;
    }

    [Fact]
    public void A_bystanders_disease_ticking_nearby_is_not_a_fight()
    {
        var clock = new LiveCombatClock();
        clock.OnLogOwner("Brisa");
        clock.OnCombatEvent(Parse("Veesh has taken 1 damage by Rabies."));
        Assert.False(clock.InCombat(TimeSpan.FromSeconds(15)));

        clock.OnCombatEvent(Parse("You hit a giant rat for 12 points of damage."));
        Assert.True(clock.InCombat(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void A_tick_on_yourself_or_a_named_caster_still_counts()
    {
        Assert.True(CombatLineParser.IsBystanderTick(Parse("Veesh has taken 1 damage by Rabies."), "Brisa"));
        Assert.False(CombatLineParser.IsBystanderTick(Parse("Veesh has taken 1 damage by Rabies."), "Veesh")); // Veesh's own log
        Assert.False(CombatLineParser.IsBystanderTick(Parse("A giant rat has taken 30 damage from your Envenomed Bolt."), "Brisa"));
    }
}
