using System.Globalization;
using System.Text.Json;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Session;

/// <summary>A stretch of play in a log (local log times): lines no more than <see cref="DayAccumulator.OfflineGap"/> apart.</summary>
public sealed record PlaySession(DateTime Start, DateTime End)
{
    public TimeSpan Length => End - Start;
}

/// <summary>One day a character played: when, as parts of the day from midnight to midnight (0 to 1), and for how long.</summary>
public sealed record PlayedDay(DateTime Date, TimeSpan Played, IReadOnlyList<(double From, double To)> Parts, IReadOnlyList<PlaySession> Sessions);

/// <summary>
/// The play sessions of each log, read once and kept (in a file when a path is set): later reads only read what the log gained since.
/// </summary>
public sealed class PlaySessionStore : ILogPositions
{
    /// <summary>Sessions shorter than this (a quick log-in) are not listed.</summary>
    public static readonly TimeSpan MinSession = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Dictionary<string, LogSessions> _logs = new(StringComparer.OrdinalIgnoreCase);
    private string? _path;

    private sealed class LogSessions
    {
        public long Offset { get; set; }

        public List<long[]> Sessions { get; set; } = new(); // [start ticks, end ticks]
    }

    public void SetStoragePath(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, LogSessions>>(File.ReadAllText(path)) is { } saved)
            {
                lock (_gate)
                {
                    foreach ((string log, LogSessions sessions) in saved)
                    {
                        _logs[log] = sessions;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // read again from the logs
        }
    }

    /// <summary>Nothing has to be read before a cut: the archived months are read as logs of their own.</summary>
    public long ReadUpTo(string path) => long.MaxValue;

    /// <summary>What is left of a cut log is read again.</summary>
    public void CutFront(string path, long bytes)
    {
        lock (_gate)
        {
            _logs.Remove(path);
        }

        Save();
    }

    /// <summary>Every play session in the log, reading only what was added since the last time.</summary>
    public IReadOnlyList<PlaySession> For(string path, CancellationToken cancellation = default)
    {
        using IDisposable reading = LogCutGate.Read(path);
        LogSessions known;
        lock (_gate)
        {
            known = _logs.TryGetValue(path, out LogSessions? saved)
                ? new LogSessions { Offset = saved.Offset, Sessions = saved.Sessions.Select(s => s.ToArray()).ToList() }
                : new LogSessions();
        }

        bool changed = Read(path, known, cancellation);
        if (changed)
        {
            lock (_gate)
            {
                _logs[path] = known;
            }

            Save();
        }

        return known.Sessions.Select(s => new PlaySession(new DateTime(s[0]), new DateTime(s[1]))).ToList();
    }

    private static bool Read(string path, LogSessions known, CancellationToken cancellation)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < known.Offset)
            {
                known.Offset = 0; // a new log under the same name
                known.Sessions.Clear();
            }

            if (stream.Length == known.Offset)
            {
                return false;
            }

            stream.Position = known.Offset;
            long[]? open = known.Sessions.Count > 0 ? known.Sessions[^1] : null;
            long gap = DayAccumulator.OfflineGap.Ticks;
            long position = known.Offset;
            const int Width = LogLineFormat.MessageOffset - 1; // "[Wed Nov 25 21:06:00 2026]"
            Span<char> prefix = stackalloc char[Width];
            int length = 0;
            long count = 0;
            byte[] chunk = new byte[1 << 16];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    position++;
                    byte b = chunk[i];
                    if (b != (byte)'\n')
                    {
                        if (length < Width)
                        {
                            prefix[length] = (char)b;
                        }

                        length++;
                        continue;
                    }

                    if ((++count & 0xFFFF) == 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        HistoryThrottle.Wait(cancellation);
                    }

                    if (length >= Width && LogLineFormat.TryParseTimestamp(prefix, out DateTime time))
                    {
                        Take(time);
                    }

                    length = 0;
                    known.Offset = position; // only whole lines are read; a line still being written is read next time
                }
            }

            void Take(DateTime time)
            {

                long t = time.Ticks;
                if (open is not null && t >= open[1] && t - open[1] <= gap)
                {
                    open[1] = t;
                }
                else if (open is null || t > open[1])
                {
                    open = new[] { t, t };
                    known.Sessions.Add(open);
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        string json;
        lock (_gate)
        {
            json = JsonSerializer.Serialize(_logs);
        }

        try
        {
            string temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; saved next time
        }
    }

    /// <summary>
    /// The days played, newest first, from sessions of one or more logs: sessions shorter than <see cref="MinSession"/> are left out,
    /// overlapping ones (two logs of the same character) are joined, and a session past midnight is split between the days.
    /// </summary>
    public static IReadOnlyList<PlayedDay> Days(IEnumerable<PlaySession> sessions)
    {
        var joined = new List<PlaySession>();
        foreach (PlaySession s in sessions.Where(s => s.Length >= MinSession).OrderBy(s => s.Start))
        {
            if (joined.Count > 0 && s.Start <= joined[^1].End)
            {
                joined[^1] = joined[^1] with { End = s.End > joined[^1].End ? s.End : joined[^1].End };
            }
            else
            {
                joined.Add(s);
            }
        }

        var byDay = new SortedDictionary<DateTime, List<PlaySession>>();
        foreach (PlaySession s in joined)
        {
            DateTime start = s.Start;
            while (start < s.End)
            {
                DateTime midnight = start.Date.AddDays(1);
                DateTime end = s.End < midnight ? s.End : midnight;
                if (!byDay.TryGetValue(start.Date, out List<PlaySession>? list))
                {
                    byDay[start.Date] = list = new List<PlaySession>();
                }

                list.Add(new PlaySession(start, end));
                start = end;
            }
        }

        return byDay.Reverse()
            .Select(d => new PlayedDay(
                d.Key,
                TimeSpan.FromTicks(d.Value.Sum(s => s.Length.Ticks)),
                d.Value.Select(s => ((s.Start - d.Key).TotalDays, (s.End - d.Key).TotalDays)).ToList(),
                d.Value))
            .ToList();
    }

    /// <summary>"6:05 PM – 9:06 PM" (an end at midnight shows as 12:00 AM).</summary>
    public static string Describe(PlaySession s, CultureInfo culture) =>
        s.Start.ToString("h:mm tt", culture) + " – " + s.End.ToString("h:mm tt", culture);
}
