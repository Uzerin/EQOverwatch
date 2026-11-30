using System.Globalization;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Session;
using Xunit;

namespace EQOverwatch.Core.Tests;

[Collection("CharacterAliases")]
public sealed class V1_3_0Tests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 20, 18, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqv130-" + Guid.NewGuid().ToString("N"));

    public V1_3_0Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static string Line(DateTime time, string message) =>
        "[" + time.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;

    private string Write(string name, IEnumerable<string> lines)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    /// <summary>A raid night as one character saw it: its own "You" lines and the raid's lines, one per second.</summary>
    private static List<string> Night(string you, int count) =>
        Enumerable.Range(0, count)
            .Select(i => i % 2 == 0
                ? Line(T0.AddSeconds(i), $"Longrange hits a frost giant for {i} points of damage.")
                : Line(T0.AddSeconds(i), $"You {you} a frost giant for {i} points of damage."))
            .ToList();

    [Fact]
    public void A_renamed_copy_of_a_log_is_a_duplicate_but_a_box_in_the_same_raid_is_not()
    {
        List<string> main = Night("hit", 8000);
        string original = Write("eqlog_Abundance_oakwynd.txt", main);
        string copy = Write("eqlog_Brakaeth_oakwynd.txt", main.Take(6000));
        string box = Write("eqlog_Stacktwo_oakwynd.txt", Night("bash", 8000)); // the raid's lines, but its own differ
        string elsewhere = Write("eqlog_Garia_vaniki.txt", main.Take(6000)); // another server is never compared

        IReadOnlyList<DuplicateLog> found = DuplicateLogFinder.Find(new[]
        {
            (original, "Abundance", "oakwynd"), (copy, "Brakaeth", "oakwynd"), (box, "Stacktwo", "oakwynd"), (elsewhere, "Garia", "vaniki"),
        });

        DuplicateLog dup = Assert.Single(found);
        Assert.Equal(copy, dup.Path);
        Assert.Equal("Abundance", dup.OfCharacter);
        Assert.Equal(6000, dup.Lines);
        Assert.True(dup.Share >= DuplicateLogFinder.MinShare);
    }

    [Fact]
    public void Two_identical_logs_keep_one_as_the_original_and_tiny_logs_are_never_duplicates()
    {
        List<string> main = Night("hit", 4000);
        string a = Write("eqlog_Ream_oakwynd.txt", main);
        string b = Write("eqlog_Drimal_oakwynd.txt", main);
        string tiny = Write("eqlog_Kolur_oakwynd.txt", main.Take(100));

        IReadOnlyList<DuplicateLog> found = DuplicateLogFinder.Find(new[] { (a, "Ream", "oakwynd"), (b, "Drimal", "oakwynd"), (tiny, "Kolur", "oakwynd") });

        DuplicateLog dup = Assert.Single(found);
        Assert.NotEqual(tiny, dup.Path);
    }

    [Fact]
    public void Same_as_links_follow_to_the_original_character()
    {
        try
        {
            CharacterAliases.Set(new[] { ("Zedvthree", "oakwynd", "Zedvtwo"), ("Zedvtwo", "oakwynd", "Zedvone"), ("Zedvloop", "oakwynd", "Zedvloop") });
            Assert.Equal("Zedvone", CharacterAliases.Resolve("Zedvthree", "oakwynd"));
            Assert.Equal("Zedvthree", CharacterAliases.Resolve("Zedvthree", "vaniki")); // same server only
            Assert.Equal("Zedvloop", CharacterAliases.Resolve("Zedvloop", "oakwynd"));
            Assert.Equal("Zedvone", CharacterAliases.ForLog(Path.Combine(_dir, "eqlog_Zedvtwo_oakwynd.txt")));
        }
        finally
        {
            CharacterAliases.Set(Array.Empty<(string, string, string)>());
        }
    }

    [Fact]
    public void Play_sessions_end_after_five_quiet_minutes_and_are_read_again_only_from_where_they_stopped()
    {
        string path = Write("eqlog_Oodles_frostreaver.txt", new[]
        {
            Line(T0, "You have entered the Plane of Fear."),
            Line(T0.AddMinutes(4), "You hit a dracoliche."),
            Line(T0.AddMinutes(30), "You have entered Thurgadin."), // a new session: 26 quiet minutes
            Line(T0.AddMinutes(33), "You sit down."),
        });
        string saved = Path.Combine(_dir, "play.json");
        var store = new PlaySessionStore();
        store.SetStoragePath(saved);

        Assert.Equal(
            new[] { new PlaySession(T0, T0.AddMinutes(4)), new PlaySession(T0.AddMinutes(30), T0.AddMinutes(33)) },
            store.For(path));

        File.AppendAllLines(path, new[] { Line(T0.AddMinutes(36), "You stand up.") });
        var reopened = new PlaySessionStore();
        reopened.SetStoragePath(saved);
        Assert.Equal(new PlaySession(T0.AddMinutes(30), T0.AddMinutes(36)), reopened.For(path)[^1]);
    }

    [Fact]
    public void Played_days_are_newest_first_split_at_midnight_and_skip_quick_log_ins()
    {
        DateTime night = new(2026, 11, 20, 23, 0, 0);
        IReadOnlyList<PlayedDay> days = PlaySessionStore.Days(new[]
        {
            new PlaySession(new DateTime(2026, 11, 18, 19, 0, 0), new DateTime(2026, 11, 18, 19, 1, 0)), // under 2 minutes
            new PlaySession(night, night.AddHours(2)),
            new PlaySession(night.AddMinutes(30), night.AddMinutes(90)), // another log of the same character: joined
            new PlaySession(new DateTime(2026, 11, 19, 18, 0, 0), new DateTime(2026, 11, 19, 21, 30, 0)),
        });

        Assert.Equal(new[] { new DateTime(2026, 11, 21), new DateTime(2026, 11, 20), new DateTime(2026, 11, 19) }, days.Select(d => d.Date));
        Assert.Equal(TimeSpan.FromHours(1), days[0].Played);
        Assert.Equal(TimeSpan.FromHours(1), days[1].Played);
        Assert.Equal((23 / 24.0, 1.0), days[1].Parts.Single());
        Assert.Equal("6:00 PM – 9:30 PM", PlaySessionStore.Describe(days[2].Sessions.Single(), CultureInfo.InvariantCulture));
    }
}

[Collection("CharacterAliases")]
public sealed class V1_3_0LinkedCopyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqv130b-" + Guid.NewGuid().ToString("N"));

    public V1_3_0LinkedCopyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        CharacterAliases.Set(Array.Empty<(string, string, string)>());
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Of_two_identical_logs_the_one_linked_with_same_as_is_the_duplicate()
    {
        var t0 = new DateTime(2026, 11, 20, 18, 0, 0);
        string[] lines = Enumerable.Range(0, 4000)
            .Select(i => "[" + t0.AddSeconds(i).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture) + $"] You hit a rat for {i} points of damage.")
            .ToArray();
        string real = Path.Combine(_dir, "eqlog_Zqreamii_oakwynd.txt");
        string copy = Path.Combine(_dir, "eqlog_Zqrarnei_oakwynd.txt"); // first by name, but linked to the real one
        File.WriteAllLines(real, lines);
        File.WriteAllLines(copy, lines);
        CharacterAliases.Set(new[] { ("Zqrarnei", "oakwynd", "Zqreamii") });

        DuplicateLog dup = Assert.Single(DuplicateLogFinder.Find(new[] { (real, "Zqreamii", "oakwynd"), (copy, "Zqrarnei", "oakwynd") }));
        Assert.Equal(copy, dup.Path);
    }
}
