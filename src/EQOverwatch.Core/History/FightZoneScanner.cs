using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.History;

/// <summary>When a log entered which zone: the "You have entered X." lines of one log, oldest first.</summary>
public sealed class ZoneTimeline
{
    private readonly List<DateTime> _times = new();
    private readonly List<string> _zones = new();

    public int Count => _times.Count;

    public void Add(DateTime time, string zone)
    {
        // Logs are written in order; a line out of order (clock change) is placed where it belongs.
        int at = _times.Count;
        while (at > 0 && _times[at - 1] > time)
        {
            at--;
        }

        _times.Insert(at, time);
        _zones.Insert(at, zone);
    }

    /// <summary>
    /// The zone the log was in at <paramref name="time"/>: the latest zone entered at or before it, or null before the first or when that
    /// was longer ago than <paramref name="maxAge"/> (the character may have logged off since).
    /// </summary>
    public string? ZoneAt(DateTime time, TimeSpan? maxAge = null)
    {
        int index = _times.BinarySearch(time);
        if (index < 0)
        {
            index = ~index - 1;
        }
        else
        {
            while (index + 1 < _times.Count && _times[index + 1] == time)
            {
                index++;
            }
        }

        return index >= 0 && (maxAge is null || time - _times[index] <= maxAge) ? _zones[index] : null;
    }
}

/// <summary>Reads the zone lines of logs, to find the zone of fights saved without one.</summary>
public static class FightZoneScanner
{
    private const string Entered = "You have entered ";

    /// <summary>
    /// Every zone the log entered, with its time. Reads the file shared, so EQ can keep writing it; reports how far it has got
    /// (0 to 1) through <paramref name="progress"/>. Only lines that contain the zone text are parsed, so a large log reads quickly.
    /// </summary>
    public static ZoneTimeline Read(string path, Action<double>? progress = null, CancellationToken cancel = default)
    {
        var timeline = new ZoneTimeline();
        ZoneVisits.Shared.Read(path);
        LogFileName.TryParse(path, out string character, out string server);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
        long length = Math.Max(1, stream.Length);
        int lines = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (++lines % 20_000 == 0)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Invoke(Math.Min(1.0, (double)stream.Position / length));
            }

            int at = line.IndexOf(Entered, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            int close = line.IndexOf("] ", StringComparison.Ordinal);
            if (close < 0 || close + 2 != at || !LogLineFormat.TryParseTimestamp(line, out DateTime time))
            {
                continue;
            }

            if (ZoneTracker.ParseZone(line.AsSpan(at).TrimEnd('\r')) is { } zone)
            {
                timeline.Add(time, ZoneVisits.NameAt(zone, time, character, server));
            }
        }

        progress?.Invoke(1.0);
        return timeline;
    }

    /// <summary>How long after entering a zone a log still counts as being there, for a fight with no character.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    /// <summary>
    /// The zone of <paramref name="fight"/> from the timelines of its log: its character's log on its server. A fight with no character was
    /// read from every log combined, so each log on that server that entered a zone in the 12 hours before it names a zone; when they
    /// differ, the zones the mob is known in (<paramref name="mobKnownIn"/>) decide. Null when nothing settles it.
    /// </summary>
    public static string? ZoneOf(BossFight fight, IReadOnlyDictionary<(string Character, string Server), ZoneTimeline> timelines,
        Func<string, string, bool>? mobKnownIn = null)
    {
        ArgumentNullException.ThrowIfNull(fight);
        ArgumentNullException.ThrowIfNull(timelines);
        if (!string.IsNullOrEmpty(fight.Character))
        {
            foreach (KeyValuePair<(string Character, string Server), ZoneTimeline> t in timelines)
            {
                if (t.Key.Character.Equals(fight.Character, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(fight.Server) || t.Key.Server.Equals(fight.Server, StringComparison.OrdinalIgnoreCase)))
                {
                    return t.Value.ZoneAt(fight.Start);
                }
            }

            return null;
        }

        var zones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<(string Character, string Server), ZoneTimeline> t in timelines)
        {
            if ((string.IsNullOrEmpty(fight.Server) || t.Key.Server.Equals(fight.Server, StringComparison.OrdinalIgnoreCase))
                && t.Value.ZoneAt(fight.Start, MaxAge) is { } zone)
            {
                zones.Add(zone);
            }
        }

        if (zones.Count <= 1 || mobKnownIn is null)
        {
            return zones.Count == 1 ? zones.First() : null;
        }

        List<string> known = zones.Where(z => mobKnownIn(fight.Boss, z)).ToList();
        return known.Count == 1 ? known[0] : null;
    }
}
