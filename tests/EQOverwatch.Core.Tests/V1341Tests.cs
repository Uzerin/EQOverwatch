using EQOverwatch.Core.Drops;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.ResourceHunter;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.34.1: zones by their usual names, nothing dropping in non-combat zones, and kills without a zone placed.</summary>
public sealed class V1341Tests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 14, 20, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqzones-" + Guid.NewGuid().ToString("N"));

    public V1341Tests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("EQ Players Raid 5 - The Temple of Veeshan", "The Temple of Veeshan")]
    [InlineData("Example Village, 200 Guild Way, Grand Guild Hall", "Guild Hall")]
    [InlineData("Example Village, 200 Guild Way, Palatial Guild Hall", "Guild Hall")]
    [InlineData("The Acrylia Cavernss", "Acrylia Caverns")]
    [InlineData("the acrylia cavernss", "Acrylia Caverns")]
    [InlineData("The Plane of Health", "Plane of Health")]
    [InlineData("Deepest Guk: Root Garden", "Deepest Guk: Root Garden")]
    [InlineData("The Dead Hills: Heroic Adventure", "The Dead Hills: Heroic Adventure")]
    [InlineData("EQ Players Raid 5 - ", "EQ Players Raid 5 -")]
    public void Zone_lines_give_the_usual_name(string raw, string usual)
    {
        Assert.Equal(usual, ZoneNames.Clean(raw));
        Assert.Equal(usual, ZoneTracker.ParseZone($"You have entered {raw}."));
    }

    [Theory]
    [InlineData("The Plane of Knowledge", true)]
    [InlineData("Example Village, 200 Guild Way, Grand Guild Hall", true)]
    [InlineData("the bazaar", true)]
    [InlineData("The Plane of Tranquility: Defending Knowledge", false)]
    [InlineData("The Plane of Fear", false)]
    [InlineData("", false)]
    public void Non_combat_zones_are_known(string zone, bool safe) => Assert.Equal(safe, ZoneNames.IsNonCombat(zone));

    private static DropStore Drops(Func<string> zone)
    {
        var store = new DropStore();
        store.SetZoneProvider((_, _) => zone());
        store.SetPlayerProbe(name => name is "Ream" or "Jannder");
        return store;
    }

    private static void Kill(DropStore store, string mob, int second)
    {
        store.OnLine("Ream", "frostreaver", $"{mob} was slain by Jannder!", T0.AddSeconds(second));
        store.OnLine("Ream", "frostreaver", $"--Jannder has looted an Orc Scalp from {mob}'s corpse.--", T0.AddSeconds(second + 2));
    }

    [Fact]
    public void A_kill_logged_in_a_non_combat_zone_goes_where_the_mob_is_killed()
    {
        string path = Path.Combine(_dir, "drops.json");
        string zone = "Crushbone";
        DropStore store = Drops(() => zone);
        store.SetStoragePath(path);
        Kill(store, "orc pawn", 0);
        zone = "The Plane of Knowledge";
        Kill(store, "orc pawn", 60);
        Kill(store, "a heart spider", 120);
        Kill(store, "Someone Unknown", 180);
        store.Flush();

        string json = File.ReadAllText(path);
        Assert.DoesNotContain("Plane of Knowledge", json, StringComparison.Ordinal);
        IReadOnlyList<DropMobRow> rows = Rows(store);
        Assert.Equal(2, Assert.Single(rows, r => r.Mob == "orc pawn").Kills);
        Assert.Equal("Crushbone", rows.Single(r => r.Mob == "orc pawn").Zone);
        Assert.Equal("The City of Guk", rows.Single(r => r.Mob == "a heart spider").Zone);
        Assert.Equal(string.Empty, rows.Single(r => r.Mob == "Someone Unknown").Zone);
    }

    [Fact]
    public void Saved_drops_get_the_usual_names_and_nothing_is_lost()
    {
        string path = Path.Combine(_dir, "drops.json");
        string zone = "Acrylia Caverns";
        DropStore store = Drops(() => zone);
        store.SetStoragePath(path);
        Kill(store, "a grimling", 0);
        zone = "Crushbone";
        Kill(store, "a grimling", 60);
        zone = "Oggok";
        Kill(store, "an ogre", 120);
        zone = "Kelethin";
        Kill(store, "an ogre", 180);
        store.Flush();
        // as 1.34.0 saved them
        File.WriteAllText(path, File.ReadAllText(path).Replace("Crushbone", "The Acrylia Cavernss").Replace("Kelethin", "The Nexus"));

        DropStore again = Drops(() => zone);
        again.SetStoragePath(path);
        again.Flush();

        IReadOnlyList<DropMobRow> rows = Rows(again);
        Assert.Equal(("Acrylia Caverns", 2), (Assert.Single(rows, r => r.Mob == "a grimling").Zone, rows.Single(r => r.Mob == "a grimling").Kills));
        Assert.Equal(("Oggok", 2), (Assert.Single(rows, r => r.Mob == "an ogre").Zone, rows.Single(r => r.Mob == "an ogre").Kills));
        string json = File.ReadAllText(path);
        Assert.DoesNotContain("Cavernss", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Nexus", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Saved_boss_fights_lose_a_zone_nothing_is_fought_in()
    {
        string path = Path.Combine(_dir, "bosshistory.json");
        File.WriteAllText(path, """
            [{"Boss":"Vulak`Aerr","Start":"2026-11-14T20:00:00","Seconds":90,"Damage":1000,"Players":5,"Deaths":0,"Killed":true,"Zone":"EQ Players Raid 5 - The Temple of Veeshan"},
             {"Boss":"a rat","Start":"2026-11-14T21:00:00","Seconds":90,"Damage":1000,"Players":5,"Deaths":0,"Killed":true,"Zone":"The Bazaar"}]
            """);
        var store = new BossHistoryStore();
        store.SetStoragePath(path);
        Assert.Equal("The Temple of Veeshan", store.Fights().Single(f => f.Boss == "Vulak`Aerr").Zone);
        Assert.Null(store.Fights().Single(f => f.Boss == "a rat").Zone);
        Assert.Equal(0, store.FillZones(_ => "Guild Lobby"));
    }

    [Fact]
    public void A_players_death_and_an_emote_are_no_kills()
    {
        Assert.True(DeathLines.IsPlayerDeath("Bonker has been slain by Trakanon!", T0));
        Assert.False(DeathLines.IsPlayerDeath("Bonker has been slain by Trakanon!", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc))); // mobs had it too
        Assert.False(DeathLines.IsPlayerDeath("A heart spider has been slain by Jannder!", T0));
        Assert.False(DeathLines.IsPlayerDeath("Trakanon was slain by Jannder!", T0));
        Assert.False(CombatLineParser.TryParse("[Sat Nov 14 20:00:00 2026] :~ Bonker hits a rat for 500 points of damage.", T0, "Ream", out _));

        string path = Path.Combine(_dir, "drops.json");
        DropStore store = Drops(() => "Old Sebilis");
        store.SetStoragePath(path);
        foreach (string line in new[]
                 {
                     "Bonker has been slain by Trakanon!", ":~ Bonker has been slain by a rat!", ":Bonker was slain by Jannder!", "Trakanon was slain by Jannder!",
                 })
        {
            store.OnLine("Ream", "frostreaver", line, T0);
        }

        Assert.Equal(new[] { ("Trakanon", 1) }, SavedKills(store, path));
    }

    [Fact]
    public void Reading_the_logs_again_takes_out_the_deaths_counted_as_kills()
    {
        string path = Path.Combine(_dir, "drops.json"), log = Path.Combine(_dir, "eqlog_Ream_frostreaver.txt");
        string Line(int second, string message) =>
            $"[{T0.AddSeconds(second).ToLocalTime().ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] {message}";
        File.WriteAllLines(log, new[]
        {
            Line(0, "You have entered Old Sebilis."), Line(10, "Bonker has been slain by Trakanon!"), Line(60, "Trakanon was slain by Jannder!"),
            Line(62, "--Jannder has looted a Trakanon Tooth from Trakanon's corpse.--"),
        });
        long At(int second) => new DateTimeOffset(T0.AddSeconds(second)).ToUnixTimeSeconds();
        // as 1.34.0 saved it, with a death of the same name from a log that is gone, and an emote on another server
        File.WriteAllText(path, $$"""
            {"Tag":"abc","ReadRules":7,"Scanned":["Ream|frostreaver"],"Servers":["frostreaver","teek"],"Zones":["Old Sebilis"],"Mobs":["Bonker","Trakanon",":Bonker"],"Items":["Trakanon Tooth"],
             "Events":[[0,{{At(10)}},0,0,0,-1,0],[0,{{At(-9000)}},0,0,0,-1,0],[0,{{At(60)}},0,0,1,-1,0],[1,{{At(62)}},0,0,1,0,0],[0,{{At(5)}},1,0,2,-1,0]],
             "Uploads":[{"Server":"frostreaver","At":{{At(100)}},"Through":{{At(62)}}},{"Server":"teek","At":{{At(100)}},"Through":{{At(62)}}},{"Server":"mischief","At":{{At(100)}},"Through":{{At(62)}}}]}
            """);

        DropStore store = Drops(() => "Old Sebilis");
        store.SetStoragePath(path);
        Assert.False(store.IsScanned("Ream", "frostreaver")); // read again once
        Assert.False(store.ReplacesUploads("frostreaver"));
        Assert.True(store.ReplacesUploads("teek"));
        Assert.True(store.ScanLog(log, "Ream", "frostreaver"));

        Assert.Equal(new[] { ("Bonker", 1), ("Trakanon", 1) }, SavedKills(store, path)); // Bonker's other one is in no log any more
        IReadOnlyList<DropMobRow> rows = Rows(store);
        Assert.Equal((1, 1), (rows.Single(r => r.Mob == "Trakanon").Kills, rows.Single(r => r.Mob == "Trakanon").Items.Single().Drops));
        Assert.True(store.ReplacesUploads("frostreaver")); // the shared copy is corrected too
        Assert.False(store.ReplacesUploads("mischief"));
    }

    [Fact]
    public void A_placed_drop_read_again_without_a_zone_is_not_new()
    {
        string path = Path.Combine(_dir, "drops.json"), log = Path.Combine(_dir, "eqlog_Ream_frostreaver.txt");
        string stamp = T0.ToLocalTime().ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllLines(log, new[]
        {
            $"[{stamp}] a heart spider was slain by Jannder!", $"[{stamp}] --Jannder has looted a Spider Heart from a heart spider's corpse.--",
        });
        long at = new DateTimeOffset(T0).ToUnixTimeSeconds();
        File.WriteAllText(path, $$"""
            {"Tag":"abc","ReadRules":7,"Servers":["frostreaver"],"Zones":[""],"Mobs":["a heart spider"],"Items":["Spider Heart"],
             "Events":[[0,{{at}},0,0,0,-1,0],[1,{{at}},0,0,0,0,0]],"Uploads":[{"Server":"frostreaver","At":{{at + 9000}},"Through":{{at + 9000}}}]}
            """);
        DropStore store = Drops(() => string.Empty);
        store.SetStoragePath(path);
        Assert.True(store.ScanLog(log, "Ream", "frostreaver"));
        DropMobRow row = Assert.Single(Rows(store));
        Assert.Equal(("The City of Guk", 1, 1), (row.Zone, row.Kills, row.Items.Single().Drops));
        Assert.False(store.UploadsAll("frostreaver"));
    }

    [Fact]
    public void A_bonus_with_unknown_words_is_unknown_until_someone_knows_it()
    {
        const string line = "This land is saturated with unstable magic, doing something new here.";
        var store = new ResourceHunterStore();
        store.OnLine("Ream", "frostreaver", "You have entered Old Sebilis.", T0);
        store.OnLine("Ream", "frostreaver", line, T0);
        Assert.Equal(ResourceBonus.Unknown, store.TodayIn("frostreaver", "Old Sebilis", T0) is null
            ? Assert.Single(store.Today("frostreaver", T0)).Bonus : ResourceBonus.None);
        Assert.Empty(store.Unshared("frostreaver", T0));

        store.OnLine("Ream", "frostreaver", "This land is saturated with unstable magic, multiplying the coin that may be found here.", T0);
        store.OnLine("Ream", "frostreaver", line, T0);
        Assert.Equal(ResourceBonus.Coin, store.TodayIn("frostreaver", "Old Sebilis", T0)!.Bonus);
        Assert.Single(store.Unshared("frostreaver", T0));
    }

    [Fact]
    public void Timers_pause_in_a_guilds_own_hall()
    {
        Assert.True(TimerPauseService.IsDefaultSafeZone("Example Village, 200 Guild Way, Grand Guild Hall"));
        Assert.False(TimerPauseService.IsDefaultSafeZone("The Plane of Tranquility")); // buffs run there
    }

    [Fact]
    public void Non_combat_zones_are_not_ranked_for_leveling()
    {
        LevelingStretch In(string zone) => new(zone, 30, false, 3600, 10, 20, 1_700_000_000);
        Assert.Equal("oasis of marr", Assert.Single(LevelingRanking.Rows(new[] { In("The Bazaar"), In("Oasis of Marr") }, "you")).Zone, ignoreCase: true);
    }

    // Every mob with saved kills (the table lists only those that dropped something).
    private static (string Mob, int Kills)[] SavedKills(DropStore store, string path)
    {
        store.Flush();
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        return file.RootElement.GetProperty("Events").EnumerateArray().Where(e => e[0].GetInt32() == 0)
            .GroupBy(e => file.RootElement.GetProperty("Mobs")[e[4].GetInt32()].GetString()!)
            .Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<DropMobRow> Rows(DropStore store) => store.Table("frostreaver", includeImported: false);
}
