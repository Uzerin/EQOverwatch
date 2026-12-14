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
        Assert.Equal(ConquerorZones.Rows.Count + 3, list.Count);
    }

    [Fact]
    public void A_built_in_boss_has_a_row_for_each_conqueror_zone_with_its_own_kills()
    {
        var kills = new Dictionary<string, int> { ["Vallon Zek"] = 4, ["Lady Vox"] = 2 };
        var byZone = new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["Vallon Zek"] = new Dictionary<string, int> { ["Drunder, Fortress of Zek"] = 2, ["The Prison of the Forsaken"] = 1, [""] = 1 },
            ["Saryrn"] = new Dictionary<string, int> { ["The Plane of Torment"] = 3 },
        };

        IReadOnlyList<RaidBossEntry> list = RaidBossCatalog.Build([], NoZones, [], NoCounts, 2, NoZones, kills, Zones, byZone);

        Assert.Equal(new[] { ("Drunder, Fortress of Zek", 5, 3), ("The Prison of the Forsaken", 5, 1) },
            list.Where(e => e.Name == "Vallon Zek").Select(e => (e.Zone, e.Expansion, e.Kills))); // unknown zone: the first row
        Assert.Equal(new[] { ("The Prison of the Forsaken", 0), ("Torment, the Plane of Pain", 3) },
            list.Where(e => e.Name == "Saryrn").Select(e => (e.Zone, e.Kills)));
        Assert.Equal(new[] { 1, 5, 23 }, list.Where(e => e.Name == "Cazic-Thule").Select(e => e.Expansion));
        Assert.Equal(("The Permafrost Caverns", 2), list.Where(e => e.Name == "Lady Vox").Select(e => (e.Zone, e.Kills)).Single());
        Assert.All(ConquerorBosses.All, b => Assert.Contains(ConquerorZones.Rows, r => r.Mob == b.Mob));
        Assert.All(ConquerorZones.Rows, r => Assert.True(r.Zone.Length > 0 && r.Expansion > 0));
    }
}
