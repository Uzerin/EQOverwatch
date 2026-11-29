using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Pipeline;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1_2_0Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqo120-" + Guid.NewGuid().ToString("N"));

    public V1_2_0Tests() => Directory.CreateDirectory(_dir);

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

    [Fact]
    public void Older_months_move_to_the_archive_and_the_live_log_keeps_the_rest()
    {
        string log = Path.Combine(_dir, "eqlog_Ream_frostreaver.txt");
        File.WriteAllText(log, string.Join("\r\n",
            "[Mon Sep 21 20:00:00 2026] You have entered Befallen.",
            "[Wed Oct 14 20:00:00 2026] You have entered Crushbone.",
            "[Wed Oct 14 20:00:01 2026] a line without much",
            "[Thu Nov 26 20:00:00 2026] You have entered Lavastorm.") + "\r\n");
        string archive = Path.Combine(_dir, ArchiveLogs.FolderName);

        long moved = LogHousekeeper.MoveOlderThan(log, new DateTime(2026, 10, 29), archive);

        Assert.True(moved > 0);
        Assert.Equal(new[] { "[Thu Nov 26 20:00:00 2026] You have entered Lavastorm." }, File.ReadAllLines(log));
        Assert.Single(File.ReadAllLines(Path.Combine(archive, "2026-09", "eqlog_Ream_frostreaver.txt")));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(archive, "2026-10", "eqlog_Ream_frostreaver.txt")).Length);
        Assert.Equal(0, LogHousekeeper.MoveOlderThan(log, new DateTime(2026, 10, 29), archive)); // nothing older left

        var found = ArchiveLogs.Find(new[] { _dir });
        Assert.Equal(2, found.Count); // month folders are read for drops too
        Assert.NotEqual(DropStore.ArchiveKey(found[0].Path), DropStore.ArchiveKey(found[1].Path));
        Assert.Equal("archive|2026-09/eqlog_ream_frostreaver.txt", DropStore.ArchiveKey(found[0].Path));
        Assert.Equal("archive|old.txt", DropStore.ArchiveKey(Path.Combine(archive, "Old.txt")));
    }

    [Fact]
    public void The_norrath_clock_counts_on_from_a_time_line()
    {
        var clock = new NorrathClock();
        var at = new DateTime(2026, 11, 28, 20, 0, 0, DateTimeKind.Utc);
        Assert.Null(clock.MinuteOfDay(at));

        clock.OnLine("Ream", "Game Time: Sunday, September 15, 3180 - 2 AM", at);
        Assert.Equal("2:00 AM", NorrathClock.Format(clock.MinuteOfDay(at)!.Value));
        Assert.Equal("3:00 AM", NorrathClock.Format(clock.MinuteOfDay(at.AddMinutes(3))!.Value)); // 3 real minutes per game hour
        Assert.Equal("2:00 AM", NorrathClock.Format(clock.MinuteOfDay(at.AddMinutes(72))!.Value)); // a game day is 72 minutes
        Assert.False(NorrathClock.IsDay(clock.MinuteOfDay(at)!.Value));

        clock.OnLine("Ream", "Game Time: Monday, September 16, 3180 - 12 PM", at);
        Assert.Equal("12:00 PM", NorrathClock.Format(clock.MinuteOfDay(at)!.Value));
        Assert.True(NorrathClock.IsDay(clock.MinuteOfDay(at)!.Value));
        clock.OnLine("Ream", "Game Time: Monday, September 16, 3180 - 12 AM", at);
        Assert.Equal("12:00 AM", NorrathClock.Format(clock.MinuteOfDay(at)!.Value));
    }
}
