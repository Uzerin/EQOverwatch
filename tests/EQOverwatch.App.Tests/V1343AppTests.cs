using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.34.3: learned boss timers only show for raid bosses.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Learned_boss_timers_only_start_for_raid_bosses()
    {
        using var h = new Harness();
        const string mob = "Lord Bob";
        EncounterSnapshot Kill(int id, DateTime start) => new(id, mob, start, start.AddSeconds(120), 120, 100_000, false,
            Array.Empty<ParticipantSnapshot>(),
            BossCasts: new[] { 10, 40, 70 }.Select(s => new BossCastSnapshot(start.AddSeconds(s), "Icy Doom")).ToArray(),
            Killed: true);
        h.Pipeline.BossAbilities.Learn(new[] { Kill(1, h.Now.AddDays(-2)), Kill(2, h.Now.AddDays(-1)) });
        Assert.Single(h.Pipeline.BossAbilities.For(mob));
        h.Pipeline.LiveDps.OnCombatEvent(new CombatEvent(h.Now, CombatEventKind.Damage, "Stackprime", mob, 100, DamageKind.Melee, "hit"));
        h.Now = h.Now.AddSeconds(2);
        Assert.Single(h.Pipeline.LiveDps.Snapshot.Active);

        h.Vm.RunLearnedBossTimers(DateTime.UtcNow);
        Assert.Empty(h.Pipeline.Triggers.Snapshot.Timers); // not a raid boss

        h.Vm.SetRaidBoss(mob, true); // marked during the fight: its bar starts from what was already learned
        h.Vm.RunLearnedBossTimers(DateTime.UtcNow);
        Assert.Contains("Icy Doom", Assert.Single(h.Pipeline.Triggers.Snapshot.Timers).Text);
    }
}
