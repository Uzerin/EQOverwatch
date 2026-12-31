using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Progress;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Leveling;

/// <summary>
/// One task reward: the task, the zone the character was in, its level, the percent of a level the reward gave (legacy bonus taken out;
/// 0 at the level cap) and the AA points it gave, at <see cref="Time"/> (Unix seconds, UTC). No character names: these are what is shared.
/// </summary>
public sealed record TaskReward(string Task, string Zone, int Level, double Xp, int Aa, long Time);

/// <summary>A task reward with the server it was earned on (kept locally).</summary>
public sealed record ServerTaskReward(string Server, TaskReward Reward);

/// <summary>The task scanner's place in one log.</summary>
public sealed record TaskScanState(long Offset, string? Zone, int Level, int LegacyBonus);

/// <summary>Everyone's task rewards, summed per player, task, zone and level (from the shared service).</summary>
public sealed record SharedTaskRow(string Server, string Task, string Zone, int Level, string Player, double Xp, int Aa, int Completions);

/// <summary>A task in the Tasks list: its zone, the levels it was done at, how many times and by how many players.</summary>
public sealed record TaskSummary(string Task, string Zone, int MinLevel, int MaxLevel, int Completions, int Players);

/// <summary>One level of a task: the median of each player's reward per completion, how many times and by how many players.</summary>
public sealed record TaskLevel(int Level, double Xp, double Aa, int Completions, int Players);

/// <summary>A task's experience reward at a level: seen (median, completions, players) or estimated from the levels around it.</summary>
public sealed record TaskXpLevel(int Level, double Xp, int Completions, int Players, bool Estimated);

/// <summary>
/// Finds task rewards in a log. A task finishes with "Your task 'X' has been updated." and, in the same second, the reward's
/// "You gain experience! (N%)" (and at the level cap an ability point). A second that also has a kill (a mob slain, a corpse talking) is
/// usually a kill that moved the task along; it still counts as the reward when the task's replay timer started in that second, or when
/// the kill gave party or raid experience of its own (then the solo experience is the reward).
/// </summary>
public sealed partial class TaskRewardScanner
{
    private const char CarriageReturn = (char)13;

    [GeneratedRegex(@"^Your task '(?<task>.+)' has been updated\.$", RegexOptions.CultureInvariant)]
    private static partial Regex UpdatedLine();

    [GeneratedRegex(@"^You gain(?:ed)? (?:(?<kind>party|raid) )?experience(?: \(with a bonus\))?!(?: \((?<p>\d+(?:\.\d+)?)%\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex XpLine();

    [GeneratedRegex(@"^You have gained (?:a level|\d+ levels)! Welcome to level (?<level>\d+)!$", RegexOptions.CultureInvariant)]
    private static partial Regex LevelLine();

    [GeneratedRegex(@"^You have lost a level! Welcome back to level (?<level>\d+)!?$", RegexOptions.CultureInvariant)]
    private static partial Regex LostLevelLine();

    private readonly List<TaskReward> _found = new();
    private string? _zone;
    private int _level;
    private int _legacy;

    // The second being read: a task update, the solo experience, ability points and whether something died.
    private DateTime _second;
    private string? _task;
    private int _taskLevel;
    private string? _taskZone;
    private double _xp;
    private bool _gained;
    private int _aa;
    private bool _kill;
    private bool _groupGain;
    private bool _replay;
    private bool _levelUp;

    public TaskRewardScanner(TaskScanState? state = null)
    {
        _zone = state?.Zone;
        _level = state?.Level ?? 0;
        _legacy = state?.LegacyBonus ?? 0;
    }

    public string? Zone => _zone;
    public int Level => _level;
    public int LegacyBonus => _legacy;

    /// <summary>Reads one line's message at its log time.</summary>
    public void Feed(DateTime time, ReadOnlySpan<char> message)
    {
        if (time != _second)
        {
            Commit();
            _second = time;
        }

        if (message.Length < 12)
        {
            return;
        }

        if (message.StartsWith("Your task '", StringComparison.Ordinal))
        {
            Match updated = UpdatedLine().Match(message.ToString());
            if (updated.Success && _level > 0 && !string.IsNullOrEmpty(_zone))
            {
                _task = updated.Groups["task"].Value;
                _taskLevel = _level;
                _taskZone = _zone;
            }

            return;
        }

        if (message.StartsWith("You gain", StringComparison.Ordinal))
        {
            Match xp = XpLine().Match(message.ToString());
            if (!xp.Success)
            {
                return;
            }

            if (xp.Groups["kind"].Success)
            {
                _kill = true; // party or raid experience comes from a kill
                _groupGain = true;
                return;
            }

            _gained = true;
            if (xp.Groups["p"].Success)
            {
                double shown = double.Parse(xp.Groups["p"].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                _xp += _levelUp ? Experience.LevelUpExp.AtOldLevel(shown, _level) ?? shown : shown; // a level-up's is a percent of the new level
                _levelUp = false;
            }

            return;
        }

        if (message.StartsWith("You have received a replay timer for '", StringComparison.Ordinal))
        {
            _replay = true; // the task is done
            return;
        }

        if (message.StartsWith("You have entered ", StringComparison.Ordinal))
        {
            if (ZoneTracker.ParseZone(message) is { } zone)
            {
                _zone = zone;
            }

            return;
        }

        if (message.StartsWith("You have gained an ability point", StringComparison.Ordinal))
        {
            _aa++;
            return;
        }

        if (message.StartsWith("You have gained ", StringComparison.Ordinal) || message.StartsWith("You have lost a level", StringComparison.Ordinal))
        {
            Match level = LevelLine().Match(message.ToString());
            if (!level.Success)
            {
                level = LostLevelLine().Match(message.ToString());
            }

            if (level.Success && int.TryParse(level.Groups["level"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            {
                _levelUp = n == _level + 1 && message.StartsWith("You have gained a level!", StringComparison.Ordinal);
                _level = n;
            }

            return;
        }

        if (Roster.RosterLineParser.TryParseLevelLoss(message, out int lowered))
        {
            _level = lowered;
            return;
        }

        if (message.StartsWith("You have slain ", StringComparison.Ordinal)
            || ((message.Contains(" was slain by ", StringComparison.Ordinal) || message.Contains(" has been slain by ", StringComparison.Ordinal))
                && !Parsing.DeathLines.IsNoKill(message, DateTime.SpecifyKind(time, DateTimeKind.Local).ToUniversalTime()))
            || message.Contains("'s corpse says", StringComparison.Ordinal))
        {
            _kill = true;
            return;
        }

        if (message.StartsWith("Your legacy", StringComparison.Ordinal) && ProgressStore.LegacyBonus(message.ToString()) is { } bonus)
        {
            _legacy = bonus;
        }
    }

    // The second is over: a task update with solo experience (or an AA point) and no kill was a reward.
    private void Commit()
    {
        if (_task is not null && _taskZone is not null && _gained && (_xp > 0 || _aa > 0) && (!_kill || _replay || _groupGain))
        {
            long time = new DateTimeOffset(DateTime.SpecifyKind(_second, DateTimeKind.Local)).ToUnixTimeSeconds();
            _found.Add(new TaskReward(_task, _taskZone, _taskLevel, Math.Round(_xp / (1 + (_legacy / 100.0)), 4), _aa, time));
        }

        _task = null;
        _taskZone = null;
        _xp = 0;
        _gained = false;
        _aa = 0;
        _kill = false;
        _groupGain = false;
        _replay = false;
        _levelUp = false;
    }

    /// <summary>Ends the second in progress and returns every reward found so far (and forgets them).</summary>
    public IReadOnlyList<TaskReward> Finish()
    {
        Commit();
        var found = _found.ToList();
        _found.Clear();
        return found;
    }

    /// <summary>Reads a log from <paramref name="state"/>'s offset to the end (shared, so EQ can keep writing).</summary>
    public static (IReadOnlyList<TaskReward> Rewards, TaskScanState State) ScanLog(string path, TaskScanState? state)
    {
        var scanner = new TaskRewardScanner(state);
        long offset = state?.Offset ?? 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        if (offset > stream.Length)
        {
            offset = 0; // the log was cut or replaced: read it again
            scanner = new TaskRewardScanner();
        }

        stream.Position = offset;
        var buffer = new byte[1 << 20];
        var carry = new List<byte>();
        long lineStart = offset;
        long position = offset;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            int from = 0;
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] != (byte)'\n')
                {
                    continue;
                }

                string line;
                if (carry.Count > 0)
                {
                    carry.AddRange(new ArraySegment<byte>(buffer, from, i - from));
                    line = Encoding.UTF8.GetString(carry.ToArray());
                    carry.Clear();
                }
                else
                {
                    line = Encoding.UTF8.GetString(buffer, from, i - from);
                }

                position += (i - from) + 1;
                from = i + 1;
                lineStart = position;
                line = line.TrimEnd(CarriageReturn);
                if (LogLineFormat.TryParseTimestamp(line, out DateTime time))
                {
                    int close = line.IndexOf("] ", StringComparison.Ordinal);
                    if (close > 0)
                    {
                        scanner.Feed(time, line.AsSpan(close + 2));
                    }
                }
            }

            if (from < read)
            {
                carry.AddRange(new ArraySegment<byte>(buffer, from, read - from));
                position += read - from;
            }
        }

        // a last line without its newline is half-written: it is read next time
        return (scanner.Finish(), new TaskScanState(lineStart, scanner.Zone, scanner.Level, scanner.LegacyBonus));
    }
}

/// <summary>Your own task rewards, read from your logs a little at a time, kept in a JSON file with what has been shared. Thread-safe.</summary>
public sealed class TaskRewardStore : ILogPositions
{
    /// <summary>2: tasks finished by a kill count (1.25.1); older files are read again from the logs.</summary>
    private const int FileVersion = 2;

    private sealed class SavedFile
    {
        public int Version { get; set; } = FileVersion;
        public Dictionary<string, TaskScanState> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ServerTaskReward> Rewards { get; set; } = new();
        public Dictionary<string, long> SharedThrough { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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
                if (File.Exists(path) && JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(path)) is { } saved && saved.Version == FileVersion)
                {
                    _file = new SavedFile
                    {
                        Logs = new Dictionary<string, TaskScanState>(saved.Logs ?? new(), StringComparer.OrdinalIgnoreCase),
                        Rewards = (saved.Rewards ?? new()).Where(r => r?.Reward?.Task is not null && !string.IsNullOrEmpty(r.Server))
                            .Select(r => r.Reward.Zone is { } zone ? r with { Reward = r.Reward with { Zone = Maps.ZoneNames.Clean(zone) } } : r).ToList(),
                        SharedThrough = new Dictionary<string, long>(saved.SharedThrough ?? new(), StringComparer.OrdinalIgnoreCase),
                    };
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _file = new SavedFile(); // a damaged file starts empty; the logs are read again
            }
        }
    }

    /// <summary>Once every log's visits are known: rewards from the newer version of a zone get its name.</summary>
    public int SplitZones()
    {
        int moved = 0;
        lock (_gate)
        {
            for (int i = 0; i < _file.Rewards.Count; i++)
            {
                ServerTaskReward r = _file.Rewards[i];
                string zone = Maps.ZoneVisits.NameAtUnix(r.Reward.Zone, r.Reward.Time, null, r.Server);
                if (zone != r.Reward.Zone)
                {
                    _file.Rewards[i] = r with { Reward = r.Reward with { Zone = zone } };
                    moved++;
                }
            }
        }

        if (moved > 0)
        {
            Save();
        }

        return moved;
    }

    /// <summary>A log's level where its last scan stopped, put right (see <see cref="LevelingStore.CorrectLevels"/>).</summary>
    public void SetLevel(string path, int level)
    {
        lock (_gate)
        {
            if (_file.Logs.TryGetValue(path, out TaskScanState? state) && state.Level != level)
            {
                _file.Logs[path] = state with { Level = level };
            }
        }
    }

    /// <summary>Reads what is new in each log and keeps the rewards found. Returns how many were found.</summary>
    public int Scan(IEnumerable<(string Path, string Server)> logs)
    {
        int found = 0;
        foreach ((string path, string server) in logs)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(server) || !File.Exists(path))
            {
                continue;
            }

            using IDisposable reading = LogCutGate.Read(path);
            TaskScanState? state;
            SavedFile file;
            lock (_gate)
            {
                file = _file;
                state = file.Logs.GetValueOrDefault(path);
            }

            try
            {
                Maps.ZoneVisits.Shared.Read(path);
                (IReadOnlyList<TaskReward> rewards, TaskScanState next) = TaskRewardScanner.ScanLog(path, state);
                string? character = Parsing.LogFileName.TryParse(path, out string named, out _) ? named : null;
                rewards = rewards.Select(r => r with { Zone = Maps.ZoneVisits.NameAtUnix(r.Zone, r.Time, character, server) }).ToList();
                lock (_gate)
                {
                    if (!ReferenceEquals(file, _file))
                    {
                        continue; // the saved file was loaded meanwhile: it may hold these already
                    }

                    _file.Logs[path] = next;
                    _file.Rewards.AddRange(rewards.Select(r => new ServerTaskReward(server.ToLowerInvariant(), r)));
                    found += rewards.Count;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // tried again next time
            }
        }

        Save();
        return found;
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
            if (_file.Logs.TryGetValue(path, out TaskScanState? state))
            {
                _file.Logs[path] = state with { Offset = Math.Max(0, state.Offset - bytes) };
            }

        }

        Save();
    }

    /// <summary>Your rewards on a server.</summary>
    public IReadOnlyList<TaskReward> Rewards(string server)
    {
        lock (_gate)
        {
            return _file.Rewards.Where(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).Select(r => r.Reward).ToList();
        }
    }

    /// <summary>The servers you have rewards on.</summary>
    public IReadOnlyList<string> Servers()
    {
        lock (_gate)
        {
            return _file.Rewards.Select(r => r.Server).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>Rewards on a server not shared yet.</summary>
    public IReadOnlyList<TaskReward> Unshared(string server)
    {
        lock (_gate)
        {
            long through = _file.SharedThrough.GetValueOrDefault(server.ToLowerInvariant());
            return _file.Rewards.Where(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase) && r.Reward.Time > through)
                .Select(r => r.Reward).OrderBy(r => r.Time).ToList();
        }
    }

    public void MarkShared(string server, long through)
    {
        lock (_gate)
        {
            _file.SharedThrough[server.ToLowerInvariant()] = through;
        }

        Save();
    }

    /// <summary>After your shared leveling was taken down: everything is shared again next time.</summary>
    public void ForgetShared(string server)
    {
        lock (_gate)
        {
            _file.SharedThrough.Remove(server.ToLowerInvariant());
        }

        Save();
    }

    private void Save()
    {
        string json;
        string? path;
        lock (_gate)
        {
            path = _path;
            json = JsonSerializer.Serialize(_file);
        }

        if (path is null)
        {
            return;
        }

        try
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; saved next time
        }
    }
}

/// <summary>Lists tasks and their rewards per level from your own rewards and everyone's shared ones.</summary>
public static class TaskXpRanking
{
    /// <summary>Your own rewards as rows (player "you").</summary>
    public static IEnumerable<SharedTaskRow> Rows(string server, IEnumerable<TaskReward> rewards) =>
        rewards.GroupBy(r => (r.Task, r.Zone, r.Level))
            .Select(g => new SharedTaskRow(server, g.Key.Task, g.Key.Zone, g.Key.Level, "you", g.Sum(r => r.Xp), g.Sum(r => r.Aa), g.Count()));

    /// <summary>
    /// Every task in the rows, A to Z. Some tasks can be done in many zones: the zone shown is the one it was done in most, with how many
    /// others ("Valdeholm +2").
    /// </summary>
    public static IReadOnlyList<TaskSummary> List(IEnumerable<SharedTaskRow> rows) =>
        rows.Where(r => r.Completions > 0)
            .GroupBy(r => r.Task.ToLowerInvariant())
            .Select(g =>
            {
                var zones = g.GroupBy(r => r.Zone.ToLowerInvariant()).OrderByDescending(z => z.Sum(r => r.Completions)).ThenBy(z => z.Key).ToList();
                string zone = zones[0].First().Zone + (zones.Count > 1 ? " +" + (zones.Count - 1).ToString(CultureInfo.InvariantCulture) : string.Empty);
                return new TaskSummary(g.First().Task, zone, g.Min(r => r.Level), g.Max(r => r.Level), g.Sum(r => r.Completions),
                    g.Select(r => r.Player).Distinct().Count());
            })
            .OrderBy(t => t.Task, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>One task's rewards per level, highest level first: the median of each player's reward per completion at that level.</summary>
    public static IReadOnlyList<TaskLevel> ByLevel(IEnumerable<SharedTaskRow> rows, string task) =>
        rows.Where(r => r.Completions > 0 && r.Task.Equals(task, StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => r.Level)
            .Select(g =>
            {
                var players = g.GroupBy(r => r.Player).Select(p => (Xp: p.Sum(r => r.Xp) / p.Sum(r => r.Completions), Aa: (double)p.Sum(r => r.Aa) / p.Sum(r => r.Completions)))
                    .ToList();
                return new TaskLevel(g.Key, Median(players.Select(p => p.Xp)), Median(players.Select(p => p.Aa)), g.Sum(r => r.Completions), players.Count);
            })
            .OrderByDescending(l => l.Level)
            .ToList();

    /// <summary>Levels seen before levels nobody has done are estimated.</summary>
    public const int EstimateFrom = 3;

    /// <summary>How far past the lowest and highest seen level estimates go.</summary>
    public const int EstimateBeyond = 2;

    /// <summary>The widest gap between two seen levels that is filled with estimates; a wider one is too far to guess.</summary>
    public const int EstimateGap = 6;

    /// <summary>
    /// A task's experience reward per level, highest first: the levels seen, and once <see cref="EstimateFrom"/> levels are seen, the
    /// missing ones between them and up to <see cref="EstimateBeyond"/> past each end, estimated. A reward shrinks smoothly as a share
    /// of a level, so an estimate follows the curve (log-linear) between the seen levels either side, or the trend of the nearest two
    /// past the ends.
    /// </summary>
    public static IReadOnlyList<TaskXpLevel> XpByLevel(IEnumerable<SharedTaskRow> rows, string task, int maxLevel = 130)
    {
        List<TaskXpLevel> seen = ByLevel(rows, task).Where(l => l.Xp > 0)
            .Select(l => new TaskXpLevel(l.Level, l.Xp, l.Completions, l.Players, false)).OrderBy(l => l.Level).ToList();
        var all = new List<TaskXpLevel>(seen);
        if (seen.Count >= EstimateFrom)
        {
            int low = Math.Max(1, seen[0].Level - EstimateBeyond);
            int high = Math.Min(maxLevel, seen[^1].Level + EstimateBeyond);
            for (int level = low; level <= high; level++)
            {
                if (seen.Any(s => s.Level == level))
                {
                    continue;
                }

                TaskXpLevel a, b;
                int next = seen.FindIndex(s => s.Level > level);
                if (next <= 0)
                {
                    (a, b) = next == 0 ? (seen[0], seen[1]) : (seen[^2], seen[^1]);
                    if (b.Level - a.Level > EstimateGap)
                    {
                        continue; // the nearest two are too far apart to show a trend
                    }
                }
                else
                {
                    (a, b) = (seen[next - 1], seen[next]);
                    if (b.Level - a.Level > EstimateGap)
                    {
                        continue;
                    }
                }

                double t = (double)(level - a.Level) / (b.Level - a.Level);
                double xp = Math.Exp(Math.Log(a.Xp) + (Math.Log(b.Xp) - Math.Log(a.Xp)) * t);
                all.Add(new TaskXpLevel(level, Math.Round(xp, 3), 0, 0, true));
            }
        }

        return all.OrderByDescending(l => l.Level).ToList();
    }

    /// <summary>A task's ability point reward per level, highest first (levels where it gave any).</summary>
    public static IReadOnlyList<TaskLevel> AaByLevel(IEnumerable<SharedTaskRow> rows, string task) =>
        ByLevel(rows, task).Where(l => l.Aa > 0).ToList();

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
        {
            return 0;
        }

        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>The upload body: gzip JSON with short keys (task, zone, level, xp, aa, time).</summary>
    public static byte[] Pack(IReadOnlyList<TaskReward> rewards)
    {
        string json = JsonSerializer.Serialize(new
        {
            format = HttpLevelingService.TaskFormat,
            version = 1,
            tasks = rewards.Select(r => new { n = r.Task, z = r.Zone, l = r.Level, x = r.Xp, a = r.Aa, t = r.Time }),
        });
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            gzip.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    /// <summary>Reads the service's answer: { rows: [{ v, n, z, l, p, x, a, c }] }.</summary>
    public static IReadOnlyList<SharedTaskRow> Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var rows = new List<SharedTaskRow>();
        if (doc.RootElement.TryGetProperty("rows", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement r in list.EnumerateArray())
            {
                string task = r.TryGetProperty("n", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
                if (task.Length == 0)
                {
                    continue;
                }

                rows.Add(new SharedTaskRow(
                    r.TryGetProperty("v", out JsonElement v) ? (v.GetString() ?? string.Empty).ToLowerInvariant() : string.Empty,
                    task,
                    r.TryGetProperty("z", out JsonElement z) ? z.GetString() ?? string.Empty : string.Empty,
                    r.GetProperty("l").GetInt32(),
                    "p" + r.GetProperty("p").GetInt32().ToString(CultureInfo.InvariantCulture),
                    r.GetProperty("x").GetDouble(),
                    r.TryGetProperty("a", out JsonElement a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0,
                    r.GetProperty("c").GetInt32()));
            }
        }

        return rows;
    }
}
