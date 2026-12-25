using System.Text.Json;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Parsing;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.31.1: mob types are read from old logs and shared with the levels.</summary>
public sealed class V1311Tests
{
    private const string Con = " scowls at you, ready to attack -- what would you like your tombstone to say? (Lvl: 66)";

    [Fact]
    public void A_log_scan_reads_types_and_the_newest_con_wins()
    {
        string log = Path.Combine(Path.GetTempPath(), "eqo-types-" + Guid.NewGuid().ToString("N") + ".txt");
        string file = Path.ChangeExtension(log, ".json");
        try
        {
            File.WriteAllText(log, string.Join("\r\n",
                "[Wed Oct 21 19:41:00 2026] You have entered Vex Thal.",
                "[Wed Oct 21 19:42:00 2026] Captain Brindle - a rare creature -" + Con,
                "[Wed Oct 21 19:42:00 2026] This creature would take an army to defeat!",
                "[Wed Oct 21 19:43:00 2026] A gnome" + Con,
                "[Wed Oct 21 19:43:00 2026] This creature looks relatively weak.",
                "[Wed Oct 21 19:44:00 2026] A gnome" + Con,
                "[Wed Oct 21 19:44:01 2026] You have entered Unrest.",
                "[Wed Oct 21 19:45:00 2026] A gnome" + Con));
            List<ConSighting> found = MobLevelStore.ScanLog(log).ToList();
            Assert.Equal(new MobTraits?[] { MobTraits.Rare | MobTraits.Raid, MobTraits.Weak, MobTraits.None, null }, found.Select(f => f.Traits));
            Assert.Equal(new[] { "Vex Thal", "Vex Thal", "Vex Thal", "Unrest" }, found.Select(f => f.Zone));

            var store = new MobLevelStore();
            store.SetStoragePath(file);
            store.Observe("a sprite", 66, "Unrest");
            store.SetTraits("a sprite", "Unrest", MobTraits.Weak, MobTraits.Weak | MobTraits.Raid); // a live /con is newer than the logs
            found.Reverse(); // whichever log is read first
            store.ObserveAll(found.Append(new ConSighting("a sprite", 66, "Unrest", MobTraits.None, new DateTime(2026, 10, 1))));

            Assert.False(store.ArchivesRead);
            Assert.Equal((MobTraits.None, false), store.TypeOf("a gnome", "Unrest")); // not known: the log ended
            store.ObserveAll(new[]
            {
                new ConSighting("Captain Brindle", 20, "Vex Thal", MobTraits.None, new DateTime(2024, 1, 1)), // known since: stays as it is
                new ConSighting("an old gnome", 30, "Unrest", MobTraits.Weak, new DateTime(2024, 1, 1)),
                new ConSighting("an old gnome", 31, "Unrest", MobTraits.Raid, new DateTime(2024, 2, 1)),
                new ConSighting("a gnome", 5, "Unrest", MobTraits.Rare, new DateTime(2024, 2, 1)),
            }, archived: true);

            var again = new MobLevelStore();
            again.SetStoragePath(file);
            Assert.True(again.TypesRead && again.ArchivesRead);
            Assert.Equal(new MobLevels("Captain Brindle", 66, 66, "Vex Thal", MobTraits.Rare | MobTraits.Raid, true), again.Find("Captain Brindle", "Vex Thal"));
            Assert.Equal(new MobLevels("an old gnome", 30, 31, "Unrest", MobTraits.Raid, true), again.Find("an old gnome", "Unrest"));
            Assert.Equal(new MobLevels("a gnome", 66, 66, "Unrest", MobTraits.Rare, true), again.Find("a gnome", "Unrest")); // type filled in, levels kept
            Assert.Equal((MobTraits.Rare | MobTraits.Raid, true), again.TypeOf("Captain Brindle", "vex thal"));
            Assert.Equal((MobTraits.None, true), again.TypeOf("a gnome", "Vex Thal")); // read, and normal
            Assert.Equal((MobTraits.Weak, true), again.TypeOf("a sprite", "Unrest"));
            Assert.Null(again.TypeOf("Captain Brindle", "Unrest")); // another zone's mob of that name says nothing
        }
        finally
        {
            File.Delete(log);
            File.Delete(file);
        }
    }

    [Fact]
    public void Types_go_up_with_the_levels_and_come_back()
    {
        string json = HttpMobStatsService.Pack(new MobStatsUpload(Array.Empty<SharedKill>(),
            new[] { new SharedLevel("a gnome", "Unrest", 5, 6), new SharedLevel("Captain Brindle", "Unrest", 5, 6, 3) }, Array.Empty<SharedResist>()));
        JsonElement levels = JsonDocument.Parse(json).RootElement.GetProperty("levels");
        Assert.False(levels[0].TryGetProperty("t", out _)); // not known: nothing is sent
        Assert.Equal(3, levels[1].GetProperty("t").GetInt32());

        SharedMobStats stats = HttpMobStatsService.Parse(
            """{"levels":[{"m":"a gnome","z":"Unrest","lo":5,"hi":6},{"m":"Captain Brindle","z":"Unrest","lo":5,"hi":6,"t":3}],"updated":1}""");
        Assert.Null(stats.TypeOf("a gnome", "Unrest"));
        Assert.Equal(MobTraits.Rare | MobTraits.Raid, stats.TypeOf("captain brindle", "unrest"));
        Assert.Null(stats.TypeOf("Captain Brindle", "Crushbone"));
    }
}
