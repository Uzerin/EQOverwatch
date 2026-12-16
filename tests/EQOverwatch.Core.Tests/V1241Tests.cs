using System.Text.Json;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.24.1: Mob History no longer lists each kill twice after one character's log is read.</summary>
public class V1241Tests
{
    private static EncounterSnapshot Snap(string boss, DateTime start, int seconds)
    {
        var tracker = new LiveDpsTracker();
        tracker.BeginBatch();
        for (int t = 0; t <= seconds; t += 5)
        {
            tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(t), CombatEventKind.Damage, "Pecos", boss, 100, DamageKind.Melee, "hit"));
        }

        tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(seconds), CombatEventKind.Death, "Pecos", boss, 0, DamageKind.None, null));
        tracker.EndBatch();
        return tracker.Snapshot.Completed[0];
    }

    [Fact]
    public void Misfiled_copies_of_combined_fights_are_removed_on_load()
    {
        var start = new DateTime(2026, 5, 27, 15, 12, 4);
        var fights = new List<BossFight>
        {
            new("a bandit", start, 13, 134, 6, 0, true, null, "frostreaver"),
            new("a bandit", start, 13, 134, 6, 0, true, "Stackpets", "vaniki"), // the copy 1.24.0 filed under the last log read
            new("a bandit", start.AddMinutes(5), 20, 150, 6, 0, true, "Pecos", "frostreaver"), // a real fight from one log
            new("a bandit", start.AddMinutes(9), 20, 150, 6, 0, true, "Pecos", "frostreaver"),
            new("a bandit", start.AddMinutes(9), 20, 150, 6, 0, true, "Oodles", "frostreaver"), // two logs of one fight stay apart
        };
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1241-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "bosshistory.json");
            File.WriteAllText(path, JsonSerializer.Serialize(fights));
            var store = new BossHistoryStore();
            store.SetStoragePath(path);

            Assert.Equal(4, store.Fights().Count);
            Assert.DoesNotContain(store.Fights(), f => f.Character == "Stackpets");
            Assert.Equal(4, JsonSerializer.Deserialize<List<BossFight>>(File.ReadAllText(path))!.Count); // saved cleaned
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_fight_filed_under_its_log_is_not_filed_again_as_every_log_combined()
    {
        var store = new BossHistoryStore();
        EncounterSnapshot fight = Snap("a bandit", new DateTime(2026, 12, 13, 12, 0, 0), 15) with { Server = "vaniki" };

        Assert.Equal(1, store.Record(new[] { fight }, "Stackpets", "vaniki"));
        Assert.Equal(0, store.Record(new[] { fight })); // the whole list offered again untagged

        BossFight saved = Assert.Single(store.Fights());
        Assert.Equal("Stackpets", saved.Character);
    }

    [Fact]
    public void Fights_from_other_logs_keep_their_own_server()
    {
        var store = new BossHistoryStore();
        EncounterSnapshot other = Snap("a bandit", new DateTime(2026, 5, 27, 15, 12, 4), 15) with { Server = "frostreaver" };

        store.Record(new[] { other });
        store.Record(new[] { other }); // offered again after a read of another log: no change

        BossFight saved = Assert.Single(store.Fights());
        Assert.Null(saved.Character);
        Assert.Equal("frostreaver", saved.Server);
    }
}
