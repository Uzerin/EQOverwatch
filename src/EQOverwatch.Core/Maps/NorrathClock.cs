using System.Globalization;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Maps;

/// <summary>
/// Norrath's time of day, set from the "Game Time: Sunday, September 15, 3180 - 2 AM" line /time writes to the log, then counted on at
/// EverQuest's speed: one game hour every 3 real minutes (a game day every 72 minutes). Thread-safe.
/// </summary>
public sealed partial class NorrathClock : ITriggerLineSink
{
    /// <summary>Real seconds per game minute (3 real minutes per game hour).</summary>
    public const double RealSecondsPerGameMinute = 3.0;

    private readonly object _gate = new();
    private DateTime _anchorUtc = DateTime.MinValue;
    private int _anchorMinuteOfDay;

    [GeneratedRegex(@"^Game Time: \w+, \w+ \d+, \d+ - (?<h>\d{1,2}) (?<ampm>AM|PM)", RegexOptions.CultureInvariant)]
    private static partial Regex GameTimeLine();

    /// <summary>Raised when a /time line set the clock.</summary>
    public event Action? Set;

    /// <summary>True once a /time line (or a saved anchor) set the clock.</summary>
    public bool IsSet
    {
        get
        {
            lock (_gate)
            {
                return _anchorUtc != DateTime.MinValue;
            }
        }
    }

    /// <summary>The anchor to save: when, and the game minute of the day it was.</summary>
    public (DateTime Utc, int MinuteOfDay) Anchor
    {
        get
        {
            lock (_gate)
            {
                return (_anchorUtc, _anchorMinuteOfDay);
            }
        }
    }

    public void Restore(DateTime utc, int minuteOfDay)
    {
        lock (_gate)
        {
            _anchorUtc = utc;
            _anchorMinuteOfDay = ((minuteOfDay % 1440) + 1440) % 1440;
        }
    }

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (!message.StartsWith("Game Time: ", StringComparison.Ordinal))
        {
            return;
        }

        Match m = GameTimeLine().Match(message.ToString());
        if (!m.Success)
        {
            return;
        }

        int hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) % 12;
        if (m.Groups["ampm"].Value == "PM")
        {
            hour += 12;
        }

        Restore(receivedUtc, hour * 60);
        Set?.Invoke();
    }

    /// <summary>The game minute of the day (0–1439) at <paramref name="nowUtc"/>, or null before the clock was set.</summary>
    public int? MinuteOfDay(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (_anchorUtc == DateTime.MinValue)
            {
                return null;
            }

            long minutes = (long)Math.Floor((nowUtc - _anchorUtc).TotalSeconds / RealSecondsPerGameMinute);
            return (int)((((_anchorMinuteOfDay + minutes) % 1440) + 1440) % 1440);
        }
    }

    /// <summary>"2:40 AM".</summary>
    public static string Format(int minuteOfDay)
    {
        int hour = minuteOfDay / 60;
        int minute = minuteOfDay % 60;
        int shown = hour % 12 == 0 ? 12 : hour % 12;
        return string.Create(CultureInfo.InvariantCulture, $"{shown}:{minute:00} {(hour < 12 ? "AM" : "PM")}");
    }

    /// <summary>Daytime in Norrath runs from 6 AM to 7 PM.</summary>
    public static bool IsDay(int minuteOfDay) => minuteOfDay >= 6 * 60 && minuteOfDay < 19 * 60;
}
