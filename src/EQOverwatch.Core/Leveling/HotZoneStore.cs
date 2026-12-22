using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Leveling;

/// <summary>A hot zone task picked up and not finished yet.</summary>
public sealed record HotZonePickup(int Level, DateTime Time);

/// <summary>The hot zone reader's place in one log and what it remembers from before it.</summary>
public sealed class HotZoneScanState
{
    public long Offset { get; set; }
    public string? Zone { get; set; }
    public List<HotZonePickup> Pickups { get; set; } = new();

    /// <summary>Per level: the zone and time of the task's last kill.</summary>
    public Dictionary<int, HotZoneUpdate> Updates { get; set; } = new();
}

public sealed record HotZoneUpdate(string Zone, DateTime Time);

/// <summary>
/// Finds hot zones in one log: zones the announcer names in group chat, and Franklin Teek's "A Simple Task - Level N". A task keeps the
/// zone it was given with, so it counts from when it was picked up, whenever it is finished. Its replay timer is 18 hours from the
/// pickup; a task finished later than that has none, so then it is the newest pickup at least that old.
/// </summary>
public sealed partial class HotZoneScanner
{
    private static readonly TimeSpan ReplayTimer = TimeSpan.FromHours(18);
    private const string TaskName = "A Simple Task - Level ";

    [GeneratedRegex(@"^(?:You have been assigned the task '|Your task '|You have received a replay timer for '|You have successfully been granted your reward for: )A Simple Task - Level (?<level>\d+)(?<rest>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskLine();

    [GeneratedRegex(@"(?<d>\d+)d:(?<h>\d+)h:(?<m>\d+)m:(?<s>\d+)s remaining", RegexOptions.CultureInvariant)]
    private static partial Regex Remaining();

    private readonly HotZoneScanState _state;
    private readonly string _owner;
    private readonly Action<int, string, DateTime, DateTime?> _found;

    /// <param name="found">Level, zone, when it was named or picked up, and when it was finished (null: named).</param>
    public HotZoneScanner(HotZoneScanState state, string owner, Action<int, string, DateTime, DateTime?> found)
    {
        _state = state;
        _owner = owner;
        _found = found;
    }

    public void Feed(DateTime time, ReadOnlySpan<char> message)
    {
        if (message.StartsWith("You have entered ", StringComparison.Ordinal))
        {
            if (ZoneTracker.ParseZone(message) is { } zone)
            {
                _state.Zone = zone;
            }

            return;
        }

        const string Own = "You tell your party, '";
        const string Other = HotZones.Announcer + " tells the group, '";
        int start = message.StartsWith(Own, StringComparison.Ordinal) && _owner.Equals(HotZones.Announcer, StringComparison.OrdinalIgnoreCase) ? Own.Length
            : message.StartsWith(Other, StringComparison.OrdinalIgnoreCase) ? Other.Length : 0;
        if (start > 0)
        {
            foreach ((int named, string zone) in HotZones.Named(message[start..].ToString()))
            {
                _found(named, zone, time, null);
            }

            return;
        }

        if (!message.StartsWith("You", StringComparison.Ordinal) || !message.Contains(TaskName, StringComparison.Ordinal))
        {
            return;
        }

        Match task = TaskLine().Match(message.ToString());
        if (!task.Success || !int.TryParse(task.Groups["level"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int level))
        {
            return;
        }

        if (message.StartsWith("You have been assigned", StringComparison.Ordinal))
        {
            _state.Pickups.Add(new HotZonePickup(level, time));
        }
        else if (message.StartsWith("Your task", StringComparison.Ordinal))
        {
            if (_state.Zone is { } entered && HotZones.Match(level, entered) is { } zone)
            {
                _state.Updates[level] = new HotZoneUpdate(zone, time);
            }
        }
        else if (message.StartsWith("You have received", StringComparison.Ordinal))
        {
            Match left = Remaining().Match(task.Groups["rest"].Value);
            if (left.Success)
            {
                int Part(string name) => int.Parse(left.Groups[name].Value, CultureInfo.InvariantCulture);
                Finish(level, time - (ReplayTimer - new TimeSpan(Part("d"), Part("h"), Part("m"), Part("s"))));
            }
        }
        else if (_state.Updates.TryGetValue(level, out HotZoneUpdate? last)) // the reward, with no replay timer before it
        {
            HotZonePickup? pickup = _state.Pickups.Where(p => p.Level == level && p.Time <= last.Time - ReplayTimer).MaxBy(p => p.Time);
            if (pickup is not null)
            {
                Finish(level, pickup.Time);
            }

            _state.Updates.Remove(level);
        }
    }

    private void Finish(int level, DateTime pickedUp)
    {
        if (_state.Updates.Remove(level, out HotZoneUpdate? last))
        {
            // the log and the server can differ by a second or two
            _state.Pickups.RemoveAll(p => p.Level == level && (p.Time - pickedUp).Duration() < TimeSpan.FromMinutes(1));
            _found(level, last.Zone, pickedUp, last.Time);
        }
    }
}

/// <summary>The hot zones your logs show, kept in a JSON file with what has been shared. Thread-safe.</summary>
public sealed class HotZoneStore : ILogPositions
{
    /// <summary>How far back a log is read the first time.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromDays(60);

    private const int ChunkBytes = 1 << 20;

    private sealed class SavedFile
    {
        public Dictionary<string, HotZoneScanState> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<HotZoneSighting> Sightings { get; set; } = new();
        public List<HotZoneSighting> Shared { get; set; } = new();
    }

    private readonly object _gate = new();
    private SavedFile _file = new();
    private string? _path;

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _path = path;
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(path)) is { } saved)
                {
                    saved.Logs = new Dictionary<string, HotZoneScanState>(saved.Logs, StringComparer.OrdinalIgnoreCase);
                    _file = saved;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
            {
                _file = new SavedFile(); // a damaged file starts empty; the logs are read again
            }
        }
    }

    /// <summary>Reads what is new in each log. Returns how many new sightings were found.</summary>
    public int Scan(IEnumerable<(string Path, string Character, string Server)> logs, DateTime now)
    {
        int found = 0;
        bool read = false;
        foreach ((string path, string character, string server) in logs)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(server) || !File.Exists(path))
            {
                continue;
            }

            using IDisposable reading = LogCutGate.Read(path);
            try
            {
                lock (_gate)
                {
                    var file = new FileInfo(path);
                    HotZoneScanState? state = _file.Logs.GetValueOrDefault(path);
                    if (state?.Offset == file.Length)
                    {
                        continue;
                    }

                    if (state is null || state.Offset > file.Length)
                    {
                        _file.Logs[path] = state = new HotZoneScanState { Offset = file.LastWriteTime < now - LookBack ? file.Length : -1 };
                    }

                    read = true;
                    found += Read(path, state, character, server.ToLowerInvariant(), now);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // tried again next time
            }
        }

        if (read)
        {
            Save();
        }

        return found;
    }

    private int Read(string path, HotZoneScanState state, string character, string server, DateTime now)
    {
        int added = 0;
        var scanner = new HotZoneScanner(state, character, (level, zone, seen, done) =>
        {
            var sighting = new HotZoneSighting(server, level, zone, Unix(seen), done is { } d ? Unix(d) : 0);
            // several of your characters see the same chat line, and finish the same task together
            if (!_file.Sightings.Any(s => s.Server == server && s.Level == level && s.Zone == zone && s.IsNamed == sighting.IsNamed
                                          && Math.Abs(s.Seen - sighting.Seen) <= 120 && Math.Abs(s.Done - sighting.Done) <= 120))
            {
                _file.Sightings.Add(sighting);
                added++;
            }
        });

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        if (state.Offset < 0)
        {
            state.Offset = LogSeek.FindOffset(stream, now - LookBack);
        }

        stream.Position = state.Offset;
        byte[] buffer = new byte[ChunkBytes];
        int kept = 0;
        int count;
        while ((count = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            int length = kept + count;
            int end = Array.LastIndexOf(buffer, (byte)'\n', length - 1) + 1; // a last line without its newline is read next time
            foreach (ReadOnlySpan<char> line in Encoding.Latin1.GetString(buffer, 0, end).AsSpan().EnumerateLines())
            {
                int close = line.IndexOf("] ");
                if (close > 0 && close + 3 < line.Length && IsWanted(line[(close + 2)..])
                    && LogLineFormat.TryParseTimestamp(line.ToString(), out DateTime time))
                {
                    scanner.Feed(time, line[(close + 2)..]);
                }
            }

            state.Offset += end;
            kept = length - end;
            if (end == 0 && kept == buffer.Length)
            {
                state.Offset += kept; // no line is this long
                kept = 0;
            }

            Array.Copy(buffer, end, buffer, 0, kept);
        }

        return added;
    }

    private static bool IsWanted(ReadOnlySpan<char> message) =>
        message.StartsWith("You", StringComparison.Ordinal) || message.StartsWith(HotZones.Announcer, StringComparison.OrdinalIgnoreCase);

    private static long Unix(DateTime local) => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeSeconds();

    /// <inheritdoc/>
    public long ReadUpTo(string path)
    {
        lock (_gate)
        {
            return _file.Logs.GetValueOrDefault(path)?.Offset ?? 0;
        }
    }

    /// <inheritdoc/>
    public void CutFront(string path, long bytes)
    {
        lock (_gate)
        {
            if (_file.Logs.TryGetValue(path, out HotZoneScanState? state))
            {
                state.Offset = Math.Max(0, state.Offset - bytes);
            }
        }

        Save();
    }

    public IReadOnlyList<HotZoneSighting> Sightings(string server)
    {
        lock (_gate)
        {
            return _file.Sightings.Where(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    public IReadOnlyList<string> Servers()
    {
        lock (_gate)
        {
            return _file.Sightings.Select(s => s.Server).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public IReadOnlyList<HotZoneSighting> Unshared(string server)
    {
        lock (_gate)
        {
            return _file.Sightings.Where(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).Except(_file.Shared).ToList();
        }
    }

    public void MarkShared(IEnumerable<HotZoneSighting> sightings)
    {
        lock (_gate)
        {
            _file.Shared = _file.Shared.Union(sightings).ToList();
        }

        Save();
    }

    /// <summary>After your shared leveling was taken down: everything is shared again next time.</summary>
    public void ForgetShared(string server)
    {
        lock (_gate)
        {
            _file.Shared.RemoveAll(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase));
        }

        Save();
    }

    private void Save()
    {
        lock (_gate)
        {
            if (_path is null)
            {
                return;
            }

            try
            {
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_file));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // kept in memory; saved next time
            }
        }
    }
}
