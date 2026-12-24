using EQOverwatch.Core.History;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.31.0: a /consider also says whether a mob is rare, a raid mob or weak.</summary>
public sealed class V1310Tests
{
    private const string Tombstone = "scowls at you, ready to attack -- what would you like your tombstone to say? (Lvl: 84)";

    [Fact]
    public void A_rare_mob_is_read_by_its_own_name()
    {
        Assert.True(ConLineParser.TryParse("Captain Brindle - a rare creature - " + Tombstone, out string mob, out int level, out bool rare));
        Assert.Equal(("Captain Brindle", 84, true), (mob, level, rare));
        Assert.True(ConLineParser.TryParse("An infected gnome - a rare creature - glares at you threateningly -- looks kind of dangerous. (Lvl: 60) (Encounter Lock: Alba)", out mob, out _, out rare));
        Assert.Equal(("an infected gnome", true), (mob, rare));
        Assert.True(ConLineParser.TryParse("A gnome " + Tombstone, out mob, out _, out rare));
        Assert.Equal(("a gnome", false), (mob, rare));
    }

    [Theory]
    [InlineData("This creature looks relatively weak.", MobTraits.Weak)]
    [InlineData("This creature would take considerable effort to defeat!", MobTraits.Raid)]
    [InlineData("This creature would take a small army to defeat!", MobTraits.Raid)]
    [InlineData("This creature would take a large force to defeat!", MobTraits.Raid)]
    [InlineData("This creature would take an army to defeat!", MobTraits.Raid)]
    [InlineData("You cannot see your target.", MobTraits.None)]
    [InlineData("Alba says, 'This creature would take an army to defeat!'", MobTraits.None)]
    public void The_line_after_a_con_tells_how_strong_the_mob_is(string line, MobTraits expected) => Assert.Equal(expected, ConLineParser.Strength(line));

    [Fact]
    public void The_type_goes_to_the_mob_the_same_log_conned_just_before()
    {
        var store = new MobLevelStore();
        var tracker = new LiveDpsTracker { MobLevelSeen = (m, l, z) => store.Observe(m, l, z), MobTraitsSeen = store.SetTraits };
        int cards = 0;
        tracker.MobConsidered += _ => cards++;
        void Line(string owner, string line)
        {
            tracker.OnLogOwner(owner);
            tracker.OnNonCombatMessage(line);
        }

        Line("Alba", "A gnome " + Tombstone);
        Line("Corwin", "Captain Brindle - a rare creature - " + Tombstone);
        Line("Alba", "This creature looks relatively weak.");
        Line("Corwin", "This creature would take considerable effort to defeat!");
        Assert.Equal(MobTraits.Weak, store.Find("a gnome")!.Traits);
        Assert.Equal(MobTraits.Rare | MobTraits.Raid, store.Find("Captain Brindle")!.Traits);
        Assert.Equal(4, cards); // each card again with its type

        Line("Alba", "A gnome " + Tombstone);
        Line("Alba", "This creature looks relatively weak.");
        Assert.Equal(5, cards); // nothing new the second time

        // The same names without the marks: a normal gnome, and a line that is not right after the /con doesn't count.
        Line("Alba", "A gnome " + Tombstone);
        Line("Alba", "You cannot see your target.");
        Line("Alba", "This creature would take an army to defeat!");
        Assert.Equal(MobTraits.None, store.Find("a gnome")!.Traits);
    }

    [Fact]
    public void Levels_saved_under_the_rare_name_move_to_the_mob_and_types_are_kept_by_zone()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqo-levels-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """
                {"Version":2,"ZonesRebuilt":true,"Levels":[{"Mob":"Captain Brindle - a rare creature -","Lowest":82,"Highest":84,"Zone":"Crushbone"},
                {"Mob":"Captain Brindle","Lowest":83,"Highest":85,"Zone":"Crushbone"},{"Mob":"a gnome","Lowest":5,"Highest":6,"Zone":"Crushbone"}]}
                """);
            var store = new MobLevelStore();
            store.SetStoragePath(path);
            Assert.DoesNotContain("rare creature", File.ReadAllText(path), StringComparison.Ordinal);
            Assert.True(store.Observe("Captain Brindle", 10, "Unrest"));
            Assert.True(store.SetTraits("Captain Brindle", "Unrest", MobTraits.Weak, MobTraits.Weak | MobTraits.Raid));

            var again = new MobLevelStore();
            again.SetStoragePath(path);
            Assert.True(again.ZonesRebuilt);
            Assert.Equal(new MobLevels("Captain Brindle", 82, 85, "Crushbone", MobTraits.Rare), again.Find("Captain Brindle", "Crushbone"));
            Assert.Equal(MobTraits.Weak, again.Find("Captain Brindle", "Unrest")!.Traits);
            Assert.Equal(3, again.All().Count);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
