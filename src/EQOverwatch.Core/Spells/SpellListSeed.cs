using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EQOverwatch.Core.Spells;

/// <summary>
/// One spell of the built-in starting list: its name, the expansion (1 = Classic) it came out in, where it comes from, and the
/// merchants ("Name/Zone") known to sell it. Sightings in an earlier expansion win over it.
/// </summary>
public sealed record SeedSpell(
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("x")] int Expansion,
    [property: JsonPropertyName("s")] int[]? Sources,
    [property: JsonPropertyName("v")] string[]? Vendors);

/// <summary>The built-in starting data for spell locations (about 1,700 spells up to level 65), read once.</summary>
public static class SpellListSeed
{
    /// <summary>Merchants in this zone only appear once The Planes of Power is out.</summary>
    private const string PlaneOfKnowledge = "Plane of Knowledge";

    private static readonly Lazy<IReadOnlyDictionary<string, SeedSpell>> Spells = new(Load);

    /// <summary>Every spell of the list by its key (<see cref="SpellEras.Key"/>).</summary>
    public static IReadOnlyDictionary<string, SeedSpell> All => Spells.Value;

    /// <summary>The list's merchants for a spell that a server at <paramref name="expansion"/> can have (null: every merchant).</summary>
    public static IReadOnlyList<string> VendorsFor(string itemOrName, int? expansion)
    {
        if (!All.TryGetValue(SpellEras.Key(itemOrName), out SeedSpell? spell) || spell.Vendors is not { Length: > 0 } vendors
            || (expansion is { } now && spell.Expansion > now))
        {
            return Array.Empty<string>();
        }

        return vendors.Where(v => expansion is null || expansion >= 5 || !v.Contains(PlaneOfKnowledge, StringComparison.OrdinalIgnoreCase))
            .Select(v => v.Replace("/", " / ", StringComparison.Ordinal)).ToList();
    }

    private static IReadOnlyDictionary<string, SeedSpell> Load()
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("EQOverwatch.Core.Spells.SpellListSeed.json");
        var result = new Dictionary<string, SeedSpell>(StringComparer.Ordinal);
        if (stream is null)
        {
            return result;
        }

        foreach (SeedSpell spell in JsonSerializer.Deserialize<List<SeedSpell>>(stream) ?? new List<SeedSpell>())
        {
            if (spell.Expansion >= 1 && !string.IsNullOrWhiteSpace(spell.Name))
            {
                result.TryAdd(SpellEras.Key(spell.Name), spell);
            }
        }

        return result;
    }
}
