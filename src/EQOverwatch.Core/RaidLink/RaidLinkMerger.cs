using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.RaidLink;

/// <summary>
/// One fight as the whole linked raid saw it. Each linked character's own row (damage, healing, damage taken) comes from that character's
/// own log. Anyone else gets the largest figures any log saw (logs only miss lines, they never add any). Every DPS is worked out over
/// one fight length shared by every app: from the earliest first hit any log saw to the end.
/// </summary>
public static class RaidLinkMerger
{
    public static EncounterSnapshot Merge(EncounterSnapshot local, IReadOnlyList<RaidLinkFight> reported)
    {
        ArgumentNullException.ThrowIfNull(local);
        if (reported is null || reported.Count == 0)
        {
            return local;
        }

        // Whose log each linked character's own figures come from.
        var own = new Dictionary<string, EncounterSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (RaidLinkFight copy in reported.OrderBy(r => r.App, StringComparer.Ordinal))
        {
            foreach (string character in copy.Characters)
            {
                own.TryAdd(character, copy.Fight);
            }
        }

        // Every view of the fight: the reports (this app's own report among them), and this PC's own copy when it sent none.
        List<EncounterSnapshot> views = reported.Select(r => r.Fight).ToList();
        views.Add(local);

        DateTime start = views.Min(v => v.StartTime);
        DateTime end = local.EndTime;
        double duration = Math.Max(0.0, (end - start).TotalSeconds);
        double seconds = Math.Max(1.0, duration);

        ParticipantSnapshot[] dealt = Pick(views, own, f => f.Participants, p => p.Name, p => p.TotalDamage);
        long total = dealt.Sum(p => p.TotalDamage);
        dealt = dealt
            .Select(p => p with
            {
                PercentOfGroupDamage = total > 0 ? 100.0 * p.TotalDamage / total : 0.0,
                ScaledDps = p.TotalDamage / seconds,
                Dps = Math.Max(p.Dps, p.TotalDamage / seconds),
            })
            .OrderByDescending(p => p.TotalDamage).ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToArray();

        DamageTakenSnapshot[] taken = Pick(views, own, f => f.TakenRows, t => t.Name, t => t.TotalDamage);
        long takenTotal = taken.Sum(t => t.TotalDamage);
        taken = taken.Select(t => t with { PercentOfTotal = takenTotal > 0 ? 100.0 * t.TotalDamage / takenTotal : 0.0 })
            .OrderByDescending(t => t.TotalDamage).ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();

        HealingSnapshot[] healing = Pick(views, own, f => f.HealingRows, h => h.Name, h => h.Effective)
            .Select(h => h with { Hps = h.Effective / seconds })
            .OrderByDescending(h => h.Effective).ThenBy(h => h.Name, StringComparer.Ordinal)
            .ToArray();

        var deaths = new List<DeathSnapshot>(local.DeathRows);
        foreach (DeathSnapshot death in reported.SelectMany(r => r.Fight.DeathRows))
        {
            if (!deaths.Any(d => d.Name == death.Name && Math.Abs((d.Time - death.Time).TotalSeconds) <= 5))
            {
                deaths.Add(death);
            }
        }

        deaths.Sort((a, b) => a.Time.CompareTo(b.Time));
        int reportedCount = reported.SelectMany(r => r.Characters).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int expected = Math.Max(reportedCount, reported.Max(r => r.Connected));
        string sources = string.Join(", ", own.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        return local with
        {
            StartTime = start,
            DurationSeconds = duration,
            TotalDamage = total,
            Participants = Array.AsReadOnly(dealt),
            DamageTaken = Array.AsReadOnly(taken),
            Healing = Array.AsReadOnly(healing),
            DeathLog = Array.AsReadOnly(deaths.ToArray()),
            Slows = new ValueList<CasterSlow>(views.SelectMany(v => v.Slows).GroupBy(s => s.Name, StringComparer.Ordinal)
                .Select(g => own.TryGetValue(g.Key, out EncounterSnapshot? source) && source.Slows.FirstOrDefault(s => s.Name == g.Key) is { } mine ? mine : g.MaxBy(s => s.Slow.Seconds)!)
                .OrderBy(s => s.Name, StringComparer.Ordinal).ToArray()),
            RaidLinkReported = reportedCount,
            RaidLinkExpected = expected,
            RaidLinkTip = $"Raid linked: {reportedCount} of {expected} reported. Fight length shared by every app ({Clock(duration)}). "
                + $"From their own logs: {sources}. Everyone else: the most any log saw.",
        };
    }

    private static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    /// <summary>One row per name: a linked character's from its own log, anyone else's the largest any view has.</summary>
    private static T[] Pick<T>(
        IReadOnlyList<EncounterSnapshot> views,
        IReadOnlyDictionary<string, EncounterSnapshot> own,
        Func<EncounterSnapshot, IEnumerable<T>> rows,
        Func<T, string> name,
        Func<T, long> size)
    {
        var picked = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (EncounterSnapshot view in views)
        {
            foreach (T row in rows(view))
            {
                string who = name(row);
                if (own.TryGetValue(who, out EncounterSnapshot? source) && !ReferenceEquals(source, view)
                    && rows(source).Any(r => name(r) == who))
                {
                    continue; // this character's own log has the row
                }

                if (own.TryGetValue(who, out source) && ReferenceEquals(source, view))
                {
                    picked[who] = row;
                    continue;
                }

                if (!picked.TryGetValue(who, out T? best) || size(row) > size(best))
                {
                    picked[who] = row;
                }
            }
        }

        return picked.Values.ToArray();
    }
}
