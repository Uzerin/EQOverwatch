using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.31.1: the encounter list shows each mob's type, from your own /cons first and then from everyone's.</summary>
public partial class MainViewModelTests
{
    private sealed class FakeMobStats : IMobStatsService
    {
        public SharedMobStats Everyone { get; set; } = SharedMobStats.Empty;

        public Task<bool> UploadAsync(string server, string id, string key, MobStatsUpload upload, CancellationToken cancellation = default) => Task.FromResult(true);

        public Task<SharedMobStats> DownloadAsync(string server, CancellationToken cancellation = default) => Task.FromResult(Everyone);
    }

    [Fact]
    public async Task The_encounter_list_shows_each_mobs_type()
    {
        const string Con = " scowls at you, ready to attack -- what would you like your tombstone to say? (Lvl: 66)";
        using Harness h = new((settings, dir) =>
        {
            string path = Path.Combine(dir, "eqlog_Alba_vaniki.txt");
            File.WriteAllText(path, string.Join("\r\n",
                "[Wed Dec 23 10:00:00 2026] You have entered Unrest.",
                "[Wed Dec 23 10:00:01 2026] A gnome" + Con,
                "[Wed Dec 23 10:00:01 2026] This creature looks relatively weak.") + "\r\n");
            settings.WatchedLogs.Add(new WatchedLogSettings { FilePath = path });
            string archive = Directory.CreateDirectory(Path.Combine(dir, "Archive", "2025-07")).FullName;
            File.WriteAllText(Path.Combine(archive, "eqlog_Alba_vaniki.txt"), string.Join("\r\n",
                "[Wed Jul 23 10:00:00 2025] You have entered Unrest.",
                "[Wed Jul 23 10:00:01 2025] A stale sprite - a rare creature -" + Con,
                "[Wed Jul 23 10:00:01 2025] This creature looks relatively weak.") + "\r\n");
        });
        h.Pipeline.LiveDps.OnLogServer("vaniki");
        h.Pipeline.LiveDps.OnLogOwner("Alba");
        h.Pipeline.LiveDps.OnNonCombatMessage("You have entered Unrest.");
        string[] mobs = { "a gnome", "Captain Brindle", "Old Brindle", "Thall Va Kelun", "a sprite", "a stale sprite" };
        for (int i = 0; i < mobs.Length; i++)
        {
            // One after the other: each mob dies before the next fight.
            h.Pipeline.LiveDps.OnCombatEvent(new CombatEvent(FightStart.AddSeconds(i * 20), CombatEventKind.Damage, "Alba", mobs[i], 100, DamageKind.Melee, "slash"));
            h.Pipeline.LiveDps.OnCombatEvent(new CombatEvent(FightStart.AddSeconds((i * 20) + 2), CombatEventKind.Damage, "Alba", mobs[i], 100, DamageKind.Melee, "slash"));
            h.Pipeline.LiveDps.OnCombatEvent(new CombatEvent(FightStart.AddSeconds((i * 20) + 3), CombatEventKind.Death, "Alba", mobs[i], 0, DamageKind.None, null));
        }

        string[] Types(string mob) => h.Vm.Encounters.Single(r => r.TargetName == mob).Types.Select(t => t.Text).ToArray();
        h.Vm.Refresh();
        Assert.Equal(6, h.Vm.Encounters.Count);
        Assert.Equal(new[] { "Raid Boss" }, Types("Thall Va Kelun"));
        Assert.Empty(Types("Captain Brindle"));

        // Past /cons are read from the log once.
        for (int i = 0; i < 200 && (Types("a gnome").Length == 0 || Types("a stale sprite").Length == 0); i++)
        {
            await Task.Delay(25);
            h.Vm.Refresh();
        }

        Assert.Equal(new[] { "Weak" }, Types("a gnome"));
        Assert.Equal(new[] { "Weak", "Rare" }, Types("a stale sprite")); // from an archived log

        h.Pipeline.LiveDps.OnNonCombatMessage("Captain Brindle - a rare creature -" + Con);
        h.Pipeline.LiveDps.OnNonCombatMessage("This creature would take an army to defeat!");
        h.Pipeline.LiveDps.OnNonCombatMessage("A sprite" + Con);
        h.Pipeline.LiveDps.OnNonCombatMessage("You cannot see your target.");
        h.Vm.Refresh();
        Assert.Equal(new[] { "Raid Mob", "Rare" }, Types("Captain Brindle"));

        // Everyone's types fill in a mob you never /conned; your own /con (a normal sprite) stays.
        h.Vm.UseSharedMobStats = true;
        h.Vm.ConfigureMobStats(new FakeMobStats
        {
            Everyone = HttpMobStatsService.Parse(
                """{"levels":[{"m":"Old Brindle","z":"Unrest","lo":5,"hi":6,"t":1},{"m":"a sprite","z":"Unrest","lo":5,"hi":6,"t":2},{"m":"a gnome","z":"Unrest","lo":5,"hi":6,"t":2}],"updated":1}"""),
        });
        h.Vm.Refresh();
        await h.Vm.MobStatsTask;
        h.Vm.Refresh();
        Assert.Equal(new[] { "Rare" }, Types("Old Brindle"));
        Assert.Empty(Types("a sprite"));
        Assert.Equal(new[] { "Weak" }, Types("a gnome"));
        Assert.Equal(new[] { "Thall Va Kelun", "Captain Brindle", "Old Brindle", "a stale sprite", "a gnome", "a sprite" },
            h.Vm.Encounters.OrderBy(r => r.TypeOrder).Select(r => r.TargetName));
    }
}
