using EQOverwatch.Core.Maps;

namespace EQOverwatch.Core.Discord;

/// <summary>Where a raid boss on the Raid Bosses list comes from.</summary>
public enum RaidBossSource
{
    /// <summary>On the app's list of Conqueror achievement bosses.</summary>
    BuiltIn,

    /// <summary>Added by hand in the Raid Bosses window (with a zone).</summary>
    Added,

    /// <summary>Ticked in the fight list, or by the server's kill announcement.</summary>
    Ticked,

    /// <summary>Ticked by enough other players on the shared raid boss list.</summary>
    Marked,
}

/// <summary>One boss on the Raid Bosses list.</summary>
public sealed record RaidBossEntry(string Name, string Zone, int Expansion, RaidBossSource Source, int Marks, int Kills);

/// <summary>Every raid boss the app knows, each with its zone (when known) and expansion (0 when unknown).</summary>
public static class RaidBossCatalog
{
    /// <summary>
    /// The list: built-in bosses, ones added by hand (<paramref name="added"/>: boss to zone), ones ticked, and ones at least
    /// <paramref name="markedAt"/> other players ticked (<paramref name="marks"/>: boss to that count) that weren't unticked here.
    /// Zones come from <paramref name="added"/>, else <paramref name="foughtIn"/> (where your fights were), else the shared list of
    /// built-in boss zones; the expansion from the
    /// built-in list, else the zone. <paramref name="kills"/> counts your kills of each.
    /// </summary>
    public static IReadOnlyList<RaidBossEntry> Build(
        IEnumerable<string> ticked,
        IReadOnlyDictionary<string, string> added,
        IEnumerable<string> unticked,
        IReadOnlyDictionary<string, int> marks,
        int markedAt,
        IReadOnlyDictionary<string, string> foughtIn,
        IReadOnlyDictionary<string, int> kills,
        ZoneDirectory zones)
    {
        var rows = new Dictionary<string, (string Name, RaidBossSource Source)>(StringComparer.OrdinalIgnoreCase);
        foreach ((string mob, _) in ConquerorBosses.All)
        {
            rows[mob] = (mob, RaidBossSource.BuiltIn);
        }

        foreach (string mob in added.Keys.Select(m => m.Trim()).Where(m => m.Length > 0))
        {
            rows.TryAdd(mob, (mob, RaidBossSource.Added));
        }

        foreach (string mob in ticked.Select(m => m.Trim()).Where(m => m.Length > 0))
        {
            rows.TryAdd(mob, (mob, RaidBossSource.Ticked));
        }

        var off = new HashSet<string>(unticked.Select(m => m.Trim()), StringComparer.OrdinalIgnoreCase);
        foreach ((string mob, int count) in marks)
        {
            if (count >= markedAt && mob.Trim().Length > 0 && !off.Contains(mob.Trim()))
            {
                rows.TryAdd(mob.Trim(), (mob.Trim(), RaidBossSource.Marked));
            }
        }

        return rows.Values
            .Select(r =>
            {
                string zone = added.TryGetValue(r.Name, out string? z) && z.Trim().Length > 0 ? z.Trim()
                    : foughtIn.TryGetValue(r.Name, out string? f) && f.Trim().Length > 0 ? f.Trim() : RaidBossZones.Of(r.Name);
                int expansion = ConquerorBosses.ExpansionOf(r.Name);
                if (expansion == 0 && zone.Length > 0 && zones.ByName(zone) is { Count: > 0 } found)
                {
                    expansion = found[0].Expansion; // the oldest zone of that name (a TLP raid zone, not its later remake)
                }

                return new RaidBossEntry(r.Name, zone, expansion, r.Source, marks.GetValueOrDefault(r.Name),
                    kills.GetValueOrDefault(r.Name));
            })
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The "Added by" text for a row.</summary>
    public static string SourceText(RaidBossEntry entry) => entry.Source switch
    {
        RaidBossSource.BuiltIn => "Built in",
        RaidBossSource.Added => "You",
        RaidBossSource.Ticked => "You (ticked)",
        _ => $"Marked by {entry.Marks} players",
    };
}
