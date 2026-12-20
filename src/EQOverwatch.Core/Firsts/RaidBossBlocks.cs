using System.Text.Json;
using System.Text.Json.Serialization;

namespace EQOverwatch.Core.Firsts;

/// <summary>A mob that is not a raid boss: everywhere (empty <see cref="Zone"/>) or only in one zone.</summary>
public sealed record RaidBossBlock(
    [property: JsonPropertyName("m")] string Mob,
    [property: JsonPropertyName("z")] string Zone);

/// <summary>
/// The service's list of mobs wrongly marked as raid bosses. A blocked mob can't be ticked, its shared marks don't count, and its kills
/// don't go to the Server Class Ranking, Server First or Raid Link. Apps read the list once a day.
/// </summary>
public sealed class RaidBossBlockList
{
    public static readonly RaidBossBlockList Empty = new(Array.Empty<RaidBossBlock>());

    private readonly HashSet<string> _everywhere = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Mob, string Zone)> _inZone = new();

    public RaidBossBlockList(IEnumerable<RaidBossBlock> blocks)
    {
        Blocks = blocks.Where(b => !string.IsNullOrWhiteSpace(b?.Mob))
            .Select(b => new RaidBossBlock(b.Mob.Trim(), (b.Zone ?? string.Empty).Trim()))
            .DistinctBy(b => (b.Mob.ToLowerInvariant(), b.Zone.ToLowerInvariant()))
            .OrderBy(b => b.Mob, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Zone, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (RaidBossBlock b in Blocks)
        {
            if (b.Zone.Length == 0)
            {
                _everywhere.Add(b.Mob);
            }
            else
            {
                _inZone.Add((b.Mob.ToLowerInvariant(), b.Zone.ToLowerInvariant()));
            }
        }
    }

    public IReadOnlyList<RaidBossBlock> Blocks { get; }

    /// <summary>True when the mob is blocked in every zone.</summary>
    public bool Everywhere(string mob) => _everywhere.Contains(mob.Trim());

    /// <summary>True when the mob is blocked everywhere or in <paramref name="zone"/>.</summary>
    public bool IsBlocked(string mob, string? zone) =>
        Everywhere(mob) || (!string.IsNullOrWhiteSpace(zone) && _inZone.Contains((mob.Trim().ToLowerInvariant(), zone.Trim().ToLowerInvariant())));

    /// <summary>Reads { blocked: [{ m, z }] }.</summary>
    public static RaidBossBlockList Parse(string json) =>
        new(JsonSerializer.Deserialize<Answer>(json)?.Blocked ?? new List<RaidBossBlock>());

    /// <summary>"mob|zone" lines for the settings file.</summary>
    public List<string> ToSaved() => Blocks.Select(b => b.Mob + "|" + b.Zone).ToList();

    public static RaidBossBlockList FromSaved(IEnumerable<string>? saved) =>
        new((saved ?? Array.Empty<string>()).Select(s => s.Split('|', 2)).Where(p => p[0].Trim().Length > 0)
            .Select(p => new RaidBossBlock(p[0], p.Length > 1 ? p[1] : string.Empty)));

    private sealed record Answer([property: JsonPropertyName("blocked")] List<RaidBossBlock>? Blocked);
}
