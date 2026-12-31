using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Leveling;

/// <summary>A stretch with the server it was played on (kept locally; the server is the upload's address, not part of the stretch).</summary>
public sealed record ServerStretch(string Server, LevelingStretch Stretch);

/// <summary>
/// Your own leveling stretches, read from your logs a little at a time (each log carries on from where the last scan stopped), kept in
/// a JSON file with what has been shared so far. Thread-safe.
/// </summary>
public sealed class LevelingStore : ILogPositions
{
    /// <summary>Stretches older than this are dropped (zones and experience change over time).</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(730);

    /// <summary>
    /// 2: stretches carry coin and AA points, and levels are kept. 3: the power-leveling rule of 1.0.84 (bursts over 30 and 60 seconds,
    /// with 5 minutes either side). Older files are read again from the logs.
    /// </summary>
    private const int FileVersion = 3;

    private sealed class SavedFile
    {
        public int Version { get; set; }
        public Dictionary<string, List<LevelEvent>> Levels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, LevelingScanState> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ServerStretch> Stretches { get; set; } = new();
        public Dictionary<string, long> SharedThrough { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>True once stretches from before 1.30.3 were checked for Lesson of the Devoted.</summary>
        public bool LessonChecked { get; set; }

        /// <summary>True once stretches from before 1.33.7, when a death ended Lesson of the Devoted, were checked for it.</summary>
        public bool LessonDeathsChecked { get; set; }

        /// <summary>True once stretches from before 1.34.3, which had the bonus of experience potions in them, were checked for it.</summary>
        public bool PotionsChecked { get; set; }

        /// <summary>True once stretches from before 1.33.7 were given what their kills would have given alone.</summary>
        public bool SizesChecked { get; set; }

        /// <summary>True once stretches from before 1.34.3, which missed most lost levels, were checked for them.</summary>
        public bool LevelsChecked { get; set; }

        /// <summary>True once everything shared before the service took group sizes was sent again with them.</summary>
        public bool SizesShared { get; set; }

        /// <summary>Servers whose shared leveling had boosted stretches: taken down and shared again.</summary>
        public List<string> Resend { get; set; } = new();
    }

    private readonly object _gate = new();
    private SavedFile _file = new();
    private string? _path;

    public event Action? Changed;

    /// <summary>
    /// True when the file was made under an older rule: the logs are read again, so whatever this install shared must be taken down and
    /// shared again. Cleared with <see cref="ReadAgainHandled"/>.
    /// </summary>
    public bool ReadAgain { get; private set; }

    public void ReadAgainHandled() => ReadAgain = false;

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _path = path;
            try
            {
                if (File.Exists(path))
                {
                    SavedFile? saved = JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(path));
                    ReadAgain = saved is not null && saved.Version < FileVersion; // shared under the old rule, here or by a copy with the same id
                    if (saved is not null && saved.Version >= FileVersion)
                    {
                        _file = new SavedFile
                        {
                            Version = FileVersion,
                            Levels = new Dictionary<string, List<LevelEvent>>(saved.Levels ?? new(), StringComparer.OrdinalIgnoreCase),
                            Logs = new Dictionary<string, LevelingScanState>(saved.Logs ?? new(), StringComparer.OrdinalIgnoreCase),
                            Stretches = (saved.Stretches ?? new()).Where(s => s?.Stretch?.Zone is not null && !string.IsNullOrEmpty(s.Server))
                                .Select(s => s with { Stretch = s.Stretch with { Zone = Maps.ZoneNames.Clean(s.Stretch.Zone) } }).ToList(),
                            SharedThrough = new Dictionary<string, long>(saved.SharedThrough ?? new(), StringComparer.OrdinalIgnoreCase),
                            LessonChecked = saved.LessonChecked,
                            LessonDeathsChecked = saved.LessonDeathsChecked,
                            PotionsChecked = saved.PotionsChecked,
                            SizesChecked = saved.SizesChecked,
                            LevelsChecked = saved.LevelsChecked,
                            SizesShared = saved.SizesShared,
                            Resend = saved.Resend ?? new(),
                        };
                        RemoveRepeats(_file);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _file = new SavedFile(); // a damaged file starts empty; the logs are read again
            }
        }
    }

    /// <summary>Boxed characters in one group can have the very same stretch, but no more of them than a group holds.</summary>
    private const int MostAlike = 6;

    /// <summary>
    /// Up to 1.29.6 the first log could be added again at every start. A log's levels were repeated with its stretches, so they tell how
    /// often; without levels, more copies of a stretch than a group has characters are repeats.
    /// </summary>
    private static void RemoveRepeats(SavedFile file)
    {
        int extra = 0;
        foreach (string path in file.Levels.Keys.ToList())
        {
            List<LevelEvent> levels = file.Levels[path] ?? new();
            List<IGrouping<LevelEvent, LevelEvent>> alike = levels.GroupBy(l => l).ToList();
            if (alike.Count < levels.Count)
            {
                extra += alike.Min(g => g.Count()) - 1;
                file.Levels[path] = alike.Select(g => g.Key).ToList();
            }
        }

        var left = new Dictionary<ServerStretch, int>();
        foreach (IGrouping<ServerStretch, ServerStretch> alike in file.Stretches.GroupBy(s => s))
        {
            int count = alike.Count();
            count = extra > 0 && count > extra ? count - extra : count;
            left[alike.Key] = count > MostAlike ? 1 : count;
        }

        file.Stretches.RemoveAll(s => left[s]-- <= 0);
    }

    /// <summary>Reads what is new in each log (<c>Path</c>, <c>Server</c>) and keeps the stretches found. Returns how many were found.</summary>
    public int Scan(IEnumerable<(string Path, string Server)> logs, DateTime nowUtc)
    {
        int found = 0;
        foreach ((string path, string server) in logs)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(server) || !File.Exists(path))
            {
                continue;
            }

            using IDisposable reading = LogCutGate.Read(path);
            LevelingScanState? state;
            SavedFile file;
            lock (_gate)
            {
                file = _file;
                state = file.Logs.GetValueOrDefault(path);
            }

            try
            {
                Maps.ZoneVisits.Shared.Read(path);
                (IReadOnlyList<LevelingStretch> stretches, LevelingScanState next, IReadOnlyList<LevelEvent> levels) = LevelingScanner.ScanLogWithLevels(path, state);
                string? character = Parsing.LogFileName.TryParse(path, out string named, out _) ? named : null;
                stretches = stretches.Select(s => s with { Zone = Maps.ZoneVisits.NameAtUnix(s.Zone, s.Start, character, server) }).ToList();
                lock (_gate)
                {
                    if (!ReferenceEquals(file, _file))
                    {
                        continue; // the saved file was loaded meanwhile: it may hold these already
                    }

                    _file.Logs[path] = next;
                    if (levels.Count > 0)
                    {
                        if (!_file.Levels.TryGetValue(path, out List<LevelEvent>? list))
                        {
                            _file.Levels[path] = list = new List<LevelEvent>();
                        }

                        list.AddRange(levels);
                    }

                    _file.Stretches.AddRange(stretches.Select(s => new ServerStretch(server.ToLowerInvariant(), s)));
                    found += stretches.Count;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // tried again next time
            }
        }

        lock (_gate)
        {
            Save(); // leveling is kept for good
        }

        Changed?.Invoke();
        return found;
    }

    /// <summary>Servers to take this install's leveling down on and share it again (see <see cref="ForgetShared"/>).</summary>
    public IReadOnlyList<string> Resend
    {
        get
        {
            lock (_gate)
            {
                return _file.Resend.ToList();
            }
        }
    }

    /// <summary>
    /// Once: stretches read before 1.30.3 counted kills under Lesson of the Devoted at double experience, and those from before 1.33.7
    /// did after a death; those from before 1.34.3 have the bonus of experience potions in them. The logs that have either are read
    /// for their gains, and each stretch made from those is put at its normal experience. Returns the logs that have it.
    /// Call it before <see cref="Scan"/>.
    /// </summary>
    public IReadOnlyList<string> CorrectLessons(IEnumerable<(string Path, string Server)> logs)
    {
        SavedFile file;
        lock (_gate)
        {
            file = _file;
            if (file.LessonChecked && file.LessonDeathsChecked && file.PotionsChecked)
            {
                return Array.Empty<string>();
            }

            if (file.Stretches.Count == 0 && file.Logs.Count == 0)
            {
                file.LessonChecked = file.LessonDeathsChecked = file.PotionsChecked = true; // everything will be read with the boost known
                return Array.Empty<string>();
            }
        }

        var used = new List<string>();
        var corrected = new HashSet<int>(); // boxed characters have the same stretches: each log corrects its own copy
        bool all = true;
        foreach ((string path, string server) in logs)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    continue;
                }

                using IDisposable reading = LogCutGate.Read(path);
                if (!((!file.LessonChecked || !file.LessonDeathsChecked) && Experience.LessonHistory.Used(path)) && !Experience.LessonHistory.PotionUsed(path))
                {
                    continue;
                }

                used.Add(path);
                IReadOnlyList<Experience.LessonHistory.Gain> gains = Experience.LessonHistory.Gains(path);
                long offset;
                lock (_gate)
                {
                    offset = file.Logs.GetValueOrDefault(path)?.Offset ?? 0;
                }

                Experience.LessonState? lesson = Experience.LessonClock.FromLog(path, offset).State;
                lock (_gate)
                {
                    if (file.Logs.TryGetValue(path, out LevelingScanState? state))
                    {
                        file.Logs[path] = state with { Lesson = lesson }; // still on where the last scan stopped
                    }

                    Correct(file, server, gains, corrected);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                all = false; // looked at again next time
            }
        }

        lock (_gate)
        {
            file.LessonChecked = file.LessonDeathsChecked = all;
            file.PotionsChecked = all;
            file.Stretches.RemoveAll(s => s.Stretch.Kills == 0); // every kill in it had a boost that isn't known
            Save();
        }

        return used;
    }

    private static void Correct(SavedFile file, string server, IReadOnlyList<Experience.LessonHistory.Gain> gains, HashSet<int> corrected)
    {
        foreach (bool group in new[] { false, true })
        {
            List<Experience.LessonHistory.Gain> kind = gains.Where(g => g.Group == group).ToList();
            var starts = new Dictionary<long, int>(); // the first gain of each second
            for (int i = 0; i < kind.Count; i++)
            {
                starts.TryAdd(new DateTimeOffset(DateTime.SpecifyKind(kind[i].Time, DateTimeKind.Local)).ToUnixTimeSeconds(), i);
            }

            var done = new HashSet<long>();
            for (int s = 0; s < file.Stretches.Count; s++)
            {
                (string on, LevelingStretch stretch) = file.Stretches[s];
                if (stretch.Group != group || corrected.Contains(s) || !on.Equals(server, StringComparison.OrdinalIgnoreCase)
                    || done.Contains(stretch.Start) || !starts.TryGetValue(stretch.Start, out int first))
                {
                    continue;
                }

                var own = kind.Skip(first).Take(stretch.Kills).ToList();
                double withPotion = own.Sum(g => g.WithPotion);
                double normal = own.Sum(g => g.Normal);
                bool potion = !file.PotionsChecked && Math.Abs(withPotion - stretch.Xp) <= 0.001 && Math.Abs(withPotion - normal) > 0.001;
                bool raw = !file.LessonChecked && Math.Abs(own.Sum(g => g.Xp) - stretch.Xp) <= 0.001;
                if (own.Count < stretch.Kills || !(raw || potion || Math.Abs(own.Sum(g => g.Before) - stretch.Xp) <= 0.001) || Math.Abs(normal - stretch.Xp) <= 0.001)
                {
                    continue; // another character's stretch, or nothing in it was boosted
                }

                // Kills whose boost isn't known go, with their share of the time.
                int clear = own.Count(g => !g.Unclear);
                double share = clear / (double)own.Count;
                file.Stretches[s] = new ServerStretch(on, stretch with
                {
                    Xp = Math.Round(normal, 4),
                    Alone = group ? Math.Round(own.Sum(g => g.Alone), 4) : 0,
                    Kills = clear,
                    Seconds = clear == own.Count ? stretch.Seconds : Math.Round(stretch.Seconds * share, 1),
                    Copper = clear == own.Count ? stretch.Copper : (long)(stretch.Copper * share),
                    Aa = clear == own.Count ? stretch.Aa : (int)(stretch.Aa * share),
                });
                corrected.Add(s);
                done.Add(stretch.Start);
                // What a death left doubled is put right there when everything is sent again with its group sizes (ShareSizes).
                if ((raw || potion) && stretch.Start <= file.SharedThrough.GetValueOrDefault(on) && !file.Resend.Contains(on, StringComparer.OrdinalIgnoreCase))
                {
                    file.Resend.Add(on);
                }
            }
        }
    }

    /// <summary>
    /// Once: stretches read before 1.33.7 don't have what their kills would have given alone. The logs are read for their gains and the
    /// group at the time; nothing else about a stretch changes, and one whose log is gone counts as a full group.
    /// Call it after <see cref="CorrectLessons"/> and before <see cref="Scan"/>. Returns how many stretches got it.
    /// </summary>
    public int AddGroupSizes(IEnumerable<(string Path, string Server)> logs)
    {
        SavedFile file;
        lock (_gate)
        {
            file = _file;
            if (file.SizesChecked)
            {
                return 0;
            }
        }

        int added = 0;
        bool all = true;
        var sized = new HashSet<int>(); // boxed characters can have the same stretches: each log gives its own copy
        if (file.Stretches.Count > 0 || file.Logs.Count > 0)
        {
            foreach ((string path, string server) in logs)
            {
                try
                {
                    long offset;
                    lock (_gate)
                    {
                        offset = file.Logs.GetValueOrDefault(path)?.Offset ?? 0;
                    }

                    if (offset == 0 || !File.Exists(path))
                    {
                        continue;
                    }

                    using IDisposable reading = LogCutGate.Read(path);
                    IReadOnlyList<Experience.LessonHistory.Gain> gains = Experience.LessonHistory.Gains(path);
                    var group = Experience.KillSetting.FromLog(path, offset);
                    lock (_gate)
                    {
                        if (file.Logs.TryGetValue(path, out LevelingScanState? state))
                        {
                            file.Logs[path] = state with { Group = group.Save(string.Empty, DateTime.MinValue) };
                        }

                        added += AddSizes(file, server, gains, sized);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    all = false; // looked at again next time
                }
            }
        }

        lock (_gate)
        {
            file.SizesChecked = all;
            Save();
        }

        return added;
    }

    private static int AddSizes(SavedFile file, string server, IReadOnlyList<Experience.LessonHistory.Gain> gains, HashSet<int> sized)
    {
        int added = 0;
        List<Experience.LessonHistory.Gain> party = gains.Where(g => g.Group).ToList();
        var starts = new Dictionary<long, int>(); // the first gain of each second
        for (int i = 0; i < party.Count; i++)
        {
            starts.TryAdd(new DateTimeOffset(DateTime.SpecifyKind(party[i].Time, DateTimeKind.Local)).ToUnixTimeSeconds(), i);
        }

        var done = new HashSet<long>();
        for (int s = 0; s < file.Stretches.Count; s++)
        {
            (string on, LevelingStretch stretch) = file.Stretches[s];
            if (!stretch.Group || stretch.Alone > 0 || stretch.Xp <= 0 || sized.Contains(s) || !on.Equals(server, StringComparison.OrdinalIgnoreCase)
                || done.Contains(stretch.Start) || !starts.TryGetValue(stretch.Start, out int first))
            {
                continue;
            }

            var own = party.Skip(first).Take(stretch.Kills).ToList();
            if (own.Count < stretch.Kills || Math.Abs(own.Sum(g => g.Normal) - stretch.Xp) > 0.001)
            {
                continue; // another character's stretch, or one with gains left out
            }

            file.Stretches[s] = new ServerStretch(on, stretch with { Alone = Math.Round(own.Sum(g => g.Alone), 4) });
            sized.Add(s);
            done.Add(stretch.Start);
            added++;
        }

        return added;
    }

    /// <summary>
    /// Once: up to 1.34.2 a level lowered at the Priest of Discord ("You LOST 41 levels!") or by a death was missed, so what followed
    /// counted at the old level. The end of each log played in the last <see cref="LevelsBack"/> is read for them; stretches that were shared
    /// already are shared again. Call it before <see cref="Scan"/>. Returns the logs whose level now is another one, with that level.
    /// </summary>
    public IReadOnlyList<(string Path, int Level)> CorrectLevels(IEnumerable<(string Path, string Server)> logs, DateTime nowUtc)
    {
        SavedFile file;
        lock (_gate)
        {
            file = _file;
            if (file.LevelsChecked)
            {
                return Array.Empty<(string, int)>();
            }
        }

        var changed = new List<(string, int)>();
        var corrected = new HashSet<int>(); // boxed characters can have the same stretches: each log corrects its own copy
        bool all = true;
        foreach ((string path, string server) in logs)
        {
            try
            {
                long offset;
                lock (_gate)
                {
                    offset = file.Logs.GetValueOrDefault(path)?.Offset ?? 0;
                }

                if (offset == 0 || !File.Exists(path) || nowUtc - File.GetLastWriteTimeUtc(path) > LevelsBack)
                {
                    continue;
                }

                using IDisposable reading = LogCutGate.Read(path);
                (List<(long Time, int Was, int Level)> gains, int level, int from) = LoweredGains(path, offset);
                if (level == 0)
                {
                    continue;
                }

                lock (_gate)
                {
                    if (file.Logs.TryGetValue(path, out LevelingScanState? state) && state.Level != level)
                    {
                        file.Logs[path] = state with { Level = level, LoweredFrom = from };
                        changed.Add((path, level));
                    }

                    var at = new Dictionary<long, (int Was, int Level)>();
                    foreach ((long time, int was, int now) in gains)
                    {
                        at.TryAdd(time, (was, now));
                    }

                    var done = new HashSet<long>();
                    for (int s = 0; s < file.Stretches.Count; s++)
                    {
                        (string on, LevelingStretch stretch) = file.Stretches[s];
                        if (!corrected.Contains(s) && on.Equals(server, StringComparison.OrdinalIgnoreCase) && at.TryGetValue(stretch.Start, out var levels)
                            && stretch.Level == levels.Was && levels.Was != levels.Level && done.Add(stretch.Start))
                        {
                            file.Stretches[s] = new ServerStretch(on, stretch with { Level = levels.Level });
                            corrected.Add(s);
                            if (stretch.Start <= file.SharedThrough.GetValueOrDefault(on) && !file.Resend.Contains(on, StringComparer.OrdinalIgnoreCase))
                            {
                                file.Resend.Add(on);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                all = false; // looked at again next time
            }
        }

        lock (_gate)
        {
            file.LevelsChecked = all;
            Save();
        }

        return changed;
    }

    /// <summary>How long ago a log was last written for <see cref="CorrectLevels"/> to read it.</summary>
    public static readonly TimeSpan LevelsBack = TimeSpan.FromDays(60);

    /// <summary>The experience gained after levels were lost, with the level it was counted at before 1.34.3 and the right one; then the
    /// level at <paramref name="end"/> bytes and the one it was lowered from (both 0 when no level was lost).</summary>
    private static (List<(long Time, int Was, int Level)> Gains, int Level, int From) LoweredGains(string path, long end, long maxBytes = 32L * 1024 * 1024)
    {
        var gains = new List<(long, int, int)>();
        int was = 0, level = 0, from = 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long stop = Math.Min(end, stream.Length);
        long position = Math.Max(0, stop - maxBytes);
        stream.Position = position;
        using var reader = new StreamReader(stream, System.Text.Encoding.Latin1, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
        if (position > 0)
        {
            position += (reader.ReadLine()?.Length ?? 0) + 2; // part of a line
        }

        while (position < stop && reader.ReadLine() is { } line)
        {
            position += line.Length + 2;
            if (line.Length <= Parsing.LogLineFormat.MessageOffset + 4 || line[Parsing.LogLineFormat.MessageOffset] != 'Y')
            {
                continue;
            }

            ReadOnlySpan<char> message = line.AsSpan(Parsing.LogLineFormat.MessageOffset);
            if (Roster.RosterLineParser.TryParseLevelLoss(message, out int lost, out int lowered))
            {
                was = was == 0 ? lowered + lost : was;
                from = Math.Max(from, lowered + lost);
                level = lowered;
            }
            else if (level > 0 && Roster.RosterLineParser.TryParseLevelUp(message, out int gained))
            {
                was = level = gained; // both readings agree again
                from = gained > from ? 0 : from;
            }
            else if (level > 0 && message.StartsWith("You gain", StringComparison.Ordinal) && message.Contains("experience", StringComparison.Ordinal)
                && Parsing.LogLineFormat.TryParseTimestamp(line, out DateTime time))
            {
                gains.Add((new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Local)).ToUnixTimeSeconds(), was, level));
            }
        }

        return (gains, level, from);
    }

    /// <summary>Once the service takes group sizes: everything shared before is sent again with them (it is updated there, not added twice).</summary>
    public void ShareSizes()
    {
        lock (_gate)
        {
            if (_file.SizesShared || !_file.SizesChecked)
            {
                return;
            }

            _file.SizesShared = true;
            _file.SharedThrough.Clear();
            Save();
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
            if (_file.Logs.TryGetValue(path, out LevelingScanState? state))
            {
                _file.Logs[path] = state with { Offset = Math.Max(0, state.Offset - bytes) };
            }

            Save();
        }
    }

    /// <summary>The levels a log's character reached, oldest first.</summary>
    public IReadOnlyList<LevelEvent> Levels(string path)
    {
        lock (_gate)
        {
            return _file.Levels.TryGetValue(path, out List<LevelEvent>? list) ? list.OrderBy(l => l.Time).ToList() : Array.Empty<LevelEvent>();
        }
    }

    /// <summary>Once every log's visits are known: stretches in the newer version of a zone get its name. Returns how many did.</summary>
    public int SplitZones()
    {
        int moved = 0;
        lock (_gate)
        {
            for (int i = 0; i < _file.Stretches.Count; i++)
            {
                var s = _file.Stretches[i];
                string zone = Maps.ZoneVisits.NameAtUnix(s.Stretch.Zone, s.Stretch.Start, null, s.Server);
                if (zone != s.Stretch.Zone)
                {
                    _file.Stretches[i] = s with { Stretch = s.Stretch with { Zone = zone } };
                    moved++;
                }
            }

            if (moved > 0)
            {
                Save();
            }
        }

        if (moved > 0)
        {
            Changed?.Invoke();
        }

        return moved;
    }

    /// <summary>Your stretches on <paramref name="server"/>.</summary>
    public IReadOnlyList<LevelingStretch> Stretches(string server)
    {
        lock (_gate)
        {
            return _file.Stretches.Where(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).Select(s => s.Stretch).ToList();
        }
    }

    /// <summary>Every server you have stretches on.</summary>
    public IReadOnlyList<string> Servers()
    {
        lock (_gate)
        {
            return _file.Stretches.Select(s => s.Server).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>Stretches on <paramref name="server"/> not shared yet.</summary>
    public IReadOnlyList<LevelingStretch> Unshared(string server)
    {
        lock (_gate)
        {
            long through = _file.SharedThrough.GetValueOrDefault(server);
            return _file.Stretches.Where(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase) && s.Stretch.Start > through)
                .Select(s => s.Stretch).ToList();
        }
    }

    /// <summary>Forgets what was shared on <paramref name="server"/>, so everything is shared again next time (after a take-down).</summary>
    public void ForgetShared(string server)
    {
        lock (_gate)
        {
            _file.SharedThrough.Remove(server);
            _file.Resend.RemoveAll(s => s.Equals(server, StringComparison.OrdinalIgnoreCase));
            Save();
        }
    }

    /// <summary>Marks the stretches on <paramref name="server"/> up to <paramref name="through"/> (Unix seconds) as shared.</summary>
    public void MarkShared(string server, long through)
    {
        lock (_gate)
        {
            _file.SharedThrough[server] = Math.Max(_file.SharedThrough.GetValueOrDefault(server), through);
            Save();
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = _path + ".tmp";
            _file.Version = FileVersion;
            File.WriteAllText(temp, JsonSerializer.Serialize(_file));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; the next change tries again
        }
    }
}

/// <summary>Everyone's shared leveling on one server: a row per player, zone, band and solo/group, plus every zone seen there.</summary>
/// <param name="Sizes">True when the service takes what the kills would have given alone.</param>
public sealed record SharedLeveling(IReadOnlyList<LevelingRow> Rows, IReadOnlyList<string> Zones, int Players, bool Sizes = false);

/// <summary>The shared leveling service (the drops worker's /v1/leveling endpoints).</summary>
public interface ILevelingService
{
    /// <summary>Uploads stretches (no names). False when the service says it was uploaded too recently.</summary>
    Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<LevelingStretch> stretches, CancellationToken cancellation = default);

    /// <summary>Everyone else's leveling on <paramref name="server"/> (this install's own rows, sent as <paramref name="id"/>, left out).</summary>
    Task<SharedLeveling> DownloadAsync(string server, string id, CancellationToken cancellation = default);

    /// <summary>Everyone else's leveling on every live and TLP server at once, each row with its server.</summary>
    Task<SharedLeveling> DownloadAllAsync(string id, CancellationToken cancellation = default) => DownloadAsync("all", id, cancellation);

    /// <summary>Takes down everything this install shared for leveling on <paramref name="server"/> (task rewards too).</summary>
    Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default);

    /// <summary>Uploads task rewards (no names). False when the service says it was uploaded too recently.</summary>
    Task<bool> UploadTasksAsync(string server, string id, string key, IReadOnlyList<TaskReward> rewards, CancellationToken cancellation = default) =>
        Task.FromResult(true);

    /// <summary>Everyone else's task rewards on every live and TLP server, per player, task, zone and level.</summary>
    Task<IReadOnlyList<SharedTaskRow>> DownloadAllTasksAsync(string id, CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<SharedTaskRow>>(Array.Empty<SharedTaskRow>());

    /// <summary>Uploads hot zones your logs showed (no names). False when the service can't take them now.</summary>
    Task<bool> UploadHotZonesAsync(string server, string id, string key, IReadOnlyList<HotZoneSighting> sightings, CancellationToken cancellation = default) =>
        Task.FromResult(true);

    /// <summary>The hot zones everyone shared, on every server.</summary>
    Task<IReadOnlyList<HotZoneSighting>> DownloadHotZonesAsync(CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<HotZoneSighting>>(Array.Empty<HotZoneSighting>());

    /// <summary>Uploads what normal kills gave by level and zone (no names), replacing what was shared before. False when it's too soon.</summary>
    Task<bool> UploadExpLevelsAsync(string server, string id, string key, IReadOnlyList<Experience.ExpCell> cells, CancellationToken cancellation = default) =>
        Task.FromResult(true);

    /// <summary>What everyone else's normal kills gave, on every server.</summary>
    Task<IReadOnlyList<Experience.ExpCell>> DownloadExpLevelsAsync(string id, CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<Experience.ExpCell>>(Array.Empty<Experience.ExpCell>());
}

public sealed class HttpLevelingService : ILevelingService
{
    public const string Format = "EQOverwatchLeveling";
    public const string TaskFormat = "EQOverwatchTasks";

    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpLevelingService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    /// <summary>The upload body: gzip JSON with short keys (zone, level, group, seconds, xp, kills, start).</summary>
    public static byte[] Pack(IReadOnlyList<LevelingStretch> stretches)
    {
        string json = JsonSerializer.Serialize(new
        {
            format = Format,
            version = 2, // 2: made under the power-leveling rule of 1.0.84 (the server refuses older files)
            stretches = stretches.Select(s => new { z = s.Zone, l = s.Level, g = s.Group ? 1 : 0, s = s.Seconds, x = s.Xp, k = s.Kills, t = s.Start, c = s.Copper, a = s.Aa, e = Math.Round(s.Alone, 4) }),
        });
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            gzip.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    public async Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<LevelingStretch> stretches, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_base, $"v1/leveling/{Uri.EscapeDataString(server.ToLowerInvariant())}/{Uri.EscapeDataString(id)}"));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new ByteArrayContent(Pack(stretches));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UploadTasksAsync(string server, string id, string key, IReadOnlyList<TaskReward> rewards, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_base, $"v1/tasks/{Uri.EscapeDataString(server.ToLowerInvariant())}/{Uri.EscapeDataString(id)}"));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new ByteArrayContent(TaskXpRanking.Pack(rewards));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<SharedTaskRow>> DownloadAllTasksAsync(string id, CancellationToken cancellation = default)
    {
        var address = new Uri(_base, $"v1/tasks/all?skip={Uri.EscapeDataString(id)}");
        using HttpResponseMessage response = await _http.GetAsync(address, cancellation).ConfigureAwait(false);
        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return TaskXpRanking.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task<bool> UploadHotZonesAsync(string server, string id, string key, IReadOnlyList<HotZoneSighting> sightings, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_base, $"v1/hotzones/{Uri.EscapeDataString(server.ToLowerInvariant())}/{Uri.EscapeDataString(id)}"));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(HotZones.Pack(sightings), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.NotFound)
        {
            return false; // tried again at the next sync
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<HotZoneSighting>> DownloadHotZonesAsync(CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(new Uri(_base, "v1/hotzones/all"), cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return Array.Empty<HotZoneSighting>();
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return HotZones.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task<bool> UploadExpLevelsAsync(string server, string id, string key, IReadOnlyList<Experience.ExpCell> cells, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_base, $"v1/explevels/{Uri.EscapeDataString(server.ToLowerInvariant())}/{Uri.EscapeDataString(id)}"));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new ByteArrayContent(Experience.ExpByLevel.Pack(cells));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.NotFound)
        {
            return false;
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<Experience.ExpCell>> DownloadExpLevelsAsync(string id, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(new Uri(_base, $"v1/explevels/all?skip={Uri.EscapeDataString(id)}"), cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return Array.Empty<Experience.ExpCell>();
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return Experience.ExpByLevel.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task<SharedLeveling> DownloadAsync(string server, string id, CancellationToken cancellation = default)
    {
        var address = new Uri(_base, $"v1/leveling/{Uri.EscapeDataString(server.ToLowerInvariant())}?skip={Uri.EscapeDataString(id)}");
        using HttpResponseMessage response = await _http.GetAsync(address, cancellation).ConfigureAwait(false);
        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_base, $"v1/leveling/{Uri.EscapeDataString(server.ToLowerInvariant())}/{Uri.EscapeDataString(id)}"));
        request.Headers.Add("X-Install-Key", key);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the service's answer: { rows: [{ z, b, g, p, s, x, k }], zones: [...], players }.</summary>
    public static SharedLeveling Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        var rows = new List<LevelingRow>();
        if (root.TryGetProperty("rows", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement r in list.EnumerateArray())
            {
                rows.Add(new LevelingRow(
                    r.GetProperty("z").GetString() ?? string.Empty, r.GetProperty("b").GetInt32(), r.GetProperty("g").GetInt32() == 1,
                    "p" + r.GetProperty("p").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    r.GetProperty("s").GetDouble(), r.GetProperty("x").GetDouble(), r.GetProperty("k").GetInt32(),
                    r.TryGetProperty("c", out JsonElement c) && c.ValueKind == JsonValueKind.Number ? c.GetInt64() : 0,
                    r.TryGetProperty("a", out JsonElement a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0,
                    r.TryGetProperty("q", out JsonElement q) && q.ValueKind == JsonValueKind.Number && q.GetInt32() == 1,
                    r.TryGetProperty("v", out JsonElement v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? string.Empty).ToLowerInvariant() : string.Empty,
                    r.TryGetProperty("e", out JsonElement e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0));
            }
        }

        var zones = new List<string>();
        if (root.TryGetProperty("zones", out JsonElement z) && z.ValueKind == JsonValueKind.Array)
        {
            zones.AddRange(z.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0));
        }

        int players = root.TryGetProperty("players", out JsonElement p) && p.TryGetInt32(out int n) ? n : 0;
        return new SharedLeveling(rows.Where(r => r.Zone.Length > 0).ToList(), zones, players,
            root.TryGetProperty("sizes", out JsonElement sizes) && sizes.ValueKind == JsonValueKind.True);
    }

    private static async Task ThrowIfFailed(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string message = $"The leveling service answered {(int)response.StatusCode}.";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("error", out JsonElement error) && error.GetString() is { Length: > 0 } text)
            {
                message = text;
            }
        }
        catch (JsonException)
        {
        }

        throw new HttpRequestException(message, null, response.StatusCode);
    }
}
