using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.34.4: a pet identified later moves under its owner in earlier fights.</summary>
public class PetMergeTests
{
    private static readonly DateTime T = new(2026, 12, 30, 20, 0, 0);

    private static EncounterSnapshot Fight(params ParticipantSnapshot[] rows) =>
        new(1, "a giant", T, T.AddSeconds(100), 100, rows.Sum(r => r.TotalDamage), false, rows) { Server = "frostreaver" };

    private static ParticipantSnapshot Row(string name, long damage, double share, double dps, int hits, int misses, int crits = 0) =>
        new(name, damage, share, dps, damage / 100.0, 90, hits, misses, (double)hits / (hits + misses), 200, crits, 100.0 * crits / hits, MaxNonCritHit: 90,
            Attacks: new AttackSliceList(new[] { new AttackSlice(AttackType.Slash, damage, 0) }));

    [Fact]
    public void The_pets_row_is_added_to_its_owners()
    {
        EncounterSnapshot moved = PetMerge.Move(Fight(Row("Toran", 6000, 60, 60, 60, 0), Row("Magella", 1000, 10, 50, 10, 0, 2), Row("Gabartik", 3000, 30, 30, 30, 10)),
            "Gabartik", "Magella");

        Assert.Equal(new[] { "Toran", "Magella" }, moved.Participants.Select(p => p.Name));
        ParticipantSnapshot owner = moved.Participants[1];
        Assert.Equal(4000, owner.TotalDamage);
        Assert.Equal(40, owner.PercentOfGroupDamage, 6);
        Assert.Equal(40, owner.ScaledDps, 6);
        Assert.Equal(40, owner.Dps, 6); // 100 seconds, the pet's longer time
        Assert.Equal(0.8, owner.HitRate, 6);
        Assert.Equal(5, owner.CritRatePercent, 6);
        Assert.Equal(new PetLine("Gabartik", 3000, 30, 10, 0), Assert.Single(owner.PetRows));
        Assert.Contains(new AttackSlice(AttackType.Pet, 3000, 0), owner.Attacks!);
        Assert.Equal(10_000, moved.TotalDamage);
    }

    [Fact]
    public void An_owner_who_did_no_damage_gets_a_row()
    {
        ParticipantSnapshot owner = Assert.Single(PetMerge.Move(Fight(Row("Gabartik", 3000, 100, 30, 30, 0)), "Gabartik", "Magella").Participants);
        Assert.Equal(("Magella", 3000L, 90), (owner.Name, owner.TotalDamage, owner.MaxHitNoCrit));
    }

    [Fact]
    public void Only_fights_with_the_owner_or_shortly_before_count()
    {
        EncounterSnapshot with = Fight(Row("Magella", 1000, 25, 10, 10, 0), Row("Gabartik", 3000, 75, 30, 30, 0));
        EncounterSnapshot without = Fight(Row("Toran", 1000, 25, 10, 10, 0), Row("Gabartik", 3000, 75, 30, 30, 0));
        DateTime later = T.AddDays(30);
        Assert.True(PetMerge.Belongs(with, "Gabartik", "Magella", later, later));
        Assert.False(PetMerge.Belongs(without, "Gabartik", "Magella", later, later)); // someone else's pet of that name
        Assert.True(PetMerge.Belongs(without, "Gabartik", "Magella", T.AddHours(11), T.AddHours(11)));
        Assert.False(PetMerge.Belongs(without, "Gabartik", "Magella", T.AddHours(13), T.AddHours(13)));
    }

    [Fact]
    public void Charmed_mobs_are_left_out_and_warders_are_not()
    {
        Assert.False(PetMerge.IsPetName("a Drakkel dire wolf"));
        Assert.True(PetMerge.IsPetName("Gabartik"));
        Assert.True(PetMerge.IsPetName("Venomzz`s warder"));
    }
}
