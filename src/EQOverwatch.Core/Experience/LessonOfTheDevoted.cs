using System.Text;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Services;

namespace EQOverwatch.Core.Experience;

/// <summary>A <see cref="LessonClock"/> as it is kept between scans: seconds left, the time that was counted to (ticks) and whether it was stopped
/// in a safe zone or by a death.</summary>
public sealed record LessonState(double Left, long At, bool Safe, bool Dead = false, PotionState? Potion = null);

/// <summary>
/// Follows Lesson of the Devoted on one character: the veteran reward that doubles kill experience for 30 minutes. It starts with
/// "Your thoughts quicken." (no other spell says just that) and ends 30 minutes later. The game doesn't count
/// it down in safe zones, while logged out or while the character is dead, and a death doesn't end it. Its fade line ("Your mind returns to
/// normal.") is shared with many mana buffs, so it only counts when the time is nearly up.
/// Task rewards are not doubled. Experience potions are followed too (<see cref="PotionClock"/>). Not thread-safe.
/// </summary>
public sealed class LessonClock
{
    public const string SpellName = "Lesson of the Devoted";
    public const string LandedLine = "Your thoughts quicken.";
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(30);

    /// <summary>The boost can outlast its counted 30 minutes: by 12 seconds as seen without deaths, by 18 to 28 after two or three.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(45);

    /// <summary>With no more than this left (the grace included), the fade line is this boost's.</summary>
    private static readonly TimeSpan FadeWindow = TimeSpan.FromSeconds(90);

    /// <summary>Kills 6 and 10 seconds after the fade line were still doubled, one 11 seconds after it was not.</summary>
    private static readonly TimeSpan AfterFade = TimeSpan.FromSeconds(10.5);

    public const string FadeLine = "Your mind returns to normal.";

    /// <summary>How many times the usual experience a kill gives while it is on.</summary>
    public const double Factor = 2;

    private const string EnteredPrefix = "You have entered ";
    private const string LoginLine = "Welcome to EverQuest!";

    private TimeSpan _left;
    private DateTime _at;
    private bool _safe;
    private bool _dead;
    private readonly PotionClock _potion;

    /// <summary>Set for the rule used before 1.33.7 (a death ended it, 15 seconds of grace), to find what was counted with it.</summary>
    private bool _endsAtDeath;

    internal static LessonClock BeforeDeathsPaused() => new() { _endsAtDeath = true };

    public LessonClock(LessonState? state = null)
    {
        _potion = new PotionClock(state?.Potion);
        if (state is not null)
        {
            _left = TimeSpan.FromSeconds(state.Left);
            _at = new DateTime(state.At);
            _safe = state.Safe;
            _dead = state.Dead;
        }
    }

    /// <summary>What to keep for the next scan, or null when there is nothing to remember.</summary>
    public LessonState? State => _left > TimeSpan.Zero || _safe || _potion.Running
        ? new LessonState(_left.TotalSeconds, _at.Ticks, _safe, _dead, _potion.State) : null;

    /// <summary>True while some of it was left at the last line fed.</summary>
    public bool Running => _left > TimeSpan.Zero;

    /// <summary>True when <see cref="Feed"/> has to see the line (every line while it runs, else only a few kinds).</summary>
    public bool Wants(ReadOnlySpan<char> message) =>
        Running || message.SequenceEqual(LandedLine) || message.StartsWith(EnteredPrefix, StringComparison.Ordinal) || _potion.Wants(message);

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
        TimeSpan left = _safe || _dead || time <= _at ? _left : _left - (time - _at);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// What a kill's experience is multiplied by: 1 normally, 2 with Lesson of the Devoted, 1.1 to 1.75 with a potion. 0 when that isn't
    /// known (a potion whose use the log doesn't show, or both at once), so the kill has to be left out.
    /// </summary>
    public double Boost(DateTime time)
    {
        double potion = _potion.Factor(time);
        return !IsOn(time) ? potion : potion == 1 ? Factor : 0;
    }

    /// <summary>A kill's experience without the boost, or null when the boost isn't known.</summary>
    public double? Normal(double percent, DateTime time) => Boost(time) is > 0 and var boost ? percent / boost : null;

    /// <summary>A kill's experience without Lesson of the Devoted, a potion's bonus still in it.</summary>
    internal double LessonOnly(double percent, DateTime time) => IsOn(time) ? percent / Factor : percent;

    public void Feed(DateTime time, ReadOnlySpan<char> message)
    {
        _potion.Feed(time, message);
        if (Running)
        {
            if (!message.SequenceEqual(LoginLine)) // the time before a login was spent logged out
            {
                _left = Counted(time);
            }

            _at = time > _at ? time : _at;
            if (IsOwnDeath(message))
            {
                _dead = true;
                _left = _endsAtDeath ? TimeSpan.Zero : _left;
            }
            else if (_dead && BackAlive(message))
            {
                _dead = false;
            }
            else if (!_endsAtDeath && _left <= FadeWindow && message.SequenceEqual(FadeLine) && _left > AfterFade)
            {
                _left = AfterFade;
            }
        }

        if (message.SequenceEqual(LandedLine))
        {
            _left = Duration + (_endsAtDeath ? TimeSpan.FromSeconds(15) : Grace);
            _at = time;
            _dead = false;
        }
        else if (message.StartsWith(EnteredPrefix, StringComparison.Ordinal) && ZoneTracker.ParseZone(message) is { } zone)
        {
            _safe = TimerPauseService.IsDefaultSafeZone(zone);
        }
    }

    internal static bool IsOwnDeath(ReadOnlySpan<char> message) =>
        message.StartsWith("You have been slain by ", StringComparison.Ordinal) || message.SequenceEqual("You died.");

    // A respawn, a resurrection, or something only a living character does.
    internal static bool BackAlive(ReadOnlySpan<char> message) =>
        message.StartsWith(EnteredPrefix, StringComparison.Ordinal)
        || message.StartsWith("You regain some experience from resurrection.", StringComparison.Ordinal)
        || message.StartsWith("You are being resurrected", StringComparison.Ordinal)
        || message.StartsWith("Returning to ", StringComparison.Ordinal)
        || message.StartsWith("You begin casting ", StringComparison.Ordinal)
        || message.StartsWith("You activate ", StringComparison.Ordinal);

    /// <summary>The same clock with its times in UTC (for one read from a log's local times).</summary>
    public LessonClock ToUtc() => new(State is { } s
        ? s with { At = Utc(new DateTime(s.At)).Ticks, Potion = s.Potion is { } p ? p with { At = Utc(new DateTime(p.At)).Ticks } : null } : null);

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

    /// <summary>What a character's kills are multiplied by (<see cref="LessonClock.Boost"/>).</summary>
    public double Boost(string character, string server, DateTime utc)
    {
        lock (_gate)
        {
            return _clocks.TryGetValue(Key(character, server), out LessonClock? clock) ? clock.Boost(utc) : 1;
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

/// <summary>Finds past uses of Lesson of the Devoted and of experience potions in a log, its archived months included.</summary>
public static class LessonHistory
{
    /// <summary>One experience line that shows a percentage: as logged and without the boost, both without the legacy bonus.</summary>
    /// <param name="Alone">What the kill would give alone (<see cref="GroupShare"/>), without the boost.</param>
    /// <param name="Before">The normal amount as counted before 1.33.7, when a death ended the boost.</param>
    /// <param name="WithPotion">The amount as counted before 1.34.3, with a potion's bonus in it.</param>
    /// <param name="Unclear">True when the boost isn't known; <paramref name="Normal"/> is then 0.</param>
    public sealed record Gain(DateTime Time, double Xp, double Normal, bool Group, double Alone, double Before, double WithPotion, bool Unclear);

    /// <summary>True when a log or one of its archived months has the landing line. Throws like opening the log does.</summary>
    public static bool Used(string path) => Drops.ArchiveLogs.WithMonths(path).Any(f => Contains(f, LessonClock.LandedLine));

    /// <summary>The same for an experience potion.</summary>
    public static bool PotionUsed(string path) => Drops.ArchiveLogs.WithMonths(path).Any(f => Contains(f, PotionClock.LandedLine));

    private static bool Contains(string file, string landed)
    {
        byte[] wanted = Encoding.ASCII.GetBytes("] " + landed);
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
        var before = LessonClock.BeforeDeathsPaused();
        var setting = new KillSetting();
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
            before.FeedLine(line);
            ReadOnlySpan<char> message = line.AsSpan(LogLineFormat.MessageOffset);
            if (KillSetting.Wants(message) && LogLineFormat.TryParseTimestamp(line, out DateTime at))
            {
                setting.OnLine(message, at);
            }

            if (message.StartsWith("Your legacy", StringComparison.Ordinal) && Progress.ProgressStore.LegacyBonus(message.ToString()) is { } bonus)
            {
                legacy = bonus;
            }
            else if (LevelingScanner.TryGain(message, out double percent, out string kind) && kind != "raid"
                     && LogLineFormat.TryParseTimestamp(line, out DateTime time))
            {
                double xp = percent / (1 + (legacy / 100.0));
                double? known = clock.Normal(xp, time);
                double normal = known ?? 0;
                bool party = kind == "party";
                gains.Add(new Gain(time, xp, normal, party, party ? normal * GroupShare.ToAlone(setting.PartySize) : normal,
                    before.LessonOnly(xp, time), clock.LessonOnly(xp, time), known is null));
            }
        }

        return gains;
    }
}
