using System.Text.Json;
using System.Text.Json.Serialization;

namespace EQOverwatch.Core.Firsts;

/// <summary>A mob that is not a raid boss, or one that always is: everywhere (empty <see cref="Zone"/>) or only in one zone.</summary>
public sealed record RaidBossBlock(
    [property: JsonPropertyName("m")] string Mob,
    [property: JsonPropertyName("z")] string Zone);

/// <summary>
/// The service's list of mobs wrongly marked as raid bosses. A blocked mob can't be ticked, its shared marks don't count, and its kills
/// don't go to the Server Class Ranking, Server First or Raid Link. The list also names mobs that always are raid bosses (locked): nobody
/// can untick them. For a zone, an entry for that zone wins over one for every zone. A Fabled mob without entries of its own follows its
/// normal version. Apps read the list once a day.
/// </summary>
public sealed class RaidBossBlockList
{
    public static readonly RaidBossBlockList Empty = new(Array.Empty<RaidBossBlock>());

    /// <summary>By mob, then zone (empty: everywhere): true for blocked, false for locked.</summary>
    private readonly Dictionary<string, Dictionary<string, bool>> _entries = new(StringComparer.OrdinalIgnoreCase);

    public RaidBossBlockList(IEnumerable<RaidBossBlock> blocks, IEnumerable<RaidBossBlock>? locks = null)
    {
        Blocks = Clean(blocks);
        Locks = Clean(locks ?? Array.Empty<RaidBossBlock>());
        foreach (RaidBossBlock l in Locks)
        {
            Set(l, blocked: false);
        }

        foreach (RaidBossBlock b in Blocks)
        {
            Set(b, blocked: true);
        }
    }

    private void Set(RaidBossBlock entry, bool blocked)
    {
        if (!_entries.TryGetValue(entry.Mob, out Dictionary<string, bool>? zones))
        {
            _entries[entry.Mob] = zones = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }

        zones[entry.Zone] = blocked;
    }

    private static List<RaidBossBlock> Clean(IEnumerable<RaidBossBlock> entries) =>
        entries.Where(b => !string.IsNullOrWhiteSpace(b?.Mob))
            .Select(b => new RaidBossBlock(b.Mob.Trim(), (b.Zone ?? string.Empty).Trim()))
            .DistinctBy(b => (b.Mob.ToLowerInvariant(), b.Zone.ToLowerInvariant()))
            .OrderBy(b => b.Mob, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Zone, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<RaidBossBlock> Blocks { get; }

    /// <summary>The mobs that always are raid bosses, everywhere or in one zone.</summary>
    public IReadOnlyList<RaidBossBlock> Locks { get; }

    /// <summary>True when the mob is blocked in every zone.</summary>
    public bool Everywhere(string mob) => Find(mob, null) == true;

    /// <summary>True when the mob always is a raid boss, everywhere or in <paramref name="zone"/>.</summary>
    public bool IsLocked(string mob, string? zone) => Find(mob, zone) == false;

    /// <summary>True: blocked, false: locked, null: on neither list.</summary>
    private bool? Find(string mob, string? zone)
    {
        if (_entries.Count == 0)
        {
            return null;
        }

        string where = (zone ?? string.Empty).Trim();
        foreach (string name in RaidBossNames.Of(mob))
        {
            if (_entries.TryGetValue(name, out Dictionary<string, bool>? zones)
                && (zones.TryGetValue(where, out bool blocked) || zones.TryGetValue(string.Empty, out blocked)))
            {
                return blocked;
            }
        }

        return null;
    }

    /// <summary>True when the mob is blocked everywhere or in <paramref name="zone"/>.</summary>
    public bool IsBlocked(string mob, string? zone) => Find(mob, zone) == true;

    /// <summary>Reads { blocked: [{ m, z }], locked: [{ m, z }] }.</summary>
    public static RaidBossBlockList Parse(string json)
    {
        Answer? answer = JsonSerializer.Deserialize<Answer>(json);
        return new(answer?.Blocked ?? new List<RaidBossBlock>(), answer?.Locked);
    }

    /// <summary>"mob|zone" lines for the settings file.</summary>
    public List<string> ToSaved() => Blocks.Select(b => b.Mob + "|" + b.Zone).ToList();

    public List<string> LocksToSaved() => Locks.Select(b => b.Mob + "|" + b.Zone).ToList();

    public static RaidBossBlockList FromSaved(IEnumerable<string>? blocked, IEnumerable<string>? locked = null) => new(Read(blocked), Read(locked));

    private static IEnumerable<RaidBossBlock> Read(IEnumerable<string>? saved) =>
        (saved ?? Array.Empty<string>()).Select(s => s.Split('|', 2)).Where(p => p[0].Trim().Length > 0)
            .Select(p => new RaidBossBlock(p[0], p.Length > 1 ? p[1] : string.Empty));

    private sealed record Answer(
        [property: JsonPropertyName("blocked")] List<RaidBossBlock>? Blocked,
        [property: JsonPropertyName("locked")] List<RaidBossBlock>? Locked);
}
