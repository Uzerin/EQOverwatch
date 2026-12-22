using System.Text;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.History;

/// <summary>A log (or archived log) as it is now: its size and the times of its first and last lines (log clock; null when it has none).</summary>
/// <param name="Path">Full path.</param>
/// <param name="Who">Character and server ("name|server", lower case), so an archived month can be matched to its character's log.</param>
public sealed record LogFileState(string Path, string Who, long Size, DateTime? First, DateTime? Last);

/// <summary>What has to be read again: from when, and from where in each log that gained lines.</summary>
/// <param name="From">Log time to read the fights again from (null: nothing new).</param>
/// <param name="Since">Each log with new lines, with the time to read it from (null: the whole log).</param>
/// <param name="Marks">The marks for logs that only changed in a way that needs no reading (a log kept small lost its oldest lines).</param>
public sealed record RecheckPlan(DateTime? From, IReadOnlyDictionary<string, DateTime?> Since, IReadOnlyDictionary<string, LogMark> Marks);

/// <summary>
/// Works out what the logs gained since the fight list was saved: an unchanged log is skipped, a log that grew is read from where it
/// stopped, and a new or rewritten log is read whole. An archived month whose lines are older than where its character's log was read
/// was read before it was archived.
/// </summary>
public static class LogRecheck
{
    /// <summary>A grown log is read again from a little before where it stopped, so a fight cut by the close is read whole.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10);

    public static RecheckPlan Plan(IReadOnlyDictionary<string, LogMark> marks, IReadOnlyList<LogFileState> files)
    {
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(files);
        var since = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        var quiet = new Dictionary<string, LogMark>(StringComparer.OrdinalIgnoreCase);
        var readUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); // how far each character's logs were read
        foreach ((string path, LogMark mark) in marks)
        {
            if (files.FirstOrDefault(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } file
                && (!readUntil.TryGetValue(file.Who, out DateTime until) || mark.Until > until))
            {
                readUntil[file.Who] = mark.Until;
            }
        }

        DateTime? from = null;
        void Rewind(DateTime? to)
        {
            DateTime at = to ?? DateTime.MinValue;
            from = from is { } f && f <= at ? f : at;
        }

        foreach (LogFileState file in files)
        {
            if (file.Last is null)
            {
                continue; // empty: nothing to read
            }

            if (marks.TryGetValue(file.Path, out LogMark? mark))
            {
                if (mark.Size == file.Size)
                {
                    continue;
                }

                if (Drops.ArchiveLogs.IsMonthFile(file.Path) && file.Last <= readUntil[file.Who] && file.Last > mark.Until)
                {
                    quiet[file.Path] = new LogMark(file.Size, file.Last.Value); // more of the log moved here: it was read there
                    continue;
                }

                if (file.Last == mark.Until && file.Size < mark.Size)
                {
                    quiet[file.Path] = mark with { Size = file.Size }; // kept small: its oldest lines went to the archive
                    continue;
                }

                if (file.Last > mark.Until)
                {
                    DateTime start = mark.Until - Overlap;
                    since[file.Path] = start;
                    Rewind(start);
                    continue;
                }
            }
            else if (readUntil.TryGetValue(file.Who, out DateTime until) && file.Last <= until)
            {
                quiet[file.Path] = new LogMark(file.Size, file.Last.Value); // an archived month of lines already read
                continue;
            }

            since[file.Path] = null; // new or rewritten: read it whole
            Rewind(file.First);
        }

        return new RecheckPlan(from, since, quiet);
    }

    /// <summary>The size of a log and the times of its first and last lines; null times when it has none or can't be read.</summary>
    public static LogFileState Read(string path, string who)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long size = stream.Length;
            return new LogFileState(path, who, size, FirstTime(stream), LastTime(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LogFileState(path, who, 0, null, null);
        }
    }

    private static DateTime? FirstTime(FileStream stream)
    {
        stream.Position = 0;
        byte[] buffer = new byte[Math.Min(stream.Length, 16384)];
        int read = stream.Read(buffer, 0, buffer.Length);
        foreach (string line in Encoding.Latin1.GetString(buffer, 0, read).Split('\n'))
        {
            if (LogLineFormat.TryParseTimestamp(line.TrimEnd('\r'), out DateTime time))
            {
                return time;
            }
        }

        return null;
    }

    private static DateTime? LastTime(FileStream stream)
    {
        for (long back = 16384; ; back *= 4)
        {
            long start = Math.Max(0, stream.Length - back);
            stream.Position = start;
            byte[] buffer = new byte[stream.Length - start];
            int read = stream.Read(buffer, 0, buffer.Length);
            string[] lines = Encoding.Latin1.GetString(buffer, 0, read).Split('\n');
            for (int i = lines.Length - 1; i >= (start == 0 ? 0 : 1); i--)
            {
                if (LogLineFormat.TryParseTimestamp(lines[i].TrimEnd('\r'), out DateTime time))
                {
                    return time;
                }
            }

            if (start == 0 || back > 4 * 1048576)
            {
                return null;
            }
        }
    }
}
