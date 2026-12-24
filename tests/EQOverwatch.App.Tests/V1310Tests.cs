using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.31.0: the mob card shows a mob's type.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void The_mob_card_shows_the_type_and_only_listed_bosses_are_raid_bosses()
    {
        using var h = new Harness();
        var cards = new List<MobCardInfo>();
        h.Vm.MobCardReady += cards.Add;
        h.Pipeline.LiveDps.OnLogServer("Vaniki");
        h.Pipeline.LiveDps.OnLogOwner("Alba");
        string[] Con(string mob, string next)
        {
            cards.Clear();
            h.Pipeline.LiveDps.OnNonCombatMessage(mob + " scowls at you, ready to attack -- what would you like your tombstone to say? (Lvl: 66)");
            h.Pipeline.LiveDps.OnNonCombatMessage(next);
            return cards.Count == 0 ? Array.Empty<string>() : cards[^1].TagRows.Select(t => t.Text).ToArray();
        }

        const string Army = "This creature would take an army to defeat!";
        Assert.Empty(Con("A quiet gnome", "You cannot see your target."));
        Assert.Empty(cards); // a normal mob the app knows nothing about still shows no card
        Assert.Equal(new[] { "Weak" }, Con("A weary gnome", "This creature looks relatively weak."));
        Assert.Equal(new[] { "Rare" }, Con("Captain Brindle - a rare creature -", "You cannot see your target."));
        Assert.Equal("Captain Brindle · level 66", cards[^1].Heading);
        Assert.Equal(new[] { "Raid Mob", "Rare" }, Con("Old Brindle - a rare creature -", "This creature would take considerable effort to defeat!"));

        h.Vm.SetRaidBoss("Big Brindle", true); // a tick alone does not make the type
        Assert.Equal(new[] { "Raid Mob" }, Con("Big Brindle", Army));
        Assert.Equal(new[] { "Raid Boss" }, Con("Thall Va Kelun", Army));
    }
}
