using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EQOverwatch.Core.Backup;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Progress;
using EQOverwatch.Core.Session;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class V1297Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqo1297-" + Guid.NewGuid().ToString("N"));

    public V1297Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Data => Path.Combine(_dir, "data");

    private string EqFolder(string name, params string[] logs)
    {
        string folder = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.Combine(folder, "Logs"));
        foreach (string log in logs)
        {
            File.WriteAllText(LogIn(folder, log), "x");
        }

        return folder;
    }

    private static string LogIn(string folder, string name) => Path.Combine(folder, "Logs", $"eqlog_{name}_teek.txt");

    private void Settings(string folder, params (string Path, bool Triggers)[] logs)
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "settings.json"), JsonSerializer.Serialize(new
        {
            EqFolderPath = folder,
            SpellsFilePath = Path.Combine(folder, "spells_us.txt"),
            WatchedLogs = logs.Select(l => new { FilePath = l.Path, IsTriggerEnabled = l.Triggers }),
        }));
    }

    private JsonNode Saved(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(Data, file)))!;

    [Fact]
    public void A_moved_folder_takes_the_settings_reading_places_and_fight_list_along()
    {
        string from = Path.Combine(_dir, "Old Gämes & 'EQ'"), to = EqFolder("New ÉQ", "Quillwick", "Bramble");
        string near = from + "2"; // another folder whose name only starts the same
        Settings(from, (LogIn(from, "Quillwick"), true), (LogIn(near, "Other"), false));
        File.WriteAllText(Path.Combine(Data, "tallies.json"), JsonSerializer.Serialize(new { Logs = new Dictionary<string, long> { [LogIn(from, "Quillwick")] = 5 } }));
        File.WriteAllText(Path.Combine(Data, "keys.json"),
            JsonSerializer.Serialize(new { Upper = LogIn(from, "A").ToUpperInvariant() + "|" + LogIn(from, "B").ToUpperInvariant(), Lines = "x\n" + LogIn(from, "C") }));
        File.WriteAllText(Path.Combine(Data, "other.json"), "{\"A\":1}");
        // long enough to be read in several pieces, with a path in each place
        var marks = Enumerable.Range(0, 30_000).ToDictionary(i => LogIn(from, "Log" + i), i => i);
        using (var zip = new GZipStream(File.Create(Path.Combine(Data, "fights.json.gz")), CompressionLevel.Fastest))
        {
            zip.Write(JsonSerializer.SerializeToUtf8Bytes(new { Marks = marks }));
        }

        Assert.Equal((1, 1), EqFolderMove.Compare(new[] { LogIn(from, "Quillwick"), LogIn(near, "Other") }, from, to));
        EqFolderMove.Request(Data, from, to);
        Assert.Null(EqFolderMove.Apply(Data)!.Error);

        JsonNode settings = Saved("settings.json");
        Assert.Equal(to, (string?)settings["EqFolderPath"]);
        Assert.Equal(Path.Combine(to, "spells_us.txt"), (string?)settings["SpellsFilePath"]);
        Assert.Equal(new[] { LogIn(to, "Quillwick"), LogIn(near, "Other") }, settings["WatchedLogs"]!.AsArray().Select(l => (string?)l!["FilePath"]));
        Assert.Equal(5, (int)Saved("tallies.json")["Logs"]![LogIn(to, "Quillwick")]!);
        Assert.Equal(LogIn(to, "A").ToUpperInvariant() + "|" + LogIn(to, "B").ToUpperInvariant(), (string?)Saved("keys.json")["Upper"]);
        Assert.Equal("x\n" + LogIn(to, "C"), (string?)Saved("keys.json")["Lines"]);
        using var unzip = new StreamReader(new GZipStream(File.OpenRead(Path.Combine(Data, "fights.json.gz")), CompressionMode.Decompress));
        Assert.Equal(marks.Keys.Select(k => k.Replace(from, to)), JsonNode.Parse(unzip.ReadToEnd())!["Marks"]!.AsObject().Select(m => m.Key));

        Assert.True(File.Exists(Path.Combine(Data, EqFolderMove.BackupFolder, "settings.json")));
        Assert.False(File.Exists(Path.Combine(Data, EqFolderMove.BackupFolder, "other.json"))); // nothing of the folder in it
        Assert.Empty(Directory.GetFiles(Data, "*.moving"));
        Assert.Null(EqFolderMove.Apply(Data)); // once
    }

    [Fact]
    public void A_move_that_fails_leaves_every_file_as_it_was()
    {
        string from = Path.Combine(_dir, "Old"), to = EqFolder("New", "Quillwick");
        Settings(from, (LogIn(from, "Quillwick"), true));
        string before = File.ReadAllText(Path.Combine(Data, "settings.json"));
        File.WriteAllText(Path.Combine(Data, "fights.json.gz"), "not a zip");

        EqFolderMove.Request(Data, from, to);

        Assert.NotNull(EqFolderMove.Apply(Data)!.Error);
        Assert.Equal(before, File.ReadAllText(Path.Combine(Data, "settings.json")));
        Assert.Equal(2, Directory.GetFiles(Data).Length);
    }

    [Fact]
    public void Characters_an_older_version_listed_twice_become_one_with_the_first_ones_choices()
    {
        string from = Path.Combine(_dir, "Old"), to = EqFolder("New", "Quillwick", "Bramble", "Newcomer");
        Settings(to, (LogIn(from, "Quillwick"), true), (LogIn(from, "Bramble"), false), (LogIn(to, "Quillwick"), false), (LogIn(to, "Bramble"), false),
            (LogIn(to, "Newcomer"), false));

        Assert.Equal(new EqFolderMoveResult(from, to, null), EqFolderMove.Apply(Data));
        Assert.Equal(new[] { (LogIn(to, "Quillwick"), true), (LogIn(to, "Bramble"), false), (LogIn(to, "Newcomer"), false) },
            Saved("settings.json")["WatchedLogs"]!.AsArray().Select(l => ((string)l!["FilePath"]!, (bool)l["IsTriggerEnabled"]!)));
    }

    [Theory]
    [InlineData("oakwynd", true)]
    [InlineData("oakwynd (1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_copied_logs_name_is_no_server(string? server, bool expected) => Assert.Equal(expected, Parsing.LogFileName.IsServerName(server));

    [Fact]
    public void Two_installs_that_both_exist_stay_two()
    {
        string first = EqFolder("One", "Quillwick"), second = EqFolder("Two", "Quillwick");
        Settings(second, (LogIn(first, "Quillwick"), true), (LogIn(second, "Quillwick"), false));

        Assert.Null(EqFolderMove.Apply(Data));
        Assert.True(EqFolderMove.LooksMoved((1, 2)));
        Assert.False(EqFolderMove.LooksMoved((1, 3)));
        Assert.False(EqFolderMove.LooksMoved((0, 0)));
    }

    [Fact]
    public void Leveling_added_again_at_each_start_is_put_right_when_loaded()
    {
        const int starts = 40;
        LevelEvent[] levels = { new(100, 2), new(200, 3) };
        ServerStretch Stretch(long start) => new("teek", new LevelingStretch("Befallen", 5, true, 600, 10, 20, start));
        var stretches = Enumerable.Repeat(Stretch(100), starts + 1).Concat(Enumerable.Repeat(Stretch(200), starts)) // 100: two characters had it
            .Concat(new[] { Stretch(300), Stretch(300), Stretch(400) });
        string file = Path.Combine(_dir, "leveling.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Version = 3,
            Levels = new Dictionary<string, IEnumerable<LevelEvent>> { ["a"] = Enumerable.Repeat(levels, starts).SelectMany(l => l), ["b"] = levels },
            Stretches = stretches,
        }));

        var store = new LevelingStore();
        store.SetStoragePath(file);

        Assert.Equal(new long[] { 100, 100, 200, 300, 300, 400 }, store.Stretches("teek").Select(s => s.Start).Order());
        Assert.Equal(levels, store.Levels("a"));
        Assert.Equal(levels, store.Levels("b"));
    }

    private string SplitLog(out DateTime keepFrom)
    {
        string log = Path.Combine(_dir, "eqlog_Quillwick_teek.txt");
        File.WriteAllText(log, string.Join("\r\n",
            "[Mon Sep 21 20:00:00 2026] You have entered Befallen.",
            "[Mon Sep 21 20:00:05 2026] You have become better at Bind Wound! (12)",
            "[Mon Sep 21 20:30:00 2026] a line",
            "[Wed Oct 14 20:00:00 2026] You have entered Crushbone.",
            "[Wed Oct 14 20:30:00 2026] a line",
            "[Thu Nov 26 20:00:00 2026] You have entered Lavastorm.",
            "[Thu Nov 26 20:20:00 2026] You have become better at Dodge! (30)") + "\r\n");
        keepFrom = new DateTime(2026, 10, 29);
        return log;
    }

    private sealed class Reader : ILogPositions
    {
        public long Offset { get; set; }

        public int Reads { get; private set; }

        public void Read(string path)
        {
            using IDisposable reading = LogCutGate.Read(path); // like a store's own scan, inside the cut
            Reads++;
            Offset = new FileInfo(path).Length;
        }

        public long ReadUpTo(string path) => Offset;

        public void CutFront(string path, long bytes) => Offset = Math.Max(0, Offset - bytes);
    }

    [Fact]
    public void Keeping_a_log_small_reads_what_was_not_read_and_moves_every_reading_place()
    {
        string log = SplitLog(out DateTime keepFrom);
        long size = new FileInfo(log).Length;
        var unread = new Reader();
        var done = new Reader { Offset = size };

        long moved = LogHousekeeper.MoveOlderThan(log, keepFrom, Path.Combine(_dir, "Archive"),
            new[] { ((ILogPositions)unread, (Action)(() => unread.Read(log))), (done, () => done.Read(log)) });

        Assert.Equal((1, 0), (unread.Reads, done.Reads));
        Assert.Equal((size - moved, size - moved), (unread.Offset, done.Offset));
        Assert.Equal(new FileInfo(log).Length, done.Offset);
    }

    [Fact]
    public void Tallies_and_leveling_do_not_count_a_shortened_log_again()
    {
        string log = SplitLog(out DateTime keepFrom);
        var leveling = new LevelingStore();
        var tallies = new LogTallyStore();
        leveling.Scan(new[] { (log, "teek") }, DateTime.UtcNow);
        tallies.Scan(new[] { (log, "Quillwick", "teek") });

        LogHousekeeper.MoveOlderThan(log, keepFrom, Path.Combine(_dir, "Archive"), new[]
        {
            ((ILogPositions)leveling, (Action)(() => throw new InvalidOperationException("read already"))),
            (tallies, () => throw new InvalidOperationException("read already")),
        });

        Assert.Equal(new FileInfo(log).Length, leveling.ReadUpTo(log));
        Assert.Equal(new FileInfo(log).Length, tallies.ReadUpTo(log));
    }

    [Fact]
    public void Progress_experience_and_played_read_the_archived_months_first()
    {
        string log = SplitLog(out DateTime keepFrom);
        List<string> whole = LogHistoryReader.Lines(log).ToList();
        IReadOnlyList<PlayedDay> played = PlaySessionStore.Days(new PlaySessionStore().For(log));
        LogHousekeeper.MoveOlderThan(log, keepFrom, Path.Combine(_dir, "Archive"));

        Assert.Equal(whole, LogHistoryReader.Lines(log));
        IReadOnlyList<string> files = ArchiveLogs.WithMonths(log);
        Assert.Equal(3, files.Count);
        Assert.Equal(log, files[^1]);
        Assert.True(ArchiveLogs.IsMonthFile(files[0]));
        Assert.False(ArchiveLogs.IsMonthFile(log));
        var store = new PlaySessionStore();
        Assert.Equal(played.Select(d => d.ToString()), PlaySessionStore.Days(files.SelectMany(f => store.For(f))).Select(d => d.ToString()));

        var skills = new List<string>();
        Assert.NotNull(LogHistoryReader.Read(log, m => m.Contains("better at", StringComparison.Ordinal), (m, _) => skills.Add(m)));
        Assert.Equal(2, skills.Count);
        Assert.True(new MobExperienceStore().ScanLog(log, "Quillwick", "teek", 10));

        File.Delete(log); // only the archive is left
        Assert.Equal(5, LogHistoryReader.Lines(log).Count());
        Assert.Null(LogHistoryReader.Read(Path.Combine(_dir, "eqlog_Nobody_teek.txt"), _ => true, (_, _) => { }));
    }

    [Fact]
    public void An_archived_month_that_got_more_of_its_log_is_not_read_again()
    {
        string month = Path.Combine(_dir, "Archive", "2026-10", "eqlog_Quillwick_teek.txt"), log = Path.Combine(_dir, "eqlog_Quillwick_teek.txt");
        DateTime mid = new(2026, 10, 15), end = new(2026, 10, 31), now = new(2026, 11, 28);
        var marks = new Dictionary<string, LogMark> { [month] = new(100, mid), [log] = new(500, now) };

        RecheckPlan plan = LogRecheck.Plan(marks, new[] { new LogFileState(month, "quillwick|teek", 180, mid, end), new LogFileState(log, "quillwick|teek", 420, end, now) });

        Assert.Empty(plan.Since);
        Assert.Equal(new LogMark(180, end), plan.Marks[month]);
        Assert.Equal(420, plan.Marks[log].Size);
    }
}
