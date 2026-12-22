using System.Text;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.Progress;

/// <summary>Reads a whole EverQuest log once, handing the lines a reader wants to it with their time (unix seconds, UTC).</summary>
public static class LogHistoryReader
{
    /// <summary>
    /// Calls <paramref name="onLine"/> for every line whose message <paramref name="wanted"/> accepts, oldest first. Returns the time of the
    /// last line read (0 when none), or null when the file could not be read.
    /// </summary>
    public static long? Read(string path, Func<string, bool> wanted, Action<string, long> onLine, CancellationToken cancellation = default)
    {
        long last = 0;
        try
        {
            using IDisposable reading = Pipeline.LogCutGate.Read(path);
            long count = 0;
            long throttleCount = 0;
            foreach (string line in Lines(path))
            {
                if ((++throttleCount & 0xFFF) == 0)
                {
                    Pipeline.HistoryThrottle.Wait(); // a live fight comes first
                }

                if ((++count & 0xFFFF) == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                if (line.Length <= LogLineFormat.MessageOffset)
                {
                    continue;
                }

                string message = line[LogLineFormat.MessageOffset..];
                if (!wanted(message) || !LogLineFormat.TryParseTimestamp(line, out DateTime stamp))
                {
                    continue;
                }

                last = new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Local).ToUniversalTime()).ToUnixTimeSeconds();
                onLine(message, last);
            }

            return last;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Every line of a log, its archived months first. Throws like opening the log does.</summary>
    public static IEnumerable<string> Lines(string path)
    {
        foreach (string file in Drops.ArchiveLogs.WithMonths(path))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
        }
    }

    public static long ToUnix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    public static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
}
