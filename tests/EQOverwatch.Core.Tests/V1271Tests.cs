using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class FightDetailStoreTests
{
    [Fact]
    public void An_old_fight_keeps_its_detail_on_disk_and_gets_it_back_when_opened()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-details-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new DateTime(2026, 3, 4, 20, 0, 0);
            var tracker = new LiveDpsTracker();
            tracker.BeginBatch();
            for (int t = 0; t <= 8; t += 4)
            {
                tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(t), CombatEventKind.Damage, "Pecos", "Lord Vyemm", 900, DamageKind.Melee, "slash"));
            }

            tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(8), CombatEventKind.Death, "Pecos", "Lord Vyemm", 0, DamageKind.None, null));
            tracker.EndBatch();
            EncounterSnapshot full = tracker.Snapshot.Completed[0];

            var store = new FightDetailStore(dir);
            EncounterSnapshot summary = store.Offload(full)!;
            Assert.True(summary.IsSummary);
            Assert.True(summary.DetailsSaved);
            Assert.True(File.Exists(store.PathOf(full)));

            EncounterSnapshot back = store.Load(summary)!;
            Assert.False(back.IsSummary);
            Assert.False(back.DetailsSaved);
            Assert.Equal(full.TotalDamage, back.TotalDamage);
            Assert.NotNull(back.Participants[0].Attacks);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
