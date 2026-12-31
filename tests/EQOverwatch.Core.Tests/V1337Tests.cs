using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.33.7: a kill's experience is shared by the whole group, mercenaries included.</summary>
public class V1337Tests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 20, 0, 0);

    private static string Stamp(int second, string text) =>
        $"[{T0.AddSeconds(second).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {text}";

    private static string[] Log() => new[]
    {
        Stamp(0, "You have gained a level! Welcome to level 78!"),
        Stamp(1, "You have entered Fortress Mechanotus."),
        Stamp(2, "You have joined the group."),
        Stamp(2, "You are now the leader of your group."),
        Stamp(2, "Brannoc has joined the group."),
        Stamp(60, "You gain party experience! (0.424%)"),
        Stamp(60, "You have slain a clockwork!"),
        Stamp(120, "You gain party experience! (0.424%)"),
        Stamp(121, "Mercbran has joined the group."),
        Stamp(121, "Mercalba has joined the group."),
        Stamp(180, "You gain party experience! (0.258%)"),
        Stamp(240, "You gain party experience! (0.258%)"),
    };

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1.2665)]
    [InlineData(3, 1.5647)]
    [InlineData(4, 2.0814)]
    [InlineData(5, 2.6068)]
    [InlineData(6, 2.6068)]
    [InlineData(0, 2.6068)] // not known: a full group
    public void A_group_kill_counts_for_what_it_gives_alone(int size, double factor) => Assert.Equal(factor, GroupShare.ToAlone(size), 4);

    [Fact]
    public void A_stretch_keeps_what_its_kills_give_alone_and_the_next_scan_knows_the_group()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1337").FullName;
        try
        {
            string log = Path.Combine(folder, "eqlog_Alba_vaniki.txt");
            File.WriteAllText(log, string.Join("\r\n", Log()) + "\r\n");
            (IReadOnlyList<LevelingStretch> found, LevelingScanState state) = LevelingScanner.ScanLog(log, null);
            LevelingStretch stretch = Assert.Single(found);
            Assert.Equal(1.364, stretch.Xp, 4);
            Assert.Equal(4 * 0.537, stretch.Alone, 3);

            File.AppendAllText(log, Stamp(300, "You gain party experience! (0.258%)") + "\r\n" + Stamp(420, "You gain party experience! (0.258%)") + "\r\n");
            LevelingScanState kept = JsonSerializer.Deserialize<LevelingScanState>(JsonSerializer.Serialize(state))!;
            Assert.Equal(2 * 0.537, Assert.Single(LevelingScanner.ScanLog(log, kept).Stretches).Alone, 3);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Older_stretches_get_their_group_size_once_and_are_sent_again_once_the_service_takes_it()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1337").FullName;
        try
        {
            string log = Path.Combine(folder, "eqlog_Alba_vaniki.txt"), file = Path.Combine(folder, "leveling.json");
            File.WriteAllText(log, string.Join("\r\n", Log()) + "\r\n");
            var old = LevelingScanner.ScanLog(log, null);
            LevelingStretch before = old.Stretches[0] with { Alone = 0 };
            var gone = new LevelingStretch("Befallen", 10, true, 600, 10, 20, before.Start - 90_000);
            File.WriteAllText(file, JsonSerializer.Serialize(new
            {
                Version = 3, LessonChecked = true, Logs = new Dictionary<string, object> { [log] = old.State with { Group = null } },
                Stretches = new[] { new ServerStretch("vaniki", gone), new ServerStretch("vaniki", before) },
                SharedThrough = new Dictionary<string, long> { ["vaniki"] = before.Start },
            }));
            var store = new LevelingStore();
            store.SetStoragePath(file);
            store.ShareSizes(); // too early: they aren't worked out yet
            Assert.Empty(store.Unshared("vaniki"));
            Assert.Equal(1, store.AddGroupSizes(new[] { (log, "vaniki") }));
            Assert.Equal(0, store.AddGroupSizes(new[] { (log, "vaniki") }));

            var again = new LevelingStore();
            again.SetStoragePath(file);
            Assert.Equal(0, again.AddGroupSizes(new[] { (log, "vaniki") }));
            Assert.Equal(new[] { 0, 2.148 }, again.Stretches("vaniki").Select(s => Math.Round(s.Alone, 3)));
            Assert.Equal(before.Xp, again.Stretches("vaniki")[1].Xp);
            Assert.Equal(26.068, again.Stretches("vaniki")[0].XpAlone, 3); // its log is gone: a full group
            Assert.Empty(again.Unshared("vaniki"));
            again.ShareSizes();
            Assert.Equal(2, again.Unshared("vaniki").Count);
            again.MarkShared("vaniki", before.Start);
            again.ShareSizes();
            Assert.Empty(again.Unshared("vaniki"));

            File.AppendAllText(log, Stamp(300, "You gain party experience! (0.258%)") + "\r\n" + Stamp(420, "You gain party experience! (0.258%)") + "\r\n");
            again.Scan(new[] { (log, "vaniki") }, DateTime.UtcNow);
            Assert.Equal(1.074, again.Stretches("vaniki")[^1].Alone, 3); // the group was carried over too
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Zones_rank_by_solo_value_but_show_the_rate_earned()
    {
        var rows = new List<LevelingRow>();
        for (int p = 1; p <= 3; p++)
        {
            rows.Add(new LevelingRow("Alone Woods", 51, false, "p" + p, 7200, 40, 100, Server: "teek"));
            rows.Add(new LevelingRow("Group Keep", 51, true, "p" + p, 7200, 30, 100, Server: "teek", Alone: 30 * GroupShare.ToAlone(2)));
            rows.Add(new LevelingRow("Raid Hall", 51, true, "p" + p, 7200, 20, 100, Server: "teek")); // size not known
        }

        Assert.Equal(new[] { "Raid Hall", "Alone Woods", "Group Keep" }, LevelingRanking.RankPooled(rows, 51, LevelingMode.Exp).Select(r => r.Zone));
        Assert.Equal(new[] { ("Alone Woods", 20.0), ("Group Keep", 15.0), ("Raid Hall", 10.0) },
            LevelingRanking.Rank(rows, 51, LevelingMode.Exp).Select(r => (r.Zone, Math.Round(r.XpPerHour, 6))));

        // Solo and group play of one player in a zone is one player's play.
        LevelingRow Play(bool group) => new("Kael Drakkel", 51, group, "you", 3600, 10, 50, Server: "teek");
        Assert.Equal((1, 2.0, 10.0), LevelingRanking.Rank(new[] { Play(false), Play(true) }, 51, LevelingMode.Exp).Select(r => (r.Players, r.Hours, r.XpPerHour)).Single());
    }

    [Fact]
    public void The_solo_value_is_shared_and_read_back()
    {
        byte[] gz = HttpLevelingService.Pack(new[] { new LevelingStretch("Chardok", 57, true, 600, 3.5, 12, 1_790_000_000, Alone: 7.25) });
        using var reader = new StreamReader(new GZipStream(new MemoryStream(gz), CompressionMode.Decompress));
        Assert.Contains("\"e\":7.25", reader.ReadToEnd());
        SharedLeveling shared = HttpLevelingService.Parse("{\"rows\":[{\"z\":\"Chardok\",\"b\":56,\"g\":1,\"p\":2,\"s\":7200,\"x\":90.5,\"k\":80,\"e\":200}],\"players\":1,\"sizes\":true}");
        Assert.True(shared.Sizes);
        Assert.Equal(200, Assert.Single(shared.Rows).XpAlone);
        Assert.False(HttpLevelingService.Parse("{\"rows\":[],\"players\":0}").Sizes);
    }

    [Fact]
    public void A_mercenary_coming_or_going_is_no_bonus()
    {
        var store = new MobExperienceStore();
        store.SetLevelProvider((_, _) => 78);
        var ratios = new List<double>();
        store.LiveKill += (ratio, _, _) => ratios.Add(Math.Round(ratio, 3));
        DateTime t = T0;
        void All(string text)
        {
            store.OnLine("Alba", "vaniki", text, t);
            store.OnLine("Brannoc", "vaniki", text, t);
        }

        void Kill(double percent)
        {
            t = t.AddMinutes(1);
            All("A clockwork glares at you threateningly -- looks kind of dangerous. (Lvl: 77)");
            t = t.AddSeconds(20);
            All($"You gain party experience! ({percent.ToString("0.000", CultureInfo.InvariantCulture)}%)");
            store.OnLine("Alba", "vaniki", "You have slain a clockwork!", t);
            store.OnLine("Brannoc", "vaniki", "A clockwork was slain by Alba!", t);
            t = t.AddSeconds(20);
            All("You are thirsty.");
        }

        void Group(string text) => All(text);
        All("You have entered Fortress Mechanotus.");
        store.OnLine("Alba", "vaniki", "You have joined the group.", t);
        store.OnLine("Alba", "vaniki", "You are now the leader of your group.", t);
        store.OnLine("Alba", "vaniki", "Brannoc has joined the group.", t);
        store.OnLine("Brannoc", "vaniki", "You have joined the group.", t); // its own log doesn't say who was in it
        Group("Corvin has joined the group.");
        Group("Mercalba has joined the group.");
        Group("Mercbran has joined the group.");
        Kill(0.206);
        Group("Merccorv has joined the group."); // the sixth: nothing changes
        Kill(0.206);
        Assert.Equal(new[] { 1.0 }, ratios);
        Group("Merccorv has left the group.");
        Group("Mercbran has left the group.");
        Kill(0.258); // four now: more, but not a bonus
        Assert.Equal(new[] { 1.0 }, ratios);
        Kill(0.516); // twice the usual for four is
        Assert.Equal(new[] { 1.0, 2.0 }, ratios);
    }

    [Fact]
    public void Kills_after_a_death_under_the_lesson_are_put_right_once()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1337").FullName;
        try
        {
            string log = Path.Combine(folder, "eqlog_Alba_vaniki.txt"), path = Path.Combine(folder, "leveling.json");
            File.WriteAllLines(log, new[]
            {
                Stamp(0, "You have entered Valdeholm."), Stamp(1, LessonClock.LandedLine), Stamp(10, "You have been slain by a giant!"),
                Stamp(40, "You regain some experience from resurrection. (8.169%)"),
                Stamp(60, "You have slain a giant!"), Stamp(60, "You gain party experience! (0.960%)"),
                Stamp(120, "You have slain a giant!"), Stamp(120, "You gain party experience! (0.960%)"),
            });
            IReadOnlyList<LessonHistory.Gain> gains = LessonHistory.Gains(log);
            Assert.All(gains, g => Assert.Equal((0.96, 0.48, 0.96), (g.Xp, g.Normal, g.Before)));

            long start = new DateTimeOffset(DateTime.SpecifyKind(gains[0].Time, DateTimeKind.Local)).ToUnixTimeSeconds();
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                Version = 3, LessonChecked = true, SizesChecked = true,
                Logs = new Dictionary<string, object> { [log] = new LevelingScanState(new FileInfo(log).Length, "Valdeholm", 76, 0, 0) },
                Stretches = new[] { new ServerStretch("vaniki", new LevelingStretch("Valdeholm", 76, true, 60, 1.92, 2, start, 0, 0)) },
                SharedThrough = new Dictionary<string, long> { ["vaniki"] = start },
            }));
            var store = new LevelingStore();
            store.SetStoragePath(path);
            store.CorrectLessons(new[] { (log, "vaniki") });
            LevelingStretch put = Assert.Single(store.Stretches("vaniki"));
            Assert.Equal((0.96, Math.Round(0.96 * GroupShare.FullFactor, 2)), (put.Xp, Math.Round(put.Alone, 2)));
            Assert.Empty(store.Resend); // nothing is taken down: it goes up again with the group sizes

            store = new LevelingStore();
            store.SetStoragePath(path);
            Assert.Empty(store.CorrectLessons(new[] { (log, "vaniki") }));

            var mobs = new MobExperienceStore();
            Assert.True(mobs.ScanLog(log, "Alba", "vaniki", 76));
            Assert.Equal(0.96, Assert.Single(mobs.Rows("Alba", "vaniki")).TotalPercent, 4);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Kills_are_kept_by_zone_as_a_full_group_would_get_them()
    {
        var store = new MobExperienceStore();
        store.SetLevelProvider((_, _) => 79);
        DateTime t = new(2026, 12, 28, 18, 0, 0, DateTimeKind.Utc);
        void Kill(string xp)
        {
            t = t.AddSeconds(30);
            store.OnLine("Alba", "vaniki", "You have slain a steamwork mender!", t);
            store.OnLine("Alba", "vaniki", xp, t);
            store.OnLine("Alba", "vaniki", "You are thirsty.", t.AddSeconds(5));
        }

        store.OnLine("Alba", "vaniki", "You have entered Fortress Mechanotus.", t);
        Kill("You gain experience! (0.537%)"); // alone
        Kill("You gain party experience! (0.206%)"); // a group of unknown size counts as full
        store.OnLine("Alba", "vaniki", "You have entered The Feerrott.", t);
        Kill("You gain party experience! (0.420%)");

        Assert.Equal((3, 1.163), store.Rows("Alba", "vaniki").Select(r => (r.Kills, Math.Round(r.TotalPercent, 3))).Single());
        Assert.Equal(new[] { (2, 0.412), (1, 0.42) }, store.ZoneRows("Alba", "vaniki").OrderByDescending(r => r.Kills).Select(r => (r.Kills, Math.Round(r.FullGroupPercent, 3))));
        Assert.Contains(store.ZoneRows("Alba", "vaniki"), r => Core.Maps.ZoneVersions.CanBe(r.Zone, "Feerrott, the Dream"));
        Assert.True(Core.Maps.ZoneVersions.CanBe("fortress mechanotus", "Fortress Mechanotus"));
        Assert.False(Core.Maps.ZoneVersions.CanBe("fortress mechanotus", "Meldrath's Majestic Mansion"));
    }

    [Fact]
    public void An_ability_made_for_one_spell_line_lengthens_it()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1337").FullName;
        try
        {
            // The columns of the game's own row for Thief's Eyes: group 132, line 164, the effects last.
            string[] c = Enumerable.Repeat("0", 166).ToArray();
            (c[0], c[1], c[11], c[12], c[28], c[84], c[85], c[132], c[164]) = ("8001", "Thief's Eyes", "3", "10", "1", "-1", "8001", "108001", "100090260");
            for (int i = 36; i < 52; i++)
            {
                c[i] = i == 44 ? "68" : "255";
            }

            c[165] = "1|10|0|0|100|0";
            string path = Path.Combine(folder, "spells_us.txt");
            File.WriteAllText(path, string.Join('^', c) + "\r\n");
            File.WriteAllText(Path.Combine(folder, "spells_us_str.txt"), "8001^^^You begin to see the weaknesses in your opponents.^'s eyes gleam.^Your battle sense falters.^\r\n");
            var spells = new Core.Spells.SpellDatabaseService();
            spells.Load(path);
            Core.Spells.SpellInfo eyes = spells.Database.FindById(8001)!;
            Assert.Equal((108001, 100090260, 60), (eyes.SpellGroup, eyes.SpellLine, eyes.BaseDurationSeconds));
            var aas = Core.Spells.AaDurations.For(new Dictionary<string, int> { ["Improved Thief's Eyes"] = 1 });
            Assert.Equal(72, Core.Spells.DurationCalculator.Seconds(eyes, 8, new Core.Spells.DurationProfile(null, null, 0, aas), spells.Database));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void An_ability_that_changes_its_name_with_its_rank_is_listed_once()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1337").FullName;
        try
        {
            DateTime t = new(2026, 12, 28, 18, 0, 0, DateTimeKind.Utc);
            string path = Path.Combine(folder, "progress.json");
            var store = new Core.Progress.ProgressStore(t.AddDays(-1));
            store.SetStoragePath(path);
            void Gain(string name) => store.OnLine("Alba", "vaniki", $"You have gained the ability \"{name}\" at a cost of 0 ability points.", t = t.AddSeconds(1));
            void Up(string name, int rank, int cost = 0) => store.OnLine("Alba", "vaniki", $"You have improved {name} {rank} at a cost of {cost} ability points.", t = t.AddSeconds(1));
            string Rows() => string.Join(", ", store.Aas("Alba", "vaniki").Select(a => $"{a.Name}={a.Rank}/{a.Points}"));
            Gain("Item: Lesser Expanding Mind I");
            Up("Item: Lesser Expanding Mind II", 2);
            Up("Item: Lesser Expanding Mind II", 3);
            Up("Item: Koadic's Expansive Mind", 5);
            Up("Item: Lesser Expanding Mind V", 6);
            Gain("Item: Disable Item Abilities"); // can come in the middle of another one's ranks
            Up("Item: Expanding Mind I", 12);
            Gain("Item: Brand New Thing"); // not one of the known ones: the ranks follow each other
            Up("Item: Even Newer Thing I", 2);
            Up("Item: Even Newer Thing II", 3);
            Gain("Envenomed Blades: Disabled");
            Up("Envenomed Blades: Enabled", 2, 3);
            Up("Combat Fury", 3, 6);
            Up("Combat Stability", 4, 6);
            const string Joined = "Combat Fury=3/6, Combat Stability=4/6, Envenomed Blades: Enabled=2/3, Item: Disable Item Abilities=1/0, "
                + "Item: Even Newer Thing II=3/0, Item: Expanding Mind I=12/0";
            Assert.Equal(Joined, Rows());

            // Saved by an older version, a row for each name.
            store.Flush();
            string saved = File.ReadAllText(path);
            int at = saved.IndexOf("\"Item: Expanding Mind I\"", StringComparison.Ordinal);
            Assert.True(at > 0);
            File.WriteAllText(path, saved.Insert(at, "\"Item: Maelin\\u0027s Meditation\":{\"Rank\":8,\"Points\":1,\"Time\":1},\"Envenomed Blades: Disabled\":{\"Rank\":1,\"Points\":0,\"Time\":1},"));
            store = new Core.Progress.ProgressStore(t.AddDays(-1));
            store.SetStoragePath(path);
            Assert.Equal(Joined.Replace("Mind I=12/0", "Mind I=12/1"), Rows());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Usual_amounts_from_before_mercenaries_counted_are_read_again()
    {
        string folder = Directory.CreateTempSubdirectory("eqo1337").FullName;
        try
        {
            string path = Path.Combine(folder, "mobexperience.json");
            const string saved = "\"NoRewards\":true,\"Scanned\":[\"vaniki|Alba\"],\"UsualScanned\":[\"vaniki|Alba\"]}";
            File.WriteAllText(path, "{" + saved);
            var store = new MobExperienceStore();
            store.SetStoragePath(path);
            Assert.False(store.IsScanned("Alba", "vaniki"));
            File.WriteAllText(path, "{\"MercenariesCounted\":true,\"ByZone\":true,\"ByDay\":true,\"ByKill\":true,\"LevelsAndPotions\":true,\"LevelUps\":true," + saved);
            store = new MobExperienceStore();
            store.SetStoragePath(path);
            Assert.True(store.IsScanned("Alba", "vaniki"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
