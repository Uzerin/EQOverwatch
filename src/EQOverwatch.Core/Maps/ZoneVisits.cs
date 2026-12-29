using System.Text;
using System.Text.Json;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Maps;

/// <summary>One stay in a zone with two versions. Times are the log's own (local) in seconds.</summary>
public sealed class ZoneVisit
{
    /// <summary>"character|server", lower case.</summary>
    public string Who { get; set; } = string.Empty;

    /// <summary>The zone as the game wrote it.</summary>
    public string Zone { get; set; } = string.Empty;

    public long In { get; set; }

    /// <summary>When the log entered another zone; 0 while it hasn't.</summary>
    public long Out { get; set; }

    /// <summary>Null until something showed which version it was.</summary>
    public bool? Newer { get; set; }

    /// <summary>True when something only one version has settled it; levels alone can mislead (a pet or a mercenary can be any level).</summary>
    public bool Sure { get; set; }

    /// <summary>How many /cons fit the newer version's levels, and how many the original's.</summary>
    public int High { get; set; }
    public int Low { get; set; }
}

/// <summary>
/// Tells the two versions of a zone apart, visit by visit. The game writes the same "You have entered X." line for both, so each visit is
/// settled by what follows: the chat channel the game joins, a zone path's end, a mob's /con level or a mob only one version has. Live
/// lines come through <see cref="OnLine(string, string, ReadOnlySpan{char}, DateTime)"/>; <see cref="Read"/> goes over a log's older lines.
/// Everything that needs a zone's name asks <see cref="NameAt"/> with the time, so features never have to tell versions apart themselves.
/// </summary>
public sealed class ZoneVisits : ITriggerLineSink, ILogPositions
{
    /// <summary>The one the app and its log readers share.</summary>
    public static ZoneVisits Shared { get; } = new();

    private const string Entered = "You have entered ";
    private const int ChunkSize = 1 << 22;
    private const int LongestOpen = 12 * 3600; // a visit whose end was never seen says nothing about the others after this
    private const int Slack = 3; // a live line's time can be a moment after the log's
    private static readonly byte[] EnteredMarker = Encoding.Latin1.GetBytes("] " + Entered);

    private sealed class LogPlace
    {
        public long Offset { get; set; }

        /// <summary>When the visit the log was in at the end of the last read began; 0 for none.</summary>
        public long Open { get; set; }
    }

    private sealed class SavedFile
    {
        /// <summary>True once what the app had saved before was gone over with every log read.</summary>
        public bool Applied { get; set; }
        public Dictionary<string, LogPlace> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ZoneVisit> Visits { get; set; } = new();
    }

    private readonly object _gate = new();
    private readonly object _reading = new();
    private readonly Dictionary<string, ZoneVisit> _live = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<ZoneVisit>> _byTwin = new(StringComparer.OrdinalIgnoreCase); // each oldest first
    private SavedFile _file = new();
    private string? _path;
    private bool _dirty;
    private long _version;

    /// <summary>Raised when a live visit turns out to be the newer version (character, server, visit).</summary>
    public event Action<string, string, ZoneVisit>? FoundNewer;

    /// <summary>Goes up whenever a visit is settled.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>True once saved data was gone over (see <see cref="MarkApplied"/>).</summary>
    public bool Applied
    {
        get
        {
            lock (_gate)
            {
                return _file.Applied;
            }
        }
    }

    public void MarkApplied()
    {
        lock (_gate)
        {
            _file.Applied = true;
            _dirty = true;
        }

        Save();
    }

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _path = path;
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(path)) is { } saved)
                {
                    _file = saved;
                    _file.Logs = new Dictionary<string, LogPlace>(saved.Logs ?? new(), StringComparer.OrdinalIgnoreCase);
                    _file.Visits = (saved.Visits ?? new()).Where(v => v is not null && ZoneVersions.Find(v.Zone) is not null).ToList();
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _file = new SavedFile(); // the logs are read again
            }

            _byTwin = _file.Visits.GroupBy(v => ZoneVersions.Find(v.Zone)!.Original, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderBy(v => v.In).ToList(), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The seconds a log time is kept as.</summary>
    public static long Seconds(DateTime logTime) => logTime.Ticks / TimeSpan.TicksPerSecond;

    /// <summary>The name of the zone a log was in at <paramref name="logTime"/> (the log's own time), given the name the game wrote.</summary>
    public static string NameAt(string zone, DateTime logTime, string? character = null, string? server = null) =>
        Shared.Name(ZoneNames.Clean(zone), logTime, character, server); // a log's place saved before 1.34.1 can have the raw name

    /// <summary>The same for a UTC time.</summary>
    public static string NameAtUtc(string zone, DateTime utc, string? character = null, string? server = null) =>
        ZoneVersions.Find(zone = ZoneNames.Clean(zone)) is null ? zone : Shared.Name(zone, DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(), character, server);

    /// <summary>The same for a Unix time in seconds.</summary>
    public static string NameAtUnix(string zone, long unix, string? character = null, string? server = null) =>
        ZoneVersions.Find(zone = ZoneNames.Clean(zone)) is null ? zone : NameAtUtc(zone, DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime, character, server);

    public string Name(string zone, DateTime logTime, string? character = null, string? server = null)
    {
        if (ZoneVersions.Find(zone) is not { } twin)
        {
            return zone;
        }

        if (ZoneVersions.IsNewerRaw(twin, zone))
        {
            return twin.Newer;
        }

        long at = Seconds(logTime);
        lock (_gate)
        {
            if (!_byTwin.TryGetValue(twin.Original, out List<ZoneVisit>? visits))
            {
                return zone;
            }

            ZoneVisit? found = null;
            for (int i = visits.Count - 1; i >= 0; i--)
            {
                ZoneVisit v = visits[i];
                if (v.In > at + Slack || (v.Out > 0 && v.Out < at - Slack))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(character) && IsOf(v, character, server))
                {
                    found = v;
                    break;
                }

                // another of your characters on the server: used only when this one's own visit isn't known
                if (found is null && (string.IsNullOrEmpty(server) || v.Who.EndsWith("|" + server, StringComparison.OrdinalIgnoreCase))
                    && (v.Out > 0 || at - v.In < LongestOpen))
                {
                    found = v;
                    if (string.IsNullOrEmpty(character))
                    {
                        break;
                    }
                }
            }

            return found?.Newer == true ? twin.Newer : zone;
        }
    }

    /// <summary>
    /// The version when every settled visit to the zone on a day (any of your characters, or one) was the newer one; for what is saved per
    /// day, without a time.
    /// </summary>
    public string NameOnDay(string zone, DateTime day, string? character, string? server)
    {
        if (ZoneVersions.Find(zone) is not { } twin)
        {
            return zone;
        }

        if (ZoneVersions.IsNewerRaw(twin, zone))
        {
            return twin.Newer;
        }

        long from = Seconds(day.Date);
        long to = from + 86400;
        lock (_gate)
        {
            List<ZoneVisit> that = (_byTwin.GetValueOrDefault(twin.Original) ?? new())
                .Where(v => v.In < to && (v.Out == 0 ? v.In >= from : v.Out >= from) && v.Newer is not null
                            && (string.IsNullOrEmpty(server) || v.Who.EndsWith("|" + server, StringComparison.OrdinalIgnoreCase))
                            && (string.IsNullOrEmpty(character) || IsOf(v, character, server)))
                .ToList();
            return that.Count > 0 && that.All(v => v.Newer == true) ? twin.Newer : zone;
        }
    }

    private static bool IsOf(ZoneVisit v, string character, string? server) =>
        string.IsNullOrEmpty(server) ? v.Who.StartsWith(character + "|", StringComparison.OrdinalIgnoreCase)
            : v.Who.Equals(character + "|" + server, StringComparison.OrdinalIgnoreCase);

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        string who = characterName + "|" + serverName;
        ZoneVisit? open;
        lock (_gate)
        {
            open = _live.GetValueOrDefault(who);
        }

        if (message.StartsWith(Entered, StringComparison.Ordinal))
        {
            if (ZoneTracker.ParseZone(message) is { } zone)
            {
                ZoneVisit? next = Enter(who, zone, Seconds(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc).ToLocalTime()), open);
                lock (_gate)
                {
                    if (next is null)
                    {
                        _live.Remove(who);
                    }
                    else
                    {
                        _live[who] = next;
                    }
                }
            }

            return;
        }

        if (open is not null && !open.Sure && Settle(open, message) && open.Newer == true)
        {
            FoundNewer?.Invoke(characterName, serverName, open);
        }
    }

    /// <summary>A zone line: ends the visit that was open and starts one when the zone has two versions.</summary>
    private ZoneVisit? Enter(string who, string zone, long at, ZoneVisit? open)
    {
        ZoneTwin? twin = ZoneVersions.Find(zone);
        lock (_gate)
        {
            if (open is not null && open.Out == 0 && at > open.In)
            {
                open.Out = at;
                _dirty = true;
            }

            if (twin is null)
            {
                return null;
            }

            if (!_byTwin.TryGetValue(twin.Original, out List<ZoneVisit>? visits))
            {
                _byTwin[twin.Original] = visits = new List<ZoneVisit>();
            }

            // the same line read live and from the file, or from a log and its archive
            if (visits.LastOrDefault(v => Math.Abs(v.In - at) <= Slack && v.Who.Equals(who, StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                return same;
            }

            var visit = new ZoneVisit
            {
                Who = who.ToLowerInvariant(), Zone = zone, In = at,
                Newer = twin.NewerRaw.Length > 0 ? ZoneVersions.IsNewerRaw(twin, zone) : null,
                Sure = twin.NewerRaw.Length > 0,
            };
            int index = visits.Count;
            while (index > 0 && visits[index - 1].In > at)
            {
                index--;
            }

            visits.Insert(index, visit);
            _file.Visits.Add(visit);
            _dirty = true;
            return visit;
        }
    }

    /// <summary>Looks for a sign of the version in a line; true when the visit's answer changed.</summary>
    private bool Settle(ZoneVisit visit, ReadOnlySpan<char> message)
    {
        if (visit.Sure || ZoneVersions.Find(visit.Zone) is not { } twin || Sign(twin, message) is not { } sign)
        {
            return false;
        }

        bool? before = visit.Newer;
        lock (_gate)
        {
            if (sign.Sure)
            {
                visit.Sure = true;
                visit.Newer = sign.Newer;
            }
            else
            {
                visit.High += sign.Newer ? 1 : 0;
                visit.Low += sign.Newer ? 0 : 1;
                visit.Newer = visit.High == visit.Low ? visit.Newer : visit.High > visit.Low;
            }

            _dirty = true;
        }

        if (visit.Newer == before)
        {
            return false;
        }

        Interlocked.Increment(ref _version);
        return true;
    }

    /// <summary>What a line says about the version, and whether that alone settles it; null when it says nothing.</summary>
    private static (bool Newer, bool Sure)? Sign(ZoneTwin twin, ReadOnlySpan<char> message)
    {
        ArgumentNullException.ThrowIfNull(twin);
        if (message.Length < 12)
        {
            return null;
        }

        if (message.StartsWith("Channels: ", StringComparison.Ordinal))
        {
            return Joined(message, twin.NewerChannel) ? (true, true) : Joined(message, twin.OriginalChannel) ? (false, false) : null;
        }

        if (message.StartsWith("You have successfully reached your active zone path's destination: ", StringComparison.Ordinal))
        {
            return message.EndsWith(": Feerrott, the Dream.", StringComparison.Ordinal) && twin.Newer == "Feerrott, the Dream" ? (true, true) : null;
        }

        if (message[^1] == '!' && message.Length < 120)
        {
            int slain = message.IndexOf(" was slain by ", StringComparison.Ordinal);
            if (slain > 0)
            {
                return twin.NewerMobs.Contains(message[..slain].ToString()) ? (true, true) : null;
            }

            const string You = "You have slain ";
            if (message.StartsWith(You, StringComparison.Ordinal))
            {
                return twin.NewerMobs.Contains(message[You.Length..^1].ToString()) ? (true, true) : null;
            }
        }

        return message[^1] == ')' && message.Contains("(Lvl: ", StringComparison.Ordinal)
               && ConLineParser.TryParse(message, out string mob, out int level, out _)
               && ZoneVersions.IsNewer(twin, mob, level) is { } newer
            ? (newer, twin.NewerMobs.Contains(mob)) : null;
    }

    /// <summary>True when "Channels: 1=General(70), 2=HouseOfThule(12)" has the channel, with or without the number of a crowded one.</summary>
    private static bool Joined(ReadOnlySpan<char> message, string channel)
    {
        if (channel.Length == 0)
        {
            return false;
        }

        int at = message.IndexOf("=" + channel, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return false;
        }

        ReadOnlySpan<char> rest = message[(at + 1 + channel.Length)..].TrimStart("0123456789");
        return rest.IsEmpty || rest[0] == '(';
    }

    /// <summary>
    /// Reads what is new in a log (all of it the first time). Log readers call this before they start, so the names are known by the time
    /// they need them; when nothing is new it costs nothing. Only the stretches inside a zone with two versions are read line by line.
    /// </summary>
    public void Read(string path)
    {
        if (!LogFileName.TryParse(path, out string character, out string server))
        {
            if (Drops.ArchiveLogs.Parse(Path.GetFileName(path)) is not { } named)
            {
                return;
            }

            (character, server) = named;
        }

        using IDisposable cutGate = LogCutGate.Read(path);
        lock (_reading)
        {
            LogPlace place;
            ZoneVisit? open;
            string who = character + "|" + server;
            lock (_gate)
            {
                place = _file.Logs.GetValueOrDefault(path) ?? new LogPlace();
                open = place.Open > 0 ? _file.Visits.LastOrDefault(v => v.In == place.Open && v.Who.Equals(who, StringComparison.OrdinalIgnoreCase)) : null;
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                long offset = place.Offset;
                if (offset > stream.Length)
                {
                    offset = 0; // cut or replaced
                    open = null;
                }

                if (offset == stream.Length)
                {
                    return;
                }

                byte[] buffer = new byte[(int)Math.Min(ChunkSize, Math.Max(64 * 1024, stream.Length - offset))];
                stream.Position = offset;
                int held = 0;
                while (stream.Read(buffer, held, buffer.Length - held) is > 0 and int read)
                {
                    int length = held + read;
                    int end = Array.LastIndexOf(buffer, (byte)'\n', length - 1, length) + 1;
                    if (end == 0)
                    {
                        if (length < buffer.Length)
                        {
                            held = length;
                            continue;
                        }

                        end = length; // a line longer than the buffer: skipped
                    }

                    open = Lines(buffer.AsSpan(0, end), who, open);
                    offset += end;
                    held = length - end;
                    Array.Copy(buffer, end, buffer, 0, held);
                }

                lock (_gate)
                {
                    _file.Logs[path] = new LogPlace { Offset = offset, Open = open?.In ?? 0 };
                    if (open is not null && !path.Contains(Path.DirectorySeparatorChar + Drops.ArchiveLogs.FolderName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        _live.TryAdd(who, open); // still there: live lines can settle it
                    }

                    _dirty = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // read next time
            }
        }

        Save();
    }

    private ZoneVisit? Lines(ReadOnlySpan<byte> chunk, string who, ZoneVisit? open)
    {
        int at = 0;
        while (at < chunk.Length)
        {
            if (open is null || open.Sure)
            {
                int marker = chunk[at..].IndexOf(EnteredMarker); // nothing to find out until the next zone line
                if (marker < 0)
                {
                    break;
                }

                at = chunk[..(at + marker)].LastIndexOf((byte)'\n') + 1;
            }

            int length = chunk[at..].IndexOf((byte)'\n');
            ReadOnlySpan<byte> raw = length < 0 ? chunk[at..] : chunk.Slice(at, length);
            at = length < 0 ? chunk.Length : at + length + 1;
            if (raw.Length <= LogLineFormat.MessageOffset || raw.Length > 4096)
            {
                continue;
            }

            string line = Encoding.Latin1.GetString(raw).TrimEnd('\r');
            ReadOnlySpan<char> message = line.AsSpan(LogLineFormat.MessageOffset);
            if (message.StartsWith(Entered, StringComparison.Ordinal))
            {
                if (ZoneTracker.ParseZone(message) is { } zone && LogLineFormat.TryParseTimestamp(line, out DateTime time))
                {
                    open = Enter(who, zone, Seconds(time), open);
                }
            }
            else if (open is not null)
            {
                Settle(open, message);
            }
        }

        return open;
    }

    /// <summary>Writes the file when something changed.</summary>
    public void Save()
    {
        lock (_gate)
        {
            if (!_dirty || _path is null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_file));
                File.Move(temp, _path, overwrite: true);
                _dirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // written next time
            }
        }
    }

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
            if (_file.Logs.TryGetValue(path, out LogPlace? place))
            {
                place.Offset = Math.Max(0, place.Offset - bytes);
                _dirty = true;
            }
        }

        Save();
    }
}
