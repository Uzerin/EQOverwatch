using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class LeanerMemoryTests
{
    private static EncounterSnapshot Fight(string mob, DateTime start)
    {
        var tracker = new LiveDpsTracker();
        tracker.BeginBatch();
        for (int t = 0; t <= 8; t += 4)
        {
            tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(t), CombatEventKind.Damage, "Pecos", mob, 100, DamageKind.Melee, "slash"));
        }

        tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(8), CombatEventKind.Death, "Pecos", mob, 0, DamageKind.None, null));
        tracker.EndBatch();
        return tracker.Snapshot.Completed[0];
    }

    [Fact]
    public void Read_fights_share_one_copy_of_each_repeated_name()
    {
        string path = Path.Combine(Path.GetTempPath(), "fights-" + Guid.NewGuid().ToString("N") + ".json.gz");
        try
        {
            var start = new DateTime(2026, 3, 4, 20, 0, 0);
            FightCache.Save(path, new FightCacheData(new[] { Fight("a gnoll pup", start), Fight("a gnoll pup", start.AddMinutes(5)) },
                new Dictionary<string, LogMark>()));
            FightCacheData data = FightCache.Load(path)!;
            Assert.Equal(2, data.Fights.Count);
            Assert.Same(data.Fights[0].TargetName, data.Fights[1].TargetName);
            Assert.Same(data.Fights[0].Participants[0].Name, data.Fights[1].Participants[0].Name);
            Assert.Same(data.Fights[0].TankSpans, data.Fights[1].TankSpans); // empty lists are shared too
            Assert.Equal(Fight("a gnoll pup", start).TotalDamage, data.Fights[0].TotalDamage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-roster-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void The_roster_is_kept_in_its_own_file_and_written_only_when_it_changes()
    {
        string dir = TempDir();
        try
        {
            var service = new AppSettingsService(Path.Combine(dir, "settings.json"));
            AppSettings settings = service.Load();
            settings.Roster.Players.Add(new RosterPlayerEntry { Name = "Pecos", Class = "Warrior" });
            service.Save(settings);
            Assert.DoesNotContain("Pecos", File.ReadAllText(Path.Combine(dir, "settings.json")));
            Assert.Contains("Pecos", File.ReadAllText(service.RosterPath));

            DateTime written = File.GetLastWriteTimeUtc(service.RosterPath);
            File.SetLastWriteTimeUtc(service.RosterPath, written.AddHours(-1));
            service.Save(settings); // the roster did not change: roster.json is left alone
            Assert.Equal(written.AddHours(-1), File.GetLastWriteTimeUtc(service.RosterPath));

            AppSettings again = new AppSettingsService(Path.Combine(dir, "settings.json")).Load();
            Assert.Equal("Warrior", Assert.Single(again.Roster.Players, p => p.Name == "Pecos").Class);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_roster_still_inside_an_older_settings_file_is_read_and_moved_out()
    {
        string dir = TempDir();
        try
        {
            string file = Path.Combine(dir, "settings.json");
            File.WriteAllText(file, """{"Roster":{"Players":[{"Name":"Tamsin","Class":"Cleric"}],"Pets":[],"MergePetDamage":true}}""");
            var service = new AppSettingsService(file);
            AppSettings settings = service.Load();
            Assert.Equal("Cleric", Assert.Single(settings.Roster.Players, p => p.Name == "Tamsin").Class);

            service.Save(settings);
            Assert.DoesNotContain("Tamsin", File.ReadAllText(file));
            Assert.Equal("Cleric", Assert.Single(new AppSettingsService(file).Load().Roster.Players, p => p.Name == "Tamsin").Class);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
