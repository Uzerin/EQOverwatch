using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1144Tests
{
    [Fact]
    public void Many_fuller_fights_replace_only_the_fights_the_tracker_holds_in_one_update()
    {
        var tracker = new LiveDpsTracker();
        tracker.Restore(new[] { Fight("Warlord Pebbletoe", 0), Fight("Captain Fizzwick", 60) });
        IReadOnlyList<EncounterSnapshot> held = tracker.CompletedNow();
        long version = tracker.Snapshot.Version;
        EncounterSnapshot stranger = held[0] with { TargetName = "a mossy snail" }; // same id, from another list

        int replaced = tracker.ReplaceMany(new[]
        {
            (held[0], held[0] with { TotalDamage = 9001 }),
            (held[1], held[1] with { TotalDamage = 9002 }),
            (stranger, stranger with { TotalDamage = 1 }),
        });

        Assert.Equal(2, replaced);
        Assert.Equal(version + 1, tracker.Snapshot.Version);
        Assert.Equal(new long[] { 9001, 9002 }, tracker.CompletedNow().Select(f => f.TotalDamage).Order());
        Assert.DoesNotContain(tracker.CompletedNow(), f => f.TargetName == "a mossy snail");
    }

    [Theory]
    [InlineData("Improved Demand For Honor", 16, 84)]
    [InlineData("Improved Demand for Power", 16, 84)]
    public void Favors_of_Fortune_ranks_lengthen_the_demand_lines(string aa, int rank, int seconds) =>
        Assert.Equal(seconds, Assert.Single(AaDurations.For(new Dictionary<string, int> { [aa] = rank })).Seconds);

    [Fact]
    public void Domination_Mastery_18_lengthens_mez_by_a_minute()
    {
        IReadOnlyList<AaDurationBonus> bonuses = AaDurations.For(new Dictionary<string, int> { ["Domination Mastery"] = 18 });
        Assert.Equal(new[] { 30, 60 }, bonuses.Select(b => b.Seconds).Order());
    }

    private static EncounterSnapshot Fight(string mob, int minute)
    {
        var tracker = new LiveDpsTracker();
        var start = new DateTime(2026, 6, 19, 22, 0, 0).AddMinutes(minute);
        tracker.BeginBatch();
        tracker.OnCombatEvent(new CombatEvent(start, CombatEventKind.Damage, "Kaelith", mob, 100, DamageKind.Melee, "hit"));
        tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(5), CombatEventKind.Damage, "Kaelith", mob, 100, DamageKind.Melee, "hit"));
        tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(5), CombatEventKind.Death, "Kaelith", mob, 0, DamageKind.None, null));
        tracker.EndBatch();
        return tracker.Snapshot.Completed.Single();
    }
}
