using System.Text.Json.Serialization;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Spells;

/// <summary>Where a spell scroll was seen: it dropped, a merchant sold it, or a Research combine made it (or was tried).</summary>
public enum SpellSource
{
    Drop = 0,
    Merchant = 1,
    Research = 2,
    Quest = 3,
}

/// <summary>A spell scroll ("Spell: Gate") seen on a server at a time (UTC).</summary>
public sealed record SpellSighting(string Server, string Item, SpellSource Source, DateTime Utc);

/// <summary>Everyone's earliest expansion (1 = Classic) a spell was seen in on any TLP server, for one source.</summary>
public sealed record SharedSpellEra(
    [property: JsonPropertyName("i")] string Item,
    [property: JsonPropertyName("k")] int Kind,
    [property: JsonPropertyName("x")] int Expansion);

/// <summary>
/// Whether a missing spell can be had on a server now: seen on that server (any source, any time), or seen on some TLP server while it
/// was in an expansion the server has reached. <see cref="Since"/> is the earliest expansion known; <see cref="Sources"/> each source
/// with its earliest expansion (null: only seen on servers that are not TLPs).
/// </summary>
public sealed record SpellAvailability(bool Available, bool SeenHere, int? Since, IReadOnlyList<(SpellSource Source, int? Expansion)> Sources)
{
    /// <summary>The expansion the built-in starting list gives (null: not on it).</summary>
    public int? Listed { get; init; }

    public static SpellAvailability Unknown { get; } = new(false, false, null, Array.Empty<(SpellSource, int?)>());

    /// <summary>"Merchant, Research": the sources available now (every source when none is dated).</summary>
    public string SourceText(int? current) =>
        string.Join(", ", Sources.Where(s => SeenHere || current is null || s.Expansion is null || s.Expansion <= current).Select(s => s.Source.ToString()).Distinct());

    /// <summary>"Research: Velious · Merchant: Luclin".</summary>
    public string Tip => string.Join(" · ", (Listed is { } l ? new[] { "Starting data: " + Maps.ZoneDirectory.ExpansionName(l) } : Array.Empty<string>())
        .Concat(Sources.OrderBy(s => s.Expansion ?? int.MaxValue)
            .Select(s => s.Source + ": " + (s.Expansion is { } x ? Maps.ZoneDirectory.ExpansionName(x) : "not on a TLP"))));
}

/// <summary>Spell scroll sightings stamped with the expansion their TLP server was in at the time.</summary>
public static class SpellEras
{
    /// <summary>"gate": a spell's key from its scroll ("Spell: Gate", "Song: Selo's Accelerando") or its name.</summary>
    public static string Key(string itemOrName)
    {
        string s = itemOrName.Trim();
        foreach (string prefix in new[] { "Spell: ", "Song: " })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                s = s[prefix.Length..];
                break;
            }
        }

        return s.Trim().ToLowerInvariant();
    }

    /// <summary>True for a spell or song scroll.</summary>
    public static bool IsScroll(string item) =>
        item.StartsWith("Spell: ", StringComparison.OrdinalIgnoreCase) || item.StartsWith("Song: ", StringComparison.OrdinalIgnoreCase);

    /// <summary>The newest expansion open on a TLP server at a time (UTC), or null for a server that is not a TLP.</summary>
    public static int? ExpansionAt(string server, DateTime utc) =>
        TlpServers.Find(server) is { } tlp && tlp.OpenExpansions(TlpServers.Today(utc)) is { Count: > 0 } open ? open.Max() : null;

    /// <summary>This install's earliest expansion per spell and source on <paramref name="server"/>, to share (TLP servers only).</summary>
    public static IReadOnlyList<SharedSpellEra> ForUpload(IEnumerable<SpellSighting> sightings, string server) =>
        sightings.Where(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
            .Select(s => (s.Item, s.Source, Era: ExpansionAt(server, s.Utc)))
            .Where(s => s.Era is not null)
            .GroupBy(s => (Key(s.Item), s.Source))
            .Select(g => new SharedSpellEra(g.First().Item.Trim(), (int)g.Key.Source, g.Min(s => s.Era!.Value)))
            .ToList();

    /// <summary>
    /// Each spell's availability on <paramref name="server"/> at <paramref name="nowUtc"/>, from this install's sightings (any server)
    /// and everyone's shared eras, starting from the built-in list (<paramref name="seed"/>; null: <see cref="SpellListSeed.All"/>), whose
    /// expansion a sighting in an earlier one beats. A server that is not a TLP has every expansion, so everything known is available there.
    /// </summary>
    public static IReadOnlyDictionary<string, SpellAvailability> Build(IEnumerable<SpellSighting> sightings, IEnumerable<SharedSpellEra> shared,
        string server, DateTime nowUtc, IReadOnlyDictionary<string, SeedSpell>? seed = null)
    {
        int? current = ExpansionAt(server, nowUtc);
        var eras = new Dictionary<string, Dictionary<SpellSource, int?>>(StringComparer.Ordinal);
        var here = new HashSet<string>(StringComparer.Ordinal);
        void Add(string key, SpellSource source, int? era)
        {
            if (!eras.TryGetValue(key, out Dictionary<SpellSource, int?>? bySource))
            {
                eras[key] = bySource = new Dictionary<SpellSource, int?>();
            }

            if (!bySource.TryGetValue(source, out int? had) || Earlier(era, had))
            {
                bySource[source] = era;
            }
        }

        foreach (SpellSighting s in sightings)
        {
            string key = Key(s.Item);
            Add(key, s.Source, ExpansionAt(s.Server, s.Utc));
            if (s.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
            {
                here.Add(key);
            }
        }

        foreach (SharedSpellEra e in shared)
        {
            if (Enum.IsDefined(typeof(SpellSource), e.Kind) && e.Expansion >= 1)
            {
                Add(Key(e.Item), (SpellSource)e.Kind, e.Expansion);
            }
        }

        var listed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string key, SeedSpell spell) in seed ?? SpellListSeed.All)
        {
            listed[key] = spell.Expansion;
            if (!eras.ContainsKey(key))
            {
                eras[key] = new Dictionary<SpellSource, int?>();
            }

            foreach (int kind in spell.Sources ?? Array.Empty<int>())
            {
                if (Enum.IsDefined(typeof(SpellSource), kind))
                {
                    Add(key, (SpellSource)kind, spell.Expansion);
                }
            }
        }

        var result = new Dictionary<string, SpellAvailability>(StringComparer.Ordinal);
        foreach ((string key, Dictionary<SpellSource, int?> bySource) in eras)
        {
            int? since = bySource.Values.Where(x => x is not null).Select(x => x!.Value)
                .Concat(listed.TryGetValue(key, out int l) ? new[] { l } : Array.Empty<int>()).DefaultIfEmpty(0).Min() is int m and > 0 ? m : null;
            bool seenHere = here.Contains(key);
            bool available = seenHere || current is null || (since is { } x && x <= current);
            result[key] = new SpellAvailability(available, seenHere, since,
                bySource.OrderBy(p => p.Value ?? int.MaxValue).Select(p => (p.Key, p.Value)).ToList())
            {
                Listed = listed.TryGetValue(key, out int li) ? li : null,
            };
        }

        return result;
    }

    // A dated sighting beats an undated one; the earlier expansion beats a later one.
    private static bool Earlier(int? era, int? had) => era is { } e && (had is not { } h || e < h);
}
