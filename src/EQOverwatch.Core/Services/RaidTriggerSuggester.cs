using EQOverwatch.Core.Models;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.Core.Services;

/// <summary>A raid trigger worth adding: a boss spell cast again and again at nearly the same interval.</summary>
/// <param name="RecastSeconds">The usual time between casts.</param>
/// <param name="Casts">Casts seen across all the fights.</param>
/// <param name="Fights">Fights the spell was seen in.</param>
/// <param name="Steadiness">Share of the gaps that were close to the usual one (0 to 1).</param>
/// <param name="Yours">True when your own fights show the steady interval.</param>
/// <param name="SharedBy">How many players' shared fights show it (0 when none).</param>
public sealed record RaidTriggerSuggestion(
    string MobName, string SpellName, string MatchText, int RecastSeconds, int Casts, int Fights, double Steadiness,
    bool Yours = true, int SharedBy = 0);

/// <summary>One boss spell's gaps between casts (seconds) across your fights, with its casts and fights.</summary>
public sealed record SpellGaps(string Spell, IReadOnlyList<double> Gaps, int Casts, int Fights);

/// <summary>A boss spell other players' fights show at a steady interval (from the shared boss timers).</summary>
public sealed record SharedBossTimer(string Mob, string Spell, int RecastSeconds, int Casts, int Fights, int Players);

/// <summary>
/// Looks through the fights against one boss for spells that come back on a regular interval. A spell qualifies with at least
/// three gaps between casts, and at least 70% of its gaps within 15% (and never less than 2 seconds) of the median gap.
/// </summary>
public static class RaidTriggerSuggester
{
    public const int MinimumGaps = 3;
    public const double MinimumSteadiness = 0.7;
    private const double MinimumGapSeconds = 3.0;

    public static IReadOnlyList<RaidTriggerSuggestion> Suggest(string mobName, IEnumerable<EncounterSnapshot> encounters) =>
        Suggest(mobName, encounters, Array.Empty<SharedBossTimer>());

    /// <summary>
    /// Your fights' steady spells and the shared ones for the same boss: your recast wins when both have the spell, and casts and fights
    /// are added together.
    /// </summary>
    public static IReadOnlyList<RaidTriggerSuggestion> Suggest(string mobName, IEnumerable<EncounterSnapshot> encounters, IEnumerable<SharedBossTimer> shared)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        ArgumentNullException.ThrowIfNull(shared);
        if (string.IsNullOrWhiteSpace(mobName))
        {
            return Array.Empty<RaidTriggerSuggestion>();
        }

        string mob = mobName.Trim();
        var bySpell = new Dictionary<string, RaidTriggerSuggestion>(StringComparer.OrdinalIgnoreCase);
        foreach (SpellGaps gaps in Gather(mob, encounters).Values)
        {
            if (Evaluate(mob, gaps) is { } mine)
            {
                bySpell[mine.SpellName] = mine;
            }
        }

        foreach (SharedBossTimer timer in shared.Where(t => t.Mob.Equals(mob, StringComparison.OrdinalIgnoreCase)))
        {
            bySpell[timer.Spell] = bySpell.TryGetValue(timer.Spell, out RaidTriggerSuggestion? mine)
                ? mine with { Casts = mine.Casts + timer.Casts, Fights = mine.Fights + timer.Fights, SharedBy = timer.Players }
                : new RaidTriggerSuggestion(mob, timer.Spell, RaidBossTimerRule.CastingText(timer.Spell), timer.RecastSeconds,
                    timer.Casts, timer.Fights, 1.0, Yours: false, SharedBy: timer.Players);
        }

        return bySpell.Values.OrderByDescending(s => s.Casts).ThenBy(s => s.SpellName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Each spell <paramref name="mobName"/> cast in your fights, with the gaps of at least 3 seconds between its casts.</summary>
    public static IReadOnlyDictionary<string, SpellGaps> Gather(string mobName, IEnumerable<EncounterSnapshot> encounters)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var result = new Dictionary<string, SpellGaps>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(mobName))
        {
            return result;
        }

        List<EncounterSnapshot> fights = encounters
            .Where(e => e.TargetName.Equals(mobName.Trim(), StringComparison.OrdinalIgnoreCase) && e.CastRows.Count > 0)
            .ToList();

        var gapsBySpell = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        var castsBySpell = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var fightsBySpell = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (EncounterSnapshot fight in fights)
        {
            foreach (IGrouping<string, BossCastSnapshot> spell in fight.CastRows.OrderBy(c => c.Time).GroupBy(c => c.Spell, StringComparer.OrdinalIgnoreCase))
            {
                BossCastSnapshot[] casts = spell.ToArray();
                castsBySpell[spell.Key] = castsBySpell.GetValueOrDefault(spell.Key) + casts.Length;
                fightsBySpell[spell.Key] = fightsBySpell.GetValueOrDefault(spell.Key) + 1;

                if (!gapsBySpell.TryGetValue(spell.Key, out List<double>? gaps))
                {
                    gapsBySpell[spell.Key] = gaps = new List<double>();
                }

                for (int i = 1; i < casts.Length; i++)
                {
                    double gap = (casts[i].Time - casts[i - 1].Time).TotalSeconds;
                    if (gap >= MinimumGapSeconds)
                    {
                        gaps.Add(gap);
                    }
                }
            }
        }

        foreach (KeyValuePair<string, List<double>> pair in gapsBySpell)
        {
            result[pair.Key] = new SpellGaps(pair.Key, pair.Value, castsBySpell[pair.Key], fightsBySpell[pair.Key]);
        }

        return result;
    }

    /// <summary>The suggestion for one spell's gaps, or null when it doesn't come back steadily.</summary>
    public static RaidTriggerSuggestion? Evaluate(string mobName, SpellGaps spell)
    {
        ArgumentNullException.ThrowIfNull(spell);
        if (spell.Gaps.Count < MinimumGaps)
        {
            return null;
        }

        double median = Median(spell.Gaps);
        double tolerance = Math.Max(2.0, median * 0.15);
        double steadiness = spell.Gaps.Count(g => Math.Abs(g - median) <= tolerance) / (double)spell.Gaps.Count;
        if (steadiness < MinimumSteadiness)
        {
            return null;
        }

        return new RaidTriggerSuggestion(
            mobName.Trim(), spell.Spell, RaidBossTimerRule.CastingText(spell.Spell), (int)Math.Round(median), spell.Casts, spell.Fights, steadiness);
    }

    private static double Median(IReadOnlyList<double> values)
    {
        double[] sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
