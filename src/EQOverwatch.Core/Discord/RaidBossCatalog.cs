using EQOverwatch.Core.Maps;

namespace EQOverwatch.Core.Discord;

/// <summary>Where a raid boss on the Raid Bosses list comes from.</summary>
public enum RaidBossSource
{
    /// <summary>On the app's list of Conqueror achievement bosses.</summary>
    BuiltIn,

    /// <summary>Added by hand in the Raid Bosses window (with a zone).</summary>
    Added,

    /// <summary>Ticked in the fight list.</summary>
    Ticked,

    /// <summary>Ticked by enough other players on the shared raid boss list.</summary>
    Marked,

    /// <summary>On the service's list of mobs that always are raid bosses.</summary>
    Locked,
}

/// <summary>One boss on the Raid Bosses list.</summary>
public sealed record RaidBossEntry(string Name, string Zone, int Expansion, RaidBossSource Source, int Marks, int Kills);

/// <summary>Every raid boss the app knows, each with its zone (when known) and expansion (0 when unknown).</summary>
public static class RaidBossCatalog
{
    /// <summary>
    /// The list: built-in bosses (one row for each zone whose Conqueror achievement names them), ones added by hand
    /// (<paramref name="added"/>: boss to zone), ones ticked, and ones at least <paramref name="markedAt"/> other players ticked
    /// (<paramref name="marks"/>: boss to that count) that weren't unticked here. Built-in rows take their zone and expansion from the
    /// achievement; other rows take the zone from <paramref name="added"/>, else <paramref name="foughtIn"/> (where your fights were),
    /// and the expansion from the zone. <paramref name="kills"/> counts your kills of each boss; <paramref name="killsByZone"/>
    /// (boss to zone to kills) splits a built-in boss's kills between its zones (a kill in no listed zone counts on its oldest row).
    /// <paramref name="locked"/> (boss to its zone, or empty) are the mobs the service says always are raid bosses.
    /// </summary>
    public static IReadOnlyList<RaidBossEntry> Build(
        IEnumerable<string> ticked,
        IReadOnlyDictionary<string, string> added,
        IEnumerable<string> unticked,
        IReadOnlyDictionary<string, int> marks,
        int markedAt,
        IReadOnlyDictionary<string, string> foughtIn,
        IReadOnlyDictionary<string, int> kills,
        ZoneDirectory zones,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>? killsByZone = null,
        IReadOnlyDictionary<string, string>? locked = null)
    {
        var result = new List<RaidBossEntry>();
        var builtIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, (string Mob, string Zone, int Expansion)> boss in ConquerorZones.Rows.GroupBy(r => r.Mob, StringComparer.OrdinalIgnoreCase))
        {
            builtIn.Add(boss.Key);
            var rows = boss.OrderBy(r => r.Expansion).ToList();
            var counts = new int[rows.Count];
            if (rows.Count > 1 && killsByZone is not null && killsByZone.TryGetValue(boss.Key, out IReadOnlyDictionary<string, int>? byZone))
            {
                foreach ((string zone, int count) in byZone)
                {
                    counts[RowFor(zone, rows.Select(r => r.Zone).ToList())] += count;
                }
            }
            else
            {
                counts[0] = kills.GetValueOrDefault(boss.Key);
            }

            for (int i = 0; i < rows.Count; i++)
            {
                result.Add(new RaidBossEntry(rows[i].Mob, rows[i].Zone, rows[i].Expansion, RaidBossSource.BuiltIn,
                    marks.GetValueOrDefault(boss.Key), counts[i]));
            }
        }

        var others = new Dictionary<string, (string Name, RaidBossSource Source)>(StringComparer.OrdinalIgnoreCase);
        foreach (string mob in (locked?.Keys ?? []).Select(m => m.Trim()).Where(m => m.Length > 0 && !builtIn.Contains(m)))
        {
            others.TryAdd(mob, (mob, RaidBossSource.Locked));
        }

        foreach (string mob in added.Keys.Select(m => m.Trim()).Where(m => m.Length > 0 && !builtIn.Contains(m)))
        {
            others.TryAdd(mob, (mob, RaidBossSource.Added));
        }

        foreach (string mob in ticked.Select(m => m.Trim()).Where(m => m.Length > 0 && !builtIn.Contains(m)))
        {
            others.TryAdd(mob, (mob, RaidBossSource.Ticked));
        }

        var off = new HashSet<string>(unticked.Select(m => m.Trim()), StringComparer.OrdinalIgnoreCase);
        foreach ((string mob, int count) in marks)
        {
            string name = mob.Trim();
            if (count >= markedAt && name.Length > 0 && !off.Contains(name) && !builtIn.Contains(name))
            {
                others.TryAdd(name, (name, RaidBossSource.Marked));
            }
        }

        foreach ((string name, RaidBossSource source) in others.Values)
        {
            string zone = added.TryGetValue(name, out string? z) && z.Trim().Length > 0 ? z.Trim()
                : source == RaidBossSource.Locked && locked!.TryGetValue(name, out string? l) && l.Length > 0 ? l
                : foughtIn.TryGetValue(name, out string? f) ? f.Trim() : string.Empty;
            int expansion = zone.Length > 0 && zones.ByName(zone) is { Count: > 0 } found
                ? found[0].Expansion // the oldest zone of that name (a TLP raid zone, not its later remake)
                : 0;
            result.Add(new RaidBossEntry(name, zone, expansion, source, marks.GetValueOrDefault(name), kills.GetValueOrDefault(name)));
        }

        return result
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Expansion)
            .ThenBy(e => e.Zone, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Which of a boss's achievement zones a fight in <paramref name="zone"/> belongs to: the same name, else the one sharing the
    /// most words ("The Plane of Torment" is "Torment, the Plane of Pain"), else the first (oldest).
    /// </summary>
    public static int RowFor(string zone, IReadOnlyList<string> rowZones)
    {
        string wanted = zone.Trim();
        for (int i = 0; i < rowZones.Count; i++)
        {
            if (string.Equals(rowZones[i], wanted, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        HashSet<string> words = Words(wanted);
        int best = 0, bestShared = 0;
        for (int i = 0; i < rowZones.Count; i++)
        {
            int shared = Words(rowZones[i]).Count(words.Contains);
            if (shared > bestShared)
            {
                best = i;
                bestShared = shared;
            }
        }

        return best;
    }

    private static HashSet<string> Words(string zone) =>
        new(zone.Split([' ', ',', ':', '-', '\'', '`'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.ToLowerInvariant()).Where(w => w is not ("the" or "of")), StringComparer.Ordinal);

    /// <summary>The "Added by" text for a row.</summary>
    public static string SourceText(RaidBossEntry entry) => entry.Source switch
    {
        RaidBossSource.BuiltIn => "Built in",
        RaidBossSource.Added => "You",
        RaidBossSource.Ticked => "You (ticked)",
        RaidBossSource.Locked => "Always a raid boss",
        _ => $"Marked by {entry.Marks} players",
    };
}
