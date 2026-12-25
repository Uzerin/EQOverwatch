using System.Globalization;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.ResourceHunter;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.32.4: zones the game has twice under one name are told apart, visit by visit.</summary>
public class V1324Tests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "eqo-1324-" + Guid.NewGuid().ToString("N"));

    public V1324Tests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string At(string time, string message) =>
        "[" + DateTime.Parse(time, CultureInfo.InvariantCulture).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;

    private string Log(string name, params string[] lines)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    private static DateTime T(string time) => DateTime.Parse(time, CultureInfo.InvariantCulture);

    private static string Con(string mob, int level) => $"{mob} scowls at you, ready to attack -- looks like he would wipe the floor with you! (Lvl: {level})";

    [Fact]
    public void Every_pair_is_found_by_either_spelling_and_a_newer_name_stays()
    {
        Assert.Equal(27, ZoneVersions.All.Count);
        foreach (ZoneTwin twin in ZoneVersions.All)
        {
            Assert.Same(twin, ZoneVersions.Find(twin.Original));
            Assert.Null(ZoneVersions.Find(twin.Newer));
            Assert.Same(twin, ZoneVersions.FindNewer(twin.Newer));
            Assert.NotEqual(ResourceHunterText.ZoneKey(twin.Original), ResourceHunterText.ZoneKey(twin.Newer));
        }

        Assert.Equal("Feerrott, the Dream", ZoneVersions.NameFor("The Feerrott", "a Tae Ew disciple", 85));
        Assert.Equal("The Feerrott", ZoneVersions.NameFor("The Feerrott", "a Tae Ew disciple", 18));
        Assert.Equal("The Feerrott", ZoneVersions.NameFor("The Feerrott", "Mercson", 85)); // a mercenary or player
        Assert.Equal("Feerrott, the Dream", ZoneVersions.NameFor("The Feerrott", "a blighted gorilla"));
        Assert.Equal("Eastern Wastes (Torment of Velious)", ZoneVersions.NameFor("The Eastern Wastes", "an ice burrower"));
        Assert.Equal("The Bazaar", ZoneVersions.NameFor("The Bazaar", "a rat", 90));
    }

    [Fact]
    public void Each_visit_gets_its_version_from_what_the_log_shows()
    {
        var visits = new ZoneVisits();
        string path = Log("eqlog_Testa_vaniki.txt",
            At("2026-12-20 10:00:00", "You have entered The Feerrott."),
            At("2026-12-20 10:01:00", Con("a lizardman mystic", 11)),
            At("2026-12-20 11:00:00", "You have entered The Bazaar."),
            At("2026-12-20 12:00:00", "You have entered The Feerrott."),
            At("2026-12-20 12:00:05", "Channels: 1=General(70), 2=Rogue(5), 3=HouseOfThule(12)"),
            At("2026-12-20 13:00:00", "You have entered The Plane of Knowledge."),
            At("2026-12-20 14:00:00", "You have entered The Feerrott."),
            At("2026-12-20 14:01:00", "a toxic orbweaver was slain by Testa!"),
            At("2026-12-20 15:00:00", "You have entered Frontier Mountains."),
            At("2026-12-20 15:01:00", Con("a mountain giant", 105)),
            At("2026-12-20 16:00:00", "You have entered Maiden's Eye."),
            At("2026-12-20 17:00:00", "You have entered The Maiden's Eye."),
            At("2026-12-20 18:00:00", "You have entered The Overthere."),
            At("2026-12-20 18:01:00", Con("Mercson", 105)));
        visits.Read(path);
        string Name(string zone, string time) => visits.Name(zone, T(time), "Testa", "vaniki");

        Assert.Equal("The Feerrott", Name("The Feerrott", "2026-12-20 10:30:00"));
        Assert.Equal("Feerrott, the Dream", Name("The Feerrott", "2026-12-20 12:00:00"));
        Assert.Equal("Feerrott, the Dream", Name("The Feerrott", "2026-12-20 14:30:00"));
        Assert.Equal("Frontier Mountains (Empires of Kunark)", Name("Frontier Mountains", "2026-12-20 15:30:00"));
        Assert.Equal("The Maiden's Eye (Terror of Luclin)", Name("Maiden's Eye", "2026-12-20 16:30:00"));
        Assert.Equal("The Maiden's Eye", Name("The Maiden's Eye", "2026-12-20 17:30:00"));
        Assert.Equal("The Overthere", Name("The Overthere", "2026-12-20 18:30:00"));
        Assert.Equal("Feerrott, the Dream", visits.Name("The Feerrott", T("2026-12-20 12:30:00"), null, "vaniki"));
        Assert.Equal("The Feerrott", visits.Name("The Feerrott", T("2026-12-20 12:30:00"), "Other", "teek")); // another server says nothing

        // what is added later is read on from there, and the visit it was in goes on
        File.AppendAllLines(path, new[] { At("2026-12-20 18:05:00", Con("a sabertooth tiger", 108)) });
        visits.Read(path);
        Assert.Equal("The Overthere (Ring of Scale)", Name("The Overthere", "2026-12-20 18:30:00"));
    }

    [Fact]
    public void One_mob_of_an_odd_level_does_not_make_an_old_zone_new()
    {
        var visits = new ZoneVisits();
        string path = Log("eqlog_Teste_firiona.txt",
            At("2026-12-20 10:00:00", "You have entered The Temple of Veeshan."),
            At("2026-12-20 10:01:00", Con("a glimmering drake", 64)),
            At("2026-12-20 10:02:00", Con("an emerald sky defender", 64)),
            At("2026-12-20 10:03:00", Con("a banshee soother", 111))); // someone's pet
        visits.Read(path);
        Assert.Equal("The Temple of Veeshan", visits.Name("The Temple of Veeshan", T("2026-12-20 10:30:00"), "Teste", "firiona"));
    }

    [Fact]
    public void Visits_are_kept_and_follow_a_cut_log()
    {
        string file = Path.Combine(_folder, "zonevisits.json");
        string[] first = { At("2026-12-20 10:00:00", "You have entered The Feerrott."), At("2026-12-20 10:01:00", Con("a samhain", 84)) };
        string path = Log("eqlog_Testb_vaniki.txt", first);
        var visits = new ZoneVisits();
        visits.SetStoragePath(file);
        visits.Read(path);
        long front = new FileInfo(path).Length;
        Assert.Equal(front, visits.ReadUpTo(path));
        visits.CutFront(path, front);
        Assert.Equal(0, visits.ReadUpTo(path));
        visits.MarkApplied();

        var again = new ZoneVisits();
        again.SetStoragePath(file);
        Assert.True(again.Applied);
        Assert.Equal("Feerrott, the Dream", again.Name("The Feerrott", T("2026-12-20 10:30:00"), "Testb", "vaniki"));
    }

    [Fact]
    public void Live_drops_and_experience_move_to_the_version_a_moment_later()
    {
        var visits = new ZoneVisits();
        var tracker = new ZoneTracker();
        var drops = new DropStore();
        drops.SetZoneProvider((c, s) => tracker.Get(c, s)?.Zone);
        visits.FoundNewer += drops.MoveVisit;
        DateTime utc = new(2026, 12, 21, 20, 0, 0, DateTimeKind.Utc);
        void Line(int second, string message)
        {
            visits.OnLine("Testc", "vaniki", message, utc.AddSeconds(second));
            tracker.OnLine("Testc", "vaniki", message, utc.AddSeconds(second));
            drops.OnLine("Testc", "vaniki", message, utc.AddSeconds(second));
        }

        Line(0, "You have entered The Feerrott.");
        Line(2, "You have slain a Tae Ew disciple!"); // in both versions
        Line(3, "--You have looted a Dream Rock from a Tae Ew disciple's corpse.--");
        Assert.Contains(drops.Table("vaniki", false), m => m.Zone == "The Feerrott");
        Line(5, "Channels: 1=General(70), 2=HouseOfThule(12)");
        Assert.All(drops.Table("vaniki", false), m => Assert.Equal("Feerrott, the Dream", m.Zone));
    }

    [Fact]
    public void A_log_read_for_drops_and_levels_uses_the_version()
    {
        string path = Log("eqlog_Testd_vaniki.txt",
            At("2026-12-22 10:00:00", "You have entered The Feerrott."),
            At("2026-12-22 10:00:30", "You have slain a Tae Ew disciple!"),
            At("2026-12-22 10:00:40", "--You have looted a Dream Rock from a Tae Ew disciple's corpse.--"),
            At("2026-12-22 10:02:00", Con("a Tae Ew disciple", 85)),
            At("2026-12-22 11:00:00", "You have entered The Feerrott."),
            At("2026-12-22 11:00:30", Con("a lizardman mystic", 10)),
            At("2026-12-22 11:01:30", "You have slain a lizardman mystic!"),
            At("2026-12-22 11:01:40", "--You have looted a Lizard Tail from a lizardman mystic's corpse.--"));
        var drops = new DropStore();
        Assert.True(drops.ScanLog(path, "Testd", "vaniki"));
        Assert.Equal(new[] { ("a lizardman mystic", "The Feerrott"), ("a Tae Ew disciple", "Feerrott, the Dream") },
            drops.Table("vaniki", false).Select(m => (m.Mob, m.Zone)).OrderBy(m => m.Mob, StringComparer.OrdinalIgnoreCase));

        var levels = new MobLevelStore();
        levels.ObserveAll(MobLevelStore.ScanLog(path));
        Assert.Equal(85, levels.Find("a Tae Ew disciple", "Feerrott, the Dream")!.Highest);
        ZoneTimeline zones = FightZoneScanner.Read(path);
        Assert.Equal("Feerrott, the Dream", zones.ZoneAt(T("2026-12-22 10:30:00")));
        Assert.Equal("The Feerrott", zones.ZoneAt(T("2026-12-22 11:30:00")));
    }

    [Fact]
    public void Saved_level_ranges_split_where_the_versions_part()
    {
        string file = Path.Combine(_folder, "moblevels.json");
        File.WriteAllText(file, """{"Version":2,"ZonesRebuilt":true,"Levels":[{"Mob":"a lizardman mystic","Lowest":9,"Highest":85,"Zone":"The Feerrott"},{"Mob":"a samhain","Lowest":84,"Highest":85,"Zone":"The Feerrott"},{"Mob":"a rat","Lowest":1,"Highest":90,"Zone":"The Bazaar"}]}""");
        var store = new MobLevelStore();
        store.SetStoragePath(file);
        Assert.Equal((9, 9), (store.Find("a lizardman mystic", "The Feerrott")!.Lowest, store.Find("a lizardman mystic", "The Feerrott")!.Highest));
        Assert.Equal(85, store.Find("a lizardman mystic", "Feerrott, the Dream")!.Lowest);
        Assert.Equal("Feerrott, the Dream", Assert.Single(store.All(), l => l.Mob == "a samhain").Zone);
        Assert.Equal(90, store.Find("a rat", "The Bazaar")!.Highest);
    }

    [Fact]
    public void The_newer_name_finds_the_newer_map()
    {
        ZoneDirectory zones = ZoneDirectory.Parse(new[] { "47^The Feerrott^60^180^1^1", "700^The Feerrott^50^150^18^18", "92^Frontier Mountains^50^150^2^2", "791^Frontier Mountains^60^180^24^24" });
        Assert.Equal(700, Assert.Single(zones.ByName("Feerrott, the Dream")).Id);
        Assert.Equal(791, Assert.Single(zones.ByName("Frontier Mountains (Empires of Kunark)")).Id);
        Assert.Equal(1, LevelingRanking.ExpansionOf(zones, "The Feerrott"));
        Assert.Equal(18, LevelingRanking.ExpansionOf(zones, "Feerrott, the Dream"));
    }
}
