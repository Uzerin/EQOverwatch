namespace EQOverwatch.Core.Models;

/// <summary>Moves a pet's own row in a finished fight under its owner, for a pet identified after the fight.</summary>
public static class PetMerge
{
    /// <summary>A pet found before its owner was known counts in fights that started at most this long before it was identified.</summary>
    public static readonly TimeSpan BeforeIdentified = TimeSpan.FromHours(12);

    /// <summary>
    /// False for a charmed mob ("a Drakkel dire wolf"): other fights name ordinary mobs the same way. A warder ("Venomzz`s warder") is a pet.
    /// </summary>
    public static bool IsPetName(string name) =>
        !string.IsNullOrWhiteSpace(name) && (!name.Contains(' ', StringComparison.Ordinal) || name.Contains("`s ", StringComparison.Ordinal));

    /// <summary>
    /// True when the pet has a row of its own that belongs to <paramref name="owner"/>: the owner is in the fight, or the fight started in
    /// the 12 hours before the pet was identified (<paramref name="from"/> to <paramref name="to"/>, log time). Pet names repeat between players.
    /// </summary>
    public static bool Belongs(EncounterSnapshot fight, string pet, string owner, DateTime from, DateTime to)
    {
        ArgumentNullException.ThrowIfNull(fight);
        return fight.Participants.Any(p => Same(p.Name, pet))
               && ((fight.StartTime >= from - BeforeIdentified && fight.StartTime <= to) || IsIn(fight, owner));
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsIn(EncounterSnapshot fight, string name) =>
        fight.Participants.Any(p => Same(p.Name, name)) || fight.TakenRows.Any(t => Same(t.Name, name))
        || fight.HealingRows.Any(h => Same(h.Name, name)) || fight.PlayerCastRows.Any(c => Same(c.Caster, name))
        || fight.DeathRows.Any(d => Same(d.Name, name)) || fight.Slows.Any(s => Same(s.Name, name));

    /// <summary>
    /// The fight with the pet's row added to its owner's, from the saved figures. Everything is exact except the owner's own DPS (over the
    /// time they were active), which is worked out from the longer of the two rows' times.
    /// </summary>
    public static EncounterSnapshot Move(EncounterSnapshot fight, string pet, string owner)
    {
        ArgumentNullException.ThrowIfNull(fight);
        if (fight.Participants.FirstOrDefault(p => Same(p.Name, pet)) is not { } row || Same(pet, owner))
        {
            return fight;
        }

        ParticipantSnapshot own = fight.Participants.FirstOrDefault(p => Same(p.Name, owner))
                                  ?? new ParticipantSnapshot(owner, 0, 0, 0, 0, 0, 0, 0, 0, MaxNonCritHit: 0, Attacks: row.Attacks is null ? null : new AttackSliceList(Array.Empty<AttackSlice>()));
        long total = own.TotalDamage + row.TotalDamage;
        int hits = own.Hits + row.Hits, misses = own.Misses + row.Misses, crits = own.CritHitCount + row.CritHitCount;
        double seconds = Math.Max(Active(own), Active(row));
        ParticipantSnapshot merged = own with
        {
            TotalDamage = total,
            PercentOfGroupDamage = own.PercentOfGroupDamage + row.PercentOfGroupDamage,
            Dps = seconds > 0 ? total / seconds : own.Dps + row.Dps,
            ScaledDps = own.ScaledDps + row.ScaledDps,
            MaxHit = Math.Max(own.MaxHit, row.MaxHit),
            Hits = hits,
            Misses = misses,
            HitRate = hits + misses == 0 ? 0 : (double)hits / (hits + misses),
            MaxCritHit = Math.Max(own.MaxCritHit, row.MaxCritHit),
            CritHitCount = crits,
            CritRatePercent = hits == 0 ? 0 : 100.0 * crits / hits,
            MaxNonCritHit = Math.Max(own.MaxHitNoCrit, row.MaxHitNoCrit),
            Attacks = Attacks(own.Attacks, row.Attacks),
            Pets = fight.IsSummary ? null : new ValueList<PetLine>(own.PetRows
                .Append(new PetLine(row.Name, row.TotalDamage, row.Hits, row.Misses, row.Deaths)).OrderByDescending(p => p.Damage).ToArray()),
        };

        return fight with
        {
            Participants = Array.AsReadOnly(fight.Participants.Where(p => !ReferenceEquals(p, row) && !ReferenceEquals(p, own)).Append(merged)
                .OrderByDescending(p => p.TotalDamage).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray()),
        };
    }

    private static double Active(ParticipantSnapshot row) => row.Dps > 0 ? row.TotalDamage / row.Dps : 0;

    /// <summary>The owner's attacks with everything the pet did as one "Pet" slice, like a pet known during the fight.</summary>
    private static IReadOnlyList<AttackSlice>? Attacks(IReadOnlyList<AttackSlice>? own, IReadOnlyList<AttackSlice>? pet)
    {
        if (own is null || pet is null)
        {
            return own;
        }

        return new AttackSliceList(own.Append(new AttackSlice(AttackType.Pet, pet.Sum(a => a.Normal), pet.Sum(a => a.Crit)))
            .GroupBy(a => a.Type).Select(g => new AttackSlice(g.Key, g.Sum(a => a.Normal), g.Sum(a => a.Crit)))
            .OrderBy(a => a.Type).ToList());
    }
}
