using System.Text.Json.Nodes;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.33.6: a drop counts only when a log line names the mob, and what older versions guessed is removed.</summary>
public sealed class V1336Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("eqo1336").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static long Unix(string local) =>
        new DateTimeOffset(DateTime.SpecifyKind(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Local)).ToUnixTimeSeconds();

    private string Log(string name, params string[] lines)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    // What 1.33.5 saved: a dragon's real drop, two guesses (the mask was a mage's), and one from a log that is gone.
    private DropStore Saved(params (string Item, string At)[] drops)
    {
        string path = Path.Combine(_dir, "drops.json");
        string[] items = drops.Select(d => d.Item).Distinct().ToArray();
        var file = new JsonObject
        {
            ["Tag"] = "abc", ["ReadRules"] = 6,
            ["Servers"] = new JsonArray("oakwynd"), ["Zones"] = new JsonArray("Lair"), ["Mobs"] = new JsonArray("Lord Example"),
            ["Items"] = new JsonArray(items.Select(i => (JsonNode)i).ToArray()),
            ["Events"] = new JsonArray(drops.Select(d => (JsonNode)new JsonArray(1, Unix(d.At), 0, 0, 0, Array.IndexOf(items, d.Item), 0)).ToArray()),
        };
        File.WriteAllText(path, file.ToJsonString());
        var store = new DropStore();
        store.SetStoragePath(path);
        return store;
    }

    private static string[] Items(DropStore store) =>
        store.Table("oakwynd", true).Where(m => m.Mob == "Lord Example").SelectMany(m => m.Items).Select(i => i.Item).Order().ToArray();

    private static readonly string[] Winner =
    {
        "[Thu Aug 17 22:00:00 2023] You have entered Lair.",
        "[Thu Aug 17 22:13:54 2023] Magus Example has been slain by Alba!",
        "[Thu Aug 17 22:17:43 2023] Lord Example has been slain by Alba!",
        "[Thu Aug 17 22:17:48 2023] Alba won the need roll on 1 item(s): Shiny Mask with a roll of 731.",
        "[Thu Aug 17 22:18:45 2023] --Alba has looted a Long Crook from Lord Example's corpse.--",
        "[Thu Aug 17 22:18:58 2023] You cannot choose to need or greed on Fine Dust because you already have one and it is lore.",
    };

    [Fact]
    public void Guessed_drops_go_when_the_log_is_read_again_and_the_rest_stay()
    {
        DropStore store = Saved(("Shiny Mask", "2023-08-17 22:17:49"), ("Fine Dust", "2023-08-17 22:18:58"),
            ("Long Crook", "2023-08-17 22:18:45"), ("Lost Ring", "2022-01-01 10:00:00"), ("a", "2022-01-01 10:00:05"), ("2", "2022-01-01 10:00:09"));
        Assert.Equal(new[] { "Fine Dust", "Long Crook", "Lost Ring", "Shiny Mask" }, Items(store));
        Assert.True(store.ScanLog(Log("eqlog_Alba_oakwynd.txt", Winner), "Alba", "oakwynd"));
        Assert.Equal(new[] { "Long Crook", "Lost Ring" }, Items(store));

        var again = new DropStore(); // and they stay gone
        again.SetStoragePath(Path.Combine(_dir, "drops.json"));
        Assert.Equal(new[] { "Long Crook", "Lost Ring" }, Items(again));
        Assert.True(again.IsScanned("Alba", "oakwynd"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_drop_another_log_names_stays_whichever_log_is_read_first(bool namedFirst)
    {
        // Alba was too far away to see the loot line; Brin saw it.
        DropStore store = Saved(("Shiny Mask", "2023-08-17 22:17:48"));
        string alba = Log("eqlog_Alba_oakwynd.txt", Winner);
        string brin = Log("eqlog_Brin_oakwynd.txt",
            "[Thu Aug 17 22:00:00 2023] You have entered Lair.",
            "[Thu Aug 17 22:17:43 2023] Lord Example has been slain by Alba!",
            "[Thu Aug 17 22:17:51 2023] --Alba has looted a Shiny Mask from Lord Example's corpse.--");
        foreach ((string path, string who) in namedFirst ? new[] { (brin, "Brin"), (alba, "Alba") } : new[] { (alba, "Alba"), (brin, "Brin") })
        {
            Assert.True(store.ScanLog(path, who, "oakwynd"));
        }

        DropItemRow mask = store.Table("oakwynd", true).Single(m => m.Mob == "Lord Example").Items.Single(i => i.Item == "Shiny Mask");
        Assert.Equal(1, mask.Drops);
    }

    [Fact]
    public void A_log_that_starts_mid_visit_does_not_count_its_kills_twice()
    {
        DropStore store = Saved(("Long Crook", "2023-08-17 22:18:45")); // read from the whole log, so in the Lair
        Assert.True(store.ScanLog(Log("eqlog_Alba_oakwynd.txt", Winner[2..]), "Alba", "oakwynd")); // split off after the zone line

        DropMobRow row = store.Table("oakwynd", true).Single(m => m.Mob == "Lord Example" && m.Items.Any());
        Assert.Equal(("Lair", 1), (row.Zone, row.Items.Single(i => i.Item == "Long Crook").Drops));
    }

    [Fact]
    public void Kills_saved_twice_because_one_log_had_no_zone_count_once()
    {
        long at = Unix("2024-11-10 20:00:00");
        string path = Path.Combine(_dir, "drops.json");
        File.WriteAllText(path, new JsonObject
        {
            ["Tag"] = "abc", ["ReadRules"] = 6, ["Servers"] = new JsonArray("teek"), ["Zones"] = new JsonArray("", "Lair"), ["Mobs"] = new JsonArray("a rat"),
            ["Items"] = new JsonArray("Rat Tail", "Rat Ear"),
            ["Events"] = new JsonArray(
                new JsonArray(0, at, 0, 0, 0, -1, 0), new JsonArray(0, at, 0, 1, 0, -1, 0),                // one kill, saved twice
                new JsonArray(0, at + 60, 0, 1, 0, -1, 0), new JsonArray(0, at + 60, 0, 1, 0, -1, 0),       // two kills together
                new JsonArray(0, at + 120, 0, 0, 0, -1, 0), new JsonArray(1, at + 121, 0, 0, 0, 1, 0),                                                // only seen without a zone
                new JsonArray(1, at + 1, 0, 0, 0, 0, 0), new JsonArray(1, at + 1, 0, 1, 0, 0, 0)),         // one drop, saved twice
        }.ToJsonString());
        var store = new DropStore();
        store.SetStoragePath(path);
        Assert.True(store.ScanLog(Log("eqlog_Alba_teek.txt", "[Sun Nov 10 09:00:00 2024] You have entered Lair."), "Alba", "teek"));

        IReadOnlyList<DropMobRow> rows = store.Table("teek", false);
        Assert.Equal(4, Assert.Single(rows).Kills); // since 1.34.1 the one only seen without a zone is listed where the mob is killed
        Assert.Equal(1, rows[0].Items.Single(i => i.Item == "Rat Tail").Drops);
        Assert.Equal("Lair", rows[0].Zone);
    }

    [Fact]
    public void Items_named_after_a_coin_are_drops()
    {
        var store = new DropStore();
        store.SetZoneProvider((_, _) => "Lair");
        DateTime at = new(2026, 5, 27, 12, 0, 0, DateTimeKind.Utc);
        foreach (string item in new[] { "a Gold Plated Koshigatana", "a Silver Amulet", "2 Platinum Gem Dusted Rune", "a Copper Band", "5 platinum", "3 gold pieces" })
        {
            store.OnLine("Alba", "oakwynd", $"--Alba has looted {item} from Lord Example's corpse.--", at);
        }

        Assert.Equal(new[] { "Copper Band", "Gold Plated Koshigatana", "Platinum Gem Dusted Rune", "Silver Amulet" }, Items(store));
    }

    [Fact]
    public void Items_players_leave_on_a_corpse_are_drops_counted_once()
    {
        string[] lines =
        {
            "[Thu Aug 17 22:00:00 2023] You have entered Lair.",
            "[Thu Aug 17 22:10:00 2023] Lord Example has been slain by Alba!",
            "[Thu Aug 17 22:10:30 2023] --Alba left a Shiny Mask on Lord Example.--",
            "[Thu Aug 17 22:10:30 2023] --Alba left 2 Big Rock on Lord Example.--",
            "[Thu Aug 17 22:10:48 2023] --Brin has looted 2 Big Rock from Lord Example's corpse.--", // the same two
            "[Thu Aug 17 22:11:00 2023] --You left a Shiny Mask on Lord Example.--",                 // still the same one
            "[Thu Aug 17 22:20:00 2023] Lord Example has been slain by Alba!",
            "[Thu Aug 17 22:20:30 2023] --Alba has looted a Shiny Mask from Lord Example's corpse.--", // the next one's
            "[Thu Aug 17 22:20:31 2023] --Alba left a Wand on Fire on Lord Example.--",
        };
        var store = new DropStore();
        Assert.True(store.ScanLog(Log("eqlog_Alba_oakwynd.txt", lines), "Alba", "oakwynd"));
        Check(store);

        var live = new DropStore(); // the same lines as they come in
        live.SetZoneProvider((_, _) => "Lair");
        foreach (string line in lines.Skip(1))
        {
            live.OnLine("Alba", "oakwynd", line[27..], DateTimeOffset.FromUnixTimeSeconds(Unix($"2023-08-17 {line[12..20]}")).UtcDateTime);
        }

        Check(live);

        static void Check(DropStore store)
        {
            DropMobRow row = store.Table("oakwynd", false).Single(m => m.Mob == "Lord Example");
            Assert.Equal(2, row.Kills);
            Assert.Equal(new[] { ("Big Rock", 1), ("Shiny Mask", 2), ("Wand on Fire", 1) }, row.Items.Select(i => (i.Item, i.Drops)).Order().ToArray());
        }
    }

    [Fact]
    public void The_same_item_left_on_two_corpses_is_two_drops()
    {
        var store = new DropStore();
        Assert.True(store.ScanLog(Log("eqlog_Alba_oakwynd.txt",
            "[Thu Aug 17 22:00:00 2023] You have entered Lair.",
            "[Thu Aug 17 22:10:00 2023] Lord Example has been slain by Alba!",
            "[Thu Aug 17 22:10:20 2023] Lord Example has been slain by Alba!",
            "[Thu Aug 17 22:10:30 2023] --Brin left a Shiny Mask on Lord Example.--",
            "[Thu Aug 17 22:10:30 2023] --a Big Rock was left on Lord Example's corpse.--",
            "[Thu Aug 17 22:11:03 2023] --Brin left a Shiny Mask on Lord Example.--",
            "[Thu Aug 17 22:11:03 2023] --a Big Rock was left on Lord Example's corpse.--"), "Alba", "oakwynd"));
        Assert.All(store.Table("oakwynd", false).Single(m => m.Mob == "Lord Example").Items, i => Assert.Equal(2, i.Drops));
    }

    [Fact]
    public void What_is_not_checked_yet_is_remembered_between_starts()
    {
        DropStore store = Saved(("Shiny Mask", "2023-08-17 22:17:48"));
        string other = Log("eqlog_Cora_oakwynd.txt", "[Thu Aug 17 09:00:00 2023] You have entered Lair.");
        Assert.True(store.ScanLog(other, "Cora", "oakwynd")); // closed after the first log: saved under the new rules

        var again = new DropStore();
        again.SetStoragePath(Path.Combine(_dir, "drops.json"));
        Assert.Contains("Shiny Mask", Items(again));
        Assert.True(again.ScanLog(Log("eqlog_Alba_oakwynd.txt", Winner), "Alba", "oakwynd"));
        Assert.DoesNotContain("Shiny Mask", Items(again));
    }
}
