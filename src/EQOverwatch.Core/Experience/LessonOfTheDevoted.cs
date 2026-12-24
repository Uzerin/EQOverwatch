using System.Text;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Services;

namespace EQOverwatch.Core.Experience;

/// <summary>A <see cref="LessonClock"/> as it is kept between scans: seconds left, the time that was counted to (ticks) and whether it was stopped.</summary>
public sealed record LessonState(double Left, long At, bool Safe);

/// <summary>
/// Follows Lesson of the Devoted on one character: the veteran reward that doubles kill experience for 30 minutes. It starts with
/// "Your thoughts quicken." (no other spell says just that) and ends 30 minutes later or when the character dies. The game doesn't count
/// it down in safe zones or while logged out. Its fade line ("Your mind returns to normal.") is shared with many mana buffs, so it isn't used.
/// Task rewards are not doubled. Not thread-safe.
/// </summary>
public sealed class LessonClock
{
    public const string SpellName = "Lesson of the Devoted";
    public const string LandedLine = "Your thoughts quicken.";
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(30);

    /// <summary>The boost outlasts its 30 minutes by a few seconds (a kill 12 seconds after them was still doubled).</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

    /// <summary>How many times the usual experience a kill gives while it is on.</summary>
    public const double Factor = 2;

    private const string EnteredPrefix = "You have entered ";
    private const string LoginLine = "Welcome to EverQuest!";

    private TimeSpan _left;
    private DateTime _at;
    private bool _safe;

    public LessonClock(LessonState? state = null)
    {
        if (state is not null)
        {
            _left = TimeSpan.FromSeconds(state.Left);
            _at = new DateTime(state.At);
            _safe = state.Safe;
        }
    }

    /// <summary>What to keep for the next scan, or null when there is nothing to remember.</summary>
    public LessonState? State => _left > TimeSpan.Zero || _safe ? new LessonState(_left.TotalSeconds, _at.Ticks, _safe) : null;

    /// <summary>True while some of it was left at the last line fed.</summary>
    public bool Running => _left > TimeSpan.Zero;

    /// <summary>True when <see cref="Feed"/> has to see the line (every line while it runs, else only a few kinds).</summary>
    public bool Wants(ReadOnlySpan<char> message) =>
        Running || message.SequenceEqual(LandedLine) || message.StartsWith(EnteredPrefix, StringComparison.Ordinal);

    /// <summary>How much is left at <paramref name="time"/>.</summary>
    public TimeSpan Left(DateTime time)
    {
        TimeSpan left = Counted(time) - Grace;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>True while kills give double experience.</summary>
    public bool IsOn(DateTime time) => Counted(time) > TimeSpan.Zero;

    // What is left with the grace.
    private TimeSpan Counted(DateTime time)
    {
        TimeSpan left = _safe || time <= _at ? _left : _left - (time - _at);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>A kill's experience without the boost.</summary>
    public double Normal(double percent, DateTime time) => IsOn(time) ? percent / Factor : percent;

    public void Feed(DateTime time, ReadOnlySpan<char> message)
    {
        if (Running)
        {
            if (!message.SequenceEqual(LoginLine)) // the time before a login was spent logged out
            {
                _left = Counted(time);
            }

            _at = time > _at ? time : _at;
            if (message.StartsWith("You have been slain by ", StringComparison.Ordinal) || message.SequenceEqual("You died."))
            {
                _left = TimeSpan.Zero;
            }
        }

        if (message.SequenceEqual(LandedLine))
        {
            _left = Duration + Grace;
            _at = time;
        }
        else if (message.StartsWith(EnteredPrefix, StringComparison.Ordinal) && ZoneTracker.ParseZone(message) is { } zone)
        {
            _safe = TimerPauseService.IsDefaultSafeZone(zone);
        }
    }

    /// <summary>The same clock with its times in UTC (for one read from a log's local times).</summary>
    public LessonClock ToUtc() => new(State is { } s ? s with { At = Utc(new DateTime(s.At)).Ticks } : null);

    private static DateTime Utc(DateTime local) => local == default ? local : DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();

    /// <summary>The clock at <paramref name="end"/> (null: the end) of a log, from at most <paramref name="maxBytes"/> before it. Local times.</summary>
    public static LessonClock FromLog(string path, long? end = null, long maxBytes = 32L * 1024 * 1024)
    {
        var clock = new LessonClock();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long stop = Math.Min(end ?? stream.Length, stream.Length);
            long position = Math.Max(0, stop - maxBytes);
            stream.Position = position;
            using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
            if (position > 0)
            {
                position += (reader.ReadLine()?.Length ?? 0) + 2; // part of a line
            }

            while ((end is null || position < stop) && reader.ReadLine() is { } line)
            {
                position += line.Length + 2;
                clock.FeedLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // nothing known: not on
        }

        return clock;
    }

    /// <summary>Feeds a whole log line when it matters.</summary>
    public void FeedLine(string line)
    {
        if (line.Length > LogLineFormat.MessageOffset && Wants(line.AsSpan(LogLineFormat.MessageOffset))
            && LogLineFormat.TryParseTimestamp(line, out DateTime time))
        {
            Feed(time, line.AsSpan(LogLineFormat.MessageOffset));
        }
    }
}

/// <summary>Lesson of the Devoted on every live character, by character and server. Thread-safe.</summary>
public sealed class LessonTracker : ITriggerLineSink
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LessonClock> _clocks = new(StringComparer.OrdinalIgnoreCase);

    private static string Key(string character, string server) => character + "|" + server;

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (string.IsNullOrEmpty(characterName))
        {
            return;
        }

        lock (_gate)
        {
            string key = Key(characterName, serverName ?? string.Empty);
            if (!_clocks.TryGetValue(key, out LessonClock? clock))
            {
                _clocks[key] = clock = new LessonClock();
            }

            clock.Feed(receivedUtc, message);
        }
    }

    /// <summary>What a character's log said before the app opened (UTC); a cast seen live wins.</summary>
    public void Seed(string character, string server, LessonClock clock)
    {
        lock (_gate)
        {
            string key = Key(character, server);
            if (clock.State is not null && !(_clocks.TryGetValue(key, out LessonClock? live) && live.State is not null))
            {
                _clocks[key] = clock;
            }
        }
    }

    /// <summary>True while a character's kills give double experience.</summary>
    public bool IsOn(string character, string server, DateTime utc)
    {
        lock (_gate)
        {
            return _clocks.TryGetValue(Key(character, server), out LessonClock? clock) && clock.IsOn(utc);
        }
    }

    /// <summary>How much is left on a character (zero: not on).</summary>
    public TimeSpan Left(string character, string server, DateTime nowUtc)
    {
        lock (_gate)
        {
            return _clocks.TryGetValue(Key(character, server), out LessonClock? clock) ? clock.Left(nowUtc) : TimeSpan.Zero;
        }
    }
}

/// <summary>Finds past uses of Lesson of the Devoted in a log, its archived months included.</summary>
public static class LessonHistory
{
    /// <summary>One experience line that shows a percentage: as logged and without the boost, both without the legacy bonus.</summary>
    public sealed record Gain(DateTime Time, double Xp, double Normal, bool Group);

    /// <summary>True when a log or one of its archived months has the landing line. Throws like opening the log does.</summary>
    public static bool Used(string path) => Drops.ArchiveLogs.WithMonths(path).Any(Contains);

    private static bool Contains(string file)
    {
        byte[] wanted = Encoding.ASCII.GetBytes("] " + LessonClock.LandedLine);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var buffer = new byte[1 << 20];
        int kept = 0;
        int read;
        while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            int length = kept + read;
            if (buffer.AsSpan(0, length).IndexOf(wanted) >= 0)
            {
                return true;
            }

            kept = Math.Min(wanted.Length - 1, length);
            buffer.AsSpan(length - kept, kept).CopyTo(buffer);
            HistoryThrottle.Wait(); // a live fight comes first
        }

        return false;
    }

    /// <summary>Every party and solo experience line of a log, oldest first. Throws like opening the log does.</summary>
    public static IReadOnlyList<Gain> Gains(string path)
    {
        var gains = new List<Gain>();
        var clock = new LessonClock();
        int legacy = 0;
        long count = 0;
        foreach (string line in Progress.LogHistoryReader.Lines(path))
        {
            if ((++count & 0xFFF) == 0)
            {
                HistoryThrottle.Wait();
            }

            if (line.Length <= LogLineFormat.MessageOffset)
            {
                continue;
            }

            clock.FeedLine(line);
            ReadOnlySpan<char> message = line.AsSpan(LogLineFormat.MessageOffset);
            if (message.StartsWith("Your legacy", StringComparison.Ordinal) && Progress.ProgressStore.LegacyBonus(message.ToString()) is { } bonus)
            {
                legacy = bonus;
            }
            else if (LevelingScanner.TryGain(message, out double percent, out string kind) && kind != "raid"
                     && LogLineFormat.TryParseTimestamp(line, out DateTime time))
            {
                double xp = percent / (1 + (legacy / 100.0));
                gains.Add(new Gain(time, xp, clock.Normal(xp, time), kind == "party"));
            }
        }

        return gains;
    }
}
