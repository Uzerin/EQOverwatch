using System.Text;
using EQOverwatch.Core.Sync;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class LiveLogSyncTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 21, 0, 0);

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Line(DateTime at, string message) =>
        "[" + at.ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture) + "] " + message;

    private static void Write(string path, string text) => File.AppendAllText(path, text, Encoding.Latin1);

    [Fact]
    public void A_log_starts_at_its_end_and_whole_new_lines_are_sent_until_the_main_pc_takes_them()
    {
        string dir = TempDir();
        string log = Path.Combine(dir, "eqlog_Healbot_frostreaver.txt");
        try
        {
            Write(log, Line(Now.AddHours(-2), "Old news.") + "\r\n");
            var feed = new LiveLogFeed();
            Assert.Empty(feed.Collect(new[] { log }, Now));

            Write(log, Line(Now, "You hit a gnoll for 50 points of damage.") + "\r\n" + Line(Now, "You are half"));
            SyncLogLines chunk = Assert.Single(feed.Collect(new[] { log }, Now));
            Assert.Equal("eqlog_Healbot_frostreaver.txt", chunk.File);
            Assert.Equal(new[] { Line(Now, "You hit a gnoll for 50 points of damage.") }, chunk.Lines);

            // not taken by the main PC: the same lines again, plus the line finished since
            Write(log, " way written.\r\n");
            Assert.Equal(2, Assert.Single(feed.Collect(new[] { log }, Now)).Lines.Count);
            feed.Commit();
            Assert.Empty(feed.Collect(new[] { log }, Now));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Lines_missed_while_the_main_pc_was_away_are_sent_for_the_last_30_minutes_only()
    {
        string dir = TempDir();
        string log = Path.Combine(dir, "eqlog_Healbot_frostreaver.txt");
        try
        {
            File.WriteAllText(log, string.Empty);
            var feed = new LiveLogFeed();
            feed.Collect(new[] { log }, Now);
            Write(log, Line(Now.AddMinutes(-45), "Too old.") + "\r\n" + Line(Now.AddMinutes(-10), "Recent.") + "\r\n");
            Assert.Equal(new[] { Line(Now.AddMinutes(-10), "Recent.") }, Assert.Single(feed.Collect(new[] { log }, Now)).Lines);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task The_host_gives_each_log_a_copy_under_the_pc_and_refuses_other_file_names()
    {
        string dir = TempDir();
        const string code = "ABCDE-FGHJK";
        using var host = new CharacterSyncHost(dir, () => code, tcpPort: 0, discoveryPort: 0);
        try
        {
            var got = new List<(string Pc, string Path, IReadOnlyList<string> Lines)>();
            var done = new TaskCompletionSource();
            host.LogLinesReceived += (pc, path, lines) =>
            {
                lock (got)
                {
                    got.Add((pc, path, lines));
                }

                RemoteLogMirror.Append(path, lines);
            };
            host.BundleReceived += (_, _) => done.TrySetResult();
            host.Start();

            var bundle = new SyncBundle("Laptop", new List<SyncFile>(), LogLines: new List<SyncLogLines>
            {
                new("eqlog_Healbot_frostreaver.txt", new List<string> { Line(Now, "You begin casting Complete Heal.") }),
                new("..\\eqlog_Evil_frostreaver.txt", new List<string> { "x" }),
                new("notes.txt", new List<string> { "x" }),
            });
            Assert.Equal(SyncSendResult.Sent, await CharacterSyncSender.SendAsync("127.0.0.1", code, bundle, CancellationToken.None, host.Port));
            await Task.Delay(200);

            (string pc, string path, IReadOnlyList<string> lines) = Assert.Single(got);
            Assert.Equal("Laptop", pc);
            Assert.Equal(Path.Combine(dir, "Laptop", "Logs", "eqlog_Healbot_frostreaver.txt"), path);
            Assert.Equal(Line(Now, "You begin casting Complete Heal.") + "\r\n", File.ReadAllText(path, Encoding.Latin1));
        }
        finally
        {
            host.Stop();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_log_line_time_is_read_from_its_start()
    {
        Assert.Equal(new DateTime(2026, 12, 4, 10, 0, 0), LiveLogFeed.LineTime("[Fri Dec 04 10:00:00 2026] You have entered Crystal Caverns."));
        Assert.Null(LiveLogFeed.LineTime("no time here"));
    }
}
