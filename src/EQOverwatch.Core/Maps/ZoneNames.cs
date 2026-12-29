using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Maps;

/// <summary>
/// A zone's usual name. A raid copy ("EQ Players Raid 5 - The Temple of Veeshan") is its zone, a guild's own hall is Guild Hall, and a few
/// names some game clients write differently get the usual one. The drops service has the same rules (zones.js).
/// </summary>
public static partial class ZoneNames
{
    [GeneratedRegex(@"^EQ Players Raid \d+ - (?=\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RaidCopy();

    [GeneratedRegex(@", \d+ Guild Way, .*Guild Hall$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GuildsOwnHall();

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["The Acrylia Cavernss"] = "Acrylia Caverns",
        ["The Plane of Health"] = "Plane of Health",
    };

    private static readonly HashSet<string> NonCombat = new(StringComparer.OrdinalIgnoreCase)
    {
        "Guild Hall", "Guild Lobby", "Plane of Knowledge", "Bazaar", "Nexus", "Plane of Tranquility",
    };

    // Mobs the game has in one zone only, for kills whose log missed the zone line when no other kill of the mob has a zone.
    private static readonly Dictionary<string, string> OnlyZone = new[]
    {
        ("The City of Guk", "a heart spider;a froglok gaz knight;a froglok gaz shaman;a froglok ton knight;a froglok ton shaman;a froglok vis shaman"),
        ("Lichen Creep", "a mephit keyholder;a mephit miner;a mephit minion;Immature Sporali"),
        ("Brell's Temple", "Arcane Visage of Brell Serilis;Armored Visage of Brell Serilis;Static Field;a fleshy creation;a glinting creation;"
            + "a metallic creation;a polished creation;a stalwart creation;an incendiary creation"),
        ("Netherbian Lair", "Legionnaire Anolami;Legionnaire Maxos"),
    }.SelectMany(z => z.Item2.Split(';').Select(mob => (Mob: mob, Zone: z.Item1))).ToDictionary(m => m.Mob, m => m.Zone, StringComparer.OrdinalIgnoreCase);

    /// <summary>The zone's usual name.</summary>
    public static string Clean(string zone)
    {
        string name = zone.Trim();
        if (name.StartsWith("EQ Players Raid ", StringComparison.OrdinalIgnoreCase))
        {
            name = RaidCopy().Replace(name, string.Empty);
        }

        if (name.EndsWith("Guild Hall", StringComparison.OrdinalIgnoreCase) && GuildsOwnHall().IsMatch(name))
        {
            return "Guild Hall";
        }

        return Aliases.GetValueOrDefault(name, name);
    }

    /// <summary>True for a zone nothing is fought in: a kill "there" means the log missed the zone line of where it really was.</summary>
    public static bool IsNonCombat(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone))
        {
            return false;
        }

        string name = Clean(zone);
        return NonCombat.Contains(name.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? name[4..].TrimStart() : name);
    }

    /// <summary>The zone a kill or drop counts in: empty (not known) for a zone nothing is fought in.</summary>
    public static string ForKill(string? zone) => zone is null || IsNonCombat(zone) ? string.Empty : Clean(zone);

    /// <summary>The zone of a mob that is in one zone only, or null.</summary>
    public static string? OnlyZoneOf(string mob) => OnlyZone.GetValueOrDefault(mob.Trim());
}
