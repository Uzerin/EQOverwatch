using System.Globalization;
using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.30.0: hot zones from group chat and finished hot zone tasks.</summary>
public class HotZoneTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0);

    private static string Line(DateTime time, string message) =>
        "[" + time.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;

    private static long Unix(DateTime local) => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeSeconds();

    private static string Write(params string[] lines)
    {
        string path = Path.Combine(Path.GetTempPath(), "eqlog_Quillwick_testserver_" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    private static HotZoneStore Read(string path, string character = "Quillwick")
    {
        var store = new HotZoneStore();
        store.Scan(new[] { (path, character, "testserver") }, Now);
        return store;
    }

    private static HotZoneSighting S(int level, string zone, DateTime seen, DateTime? done = null) =>
        new("testserver", level, zone, Unix(seen), done is { } d ? Unix(d) : 0);

    [Theory]
    [InlineData("HZ 65 Barren Coast", "65 Barren Coast")]
    [InlineData("hot zones: arcstone, Velketors Labyrinth and stone hive", "35 Stone Hive|50 Velketor's Labyrinth|70 Arcstone")]
    [InlineData("hz 70 the hive", "70 The Hive")]
    [InlineData("Hot zone is BoT", "65 Torden")]
    [InlineData("the 105 hotzone is Neriak - Fourth Gate", "105 Neriak Fourth Gate")]
    [InlineData("HZ 20 upper guk 80 new chelsith 85 foundation", "20 Upper Guk|80 New Chelsith|85 The Foundation")]
    [InlineData("Let's go to Barren Coast", "")]
    [InlineData("is the hot zone Barren Coast?", "")]
    [InlineData("the hot zone was Barren Coast", "")]
    [InlineData("HZ Barren Coast or Torden", "")]
    [InlineData("hz soon", "")]
    public void Chat_lines_name_hot_zones(string text, string expected) =>
        Assert.Equal(expected, string.Join("|", HotZones.Named(text).Select(z => $"{z.Level} {z.Zone}")));

    [Fact]
    public void Every_zone_is_on_one_level_and_matches_its_log_name()
    {
        Assert.Equal(Enumerable.Range(4, 18).Select(n => n * 5), HotZones.Levels.Select(l => l.Level));
        Assert.All(HotZones.Levels, l => Assert.All(l.Zones, z =>
        {
            Assert.Equal(z.Name, HotZones.Match(l.Level, z.LogName));
            Assert.Equal((l.Level, z.Name), Assert.Single(HotZones.Named("HZ " + z.Name)));
            Assert.Equal((l.Level, z.Name), Assert.Single(HotZones.Named("HZ " + z.LogName)));
        }));
    }

    [Fact]
    public void Only_the_announcers_group_chat_counts_in_any_capitals()
    {
        DateTime t = new(2026, 12, 10, 20, 0, 0);
        string path = Write(
            Line(t, "StackPrime tells the group, 'HZ 65 Barren Coast'"),
            Line(t.AddMinutes(1), "Bramblefoot tells the group, 'HZ 70 Arcstone'"),
            Line(t.AddMinutes(2), "Stackprime says, 'HZ 75 Direwind Cliffs'"),
            Line(t.AddMinutes(3), "You tell your party, 'HZ 80 Valdeholm'"));
        Assert.Equal(S(65, "Barren Coast", t), Assert.Single(Read(path).Sightings("TestServer")));
        Assert.Equal(new[] { 65, 80 }, Read(path, "stackprime").Sightings("testserver").Select(s => s.Level));
    }

    [Fact]
    public void A_task_counts_from_when_it_was_picked_up()
    {
        DateTime done = new(2026, 12, 17, 20, 14, 20);
        string path = Write(
            Line(done.AddHours(-1), "You have entered Barren Coast."),
            Line(done, "Your task 'A Simple Task - Level 65' has been updated."),
            Line(done, "You have received a replay timer for 'A Simple Task - Level 65': 0d:16h:51m:30s remaining."),
            Line(done.AddSeconds(6), "You have successfully been granted your reward for: A Simple Task - Level 65"));
        Assert.Equal(S(65, "Barren Coast", done - new TimeSpan(1, 8, 30), done), Assert.Single(Read(path).Sightings("testserver")));
    }

    [Fact]
    public void A_task_without_a_replay_timer_was_picked_up_at_least_18_hours_before()
    {
        DateTime old = new(2026, 11, 28, 20, 0, 0);
        DateTime done = new(2026, 12, 7, 20, 0, 0);
        string path = Write(
            Line(old, "You have been assigned the task 'A Simple Task - Level 65'."),
            Line(done.AddHours(-2), "You have been assigned the task 'A Simple Task - Level 65'."),
            Line(done.AddHours(-1), "You have entered Torden, the Bastion of Thunder."),
            Line(done, "Your task 'A Simple Task - Level 65' has been updated."),
            Line(done.AddSeconds(6), "You have successfully been granted your reward for: A Simple Task - Level 65"),
            Line(done.AddMinutes(10), "You have entered Barren Coast."),
            Line(done.AddMinutes(20), "Your task 'A Simple Task - Level 65' has been updated."),
            Line(done.AddMinutes(20), "You have received a replay timer for 'A Simple Task - Level 65': 0d:15h:40m:0s remaining."));
        IReadOnlyList<HotZoneSighting> found = Read(path).Sightings("testserver");
        Assert.Equal(new[] { S(65, "Torden", old, done), S(65, "Barren Coast", done.AddHours(-2), done.AddMinutes(20)) }, found);

        HotZoneNow now = HotZones.Now(found, new DateTime(2026, 12, 1, 16, 50, 0)).Single(l => l.Level.Level == 65);
        Assert.Equal(("Barren Coast", false), (now.Zone, now.IsOld));
    }

    [Fact]
    public void Chat_comes_first_and_older_sightings_are_out_of_date()
    {
        DateTime update = new(2026, 12, 1, 12, 0, 0);
        DateTime updateUtc = DateTime.SpecifyKind(update, DateTimeKind.Local).ToUniversalTime();
        HotZoneNow At(int level, params HotZoneSighting[] seen) => HotZones.Now(seen, updateUtc).Single(l => l.Level.Level == level);

        HotZoneNow named = At(65, S(65, "Barren Coast", update.AddDays(1)), S(65, "Torden", update.AddDays(3), update.AddDays(4)));
        Assert.Equal(("Barren Coast", 0L), (named.Zone, named.Confirmed));
        HotZoneNow confirmed = At(65, S(65, "Barren Coast", update.AddDays(1)), S(65, "Barren Coast", update.AddDays(2), update.AddDays(5)));
        Assert.Equal((Unix(update.AddDays(2)), Unix(update.AddDays(5))), (confirmed.Seen, confirmed.Confirmed));
        HotZoneNow late = At(65, S(65, "Torden", update.AddDays(-2), update.AddDays(6)));
        Assert.Equal(("Torden", true, 0L), (late.Zone, late.IsOld, late.Confirmed));
        Assert.Null(At(70).Zone);
    }

    [Fact]
    public void The_store_keeps_its_place_and_what_was_shared()
    {
        DateTime t = new(2026, 12, 10, 20, 0, 0);
        string path = Write(Line(t, "You have entered Arcstone, Isle of Spirits."), Line(t.AddMinutes(1), "Your task 'A Simple Task - Level 70' has been updated."));
        string file = path + ".json";
        var store = new HotZoneStore();
        store.SetStoragePath(file);
        var logs = new[] { (path, "Quillwick", "testserver") };
        Assert.Equal(0, store.Scan(logs, Now));
        Assert.Equal(new FileInfo(path).Length, store.ReadUpTo(path));

        // cut like "Keep logs small", then reopened: the zone and the last kill are remembered
        long length = new FileInfo(path).Length;
        File.WriteAllText(path, Line(t.AddMinutes(1), "You have received a replay timer for 'A Simple Task - Level 70': 0d:17h:0m:0s remaining.") + "\n");
        store.CutFront(path, length);
        store = new HotZoneStore();
        store.SetStoragePath(file);
        Assert.Equal(1, store.Scan(logs, Now));
        Assert.Equal(0, store.Scan(logs, Now));

        store.MarkShared(store.Unshared("testserver"));
        Assert.Empty(store.Unshared("testserver"));
        store.ForgetShared("testserver");
        Assert.Equal("Arcstone", Assert.Single(store.Unshared("testserver")).Zone);
    }

    [Fact]
    public void Shared_sightings_are_read_back()
    {
        Assert.Contains("{\"l\":65,\"z\":\"Barren Coast\",\"t\":5,\"d\":9}", HotZones.Pack(new[] { new HotZoneSighting("testserver", 65, "Barren Coast", 5, 9) }), StringComparison.Ordinal);
        Assert.Equal(new HotZoneSighting("vaniki", 65, "Barren Coast", 5, 0),
            Assert.Single(HotZones.Parse("{\"zones\":[{\"v\":\"vaniki\",\"l\":65,\"z\":\"Barren Coast\",\"t\":5,\"d\":0}]}")));
    }
}
