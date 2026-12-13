using EQOverwatch.Core.Discord;
using EQOverwatch.Core.Maps;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class RaidBossCatalogTests
{
    private static readonly ZoneDirectory Zones = ZoneDirectory.Parse(new[]
    {
        "158^Vex Thal^0^0^4^4", "846^Vex Thal^30^90^29^29", "70^Grieg's End^0^0^4^4", "72^The Plane of Fear^25^0^1^1",
    });

    private static readonly Dictionary<string, string> NoZones = new();
    private static readonly Dictionary<string, int> NoCounts = new();

    [Fact]
    public void Built_in_bosses_know_their_expansion()
    {
        Assert.Equal(4, ConquerorBosses.ExpansionOf("Aten Ha Ra"));
        Assert.Equal(1, ConquerorBosses.ExpansionOf("lady vox"));
        Assert.Equal(0, ConquerorBosses.ExpansionOf("Lord Bob"));
        Assert.True(ConquerorBosses.Contains("Aten Ha Ra"));
        Assert.Equal(ConquerorBosses.Count, ConquerorBosses.All.Count());
    }

    [Fact]
    public void The_list_has_built_in_added_ticked_and_marked_bosses_with_zones_expansions_and_kills()
    {
        var added = new Dictionary<string, string> { ["Lord Grimwald"] = "Grieg's End" };
        var marks = new Dictionary<string, int> { ["Lord Mossback"] = 4, ["Lonely Mark"] = 1, ["Unticked Boss"] = 5 };
        var fought = new Dictionary<string, string> { ["Aten Ha Ra"] = "Vex Thal", ["Lord Bob"] = "Plane of Fear" };
        var kills = new Dictionary<string, int> { ["Aten Ha Ra"] = 1 };

        IReadOnlyList<RaidBossEntry> list = RaidBossCatalog.Build(new[] { "Lord Bob", "Aten Ha Ra" }, added, new[] { "Unticked Boss" }, marks, 2,
            fought, kills, Zones);

        RaidBossEntry aten = list.Single(e => e.Name == "Aten Ha Ra");
        Assert.Equal(("Vex Thal", 4, RaidBossSource.BuiltIn, 1), (aten.Zone, aten.Expansion, aten.Source, aten.Kills)); // ticked too: still built in
        RaidBossEntry grieg = list.Single(e => e.Name == "Lord Grimwald");
        Assert.Equal(("Grieg's End", 4, RaidBossSource.Added), (grieg.Zone, grieg.Expansion, grieg.Source));
        RaidBossEntry bob = list.Single(e => e.Name == "Lord Bob");
        Assert.Equal((1, RaidBossSource.Ticked), (bob.Expansion, bob.Source)); // "Plane of Fear" matches "The Plane of Fear"
        RaidBossEntry horror = list.Single(e => e.Name == "Lord Mossback");
        Assert.Equal((0, RaidBossSource.Marked, "Marked by 4 players"), (horror.Expansion, horror.Source, RaidBossCatalog.SourceText(horror)));
        Assert.DoesNotContain(list, e => e.Name == "Lonely Mark" || e.Name == "Unticked Boss");
        Assert.Equal(list.Select(e => e.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase), list.Select(e => e.Name));
        Assert.Equal(ConquerorBosses.Count + 3, list.Count);
    }

    [Fact]
    public void Built_in_bosses_you_never_fought_get_their_zone_from_the_shared_list()
    {
        var fought = new Dictionary<string, string> { ["Saryrn"] = "Plane of Time" };

        IReadOnlyList<RaidBossEntry> list = RaidBossCatalog.Build([], NoZones, [], NoCounts, 2, fought, NoCounts, Zones);

        Assert.Equal("The Deep", list.Single(e => e.Name == "Thought Horror Overfiend").Zone);
        Assert.Equal("Plane of Time", list.Single(e => e.Name == "Saryrn").Zone); // your own fight wins
        Assert.Equal(string.Empty, list.Single(e => e.Name == "Culthor the Gatekeeper").Zone); // nobody has seen it yet
        Assert.Equal("The Plane of Torment", RaidBossZones.Of("saryrn")); // not the later raid where every god shows up
        Assert.Equal("Drunder, Fortress of Zek", RaidBossZones.Of("Tallon Zek"));
        Assert.True(RaidBossZones.Count > 200);
    }
}
