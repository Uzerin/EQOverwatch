using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Models;

namespace EQOverwatch.App.ViewModels;

// The fight list is kept on disk (fights.json.gz), with how far each log was read, so the app reads only what the logs gained each time
// it opens. Fights older than 30 days are kept as summaries (raid boss fights in full); opening one reads its few minutes again.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan FightCacheSaveEvery = TimeSpan.FromMinutes(30);

    /// <summary>How far each log and archived month was read (by full path).</summary>
    private readonly Dictionary<string, LogMark> _logMarks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Logs whose fights were read but whose loot, drops, experience and progress were not (the app closed during the read).</summary>
    private readonly Dictionary<string, DateTime?> _pendingOthers = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentQueue<EncounterSnapshot> _evicted = new();
    private readonly Dictionary<string, DateTime> _opened = new(StringComparer.Ordinal);
    private readonly HashSet<string> _opening = new(StringComparer.Ordinal);
    private bool _fightCacheLoaded;
    private bool _hadFightCache;
    private bool _fightHistoryNoticeShown;
    private DateTime _nextFightCacheSave = DateTime.MaxValue;
    private int _fightCacheSaving;

    /// <summary>Shown over a fight's details while its full detail is read from the logs again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFightDetailNote))]
    private string _fightDetailNote = string.Empty;

    public bool HasFightDetailNote => FightDetailNote.Length > 0;

    private string? FightCachePath => _dataDirectory is null ? null : Path.Combine(_dataDirectory, FightCache.FileName);

    /// <summary>
    /// At start, before the live catch-up: reads the saved fight list into the history list. Fights from where the live meter starts are
    /// left out (the catch-up reads them again); that point is moved back past any fight still going on at it.
    /// </summary>
    private async Task LoadFightCacheAsync(DateTime liveFrom)
    {
        _pipeline.HistoricalDps.AppendImports = true;
        _pipeline.HistoricalDps.SummarizeOnClose = fight =>
            fight.StartTime < _clock().AddDays(-FightCache.FullDetailDays) && !IsRaidBoss(fight.TargetName, fight.Zone);
        _pipeline.LiveDps.Evicted = _evicted.Enqueue; // fights past the live list's limit go to the history list
        _liveFrom = liveFrom;
        string? path = FightCachePath;
        FightCacheData? data = path is null ? null : await Task.Run(() => FightCache.Load(path));
        _hadFightCache = data is not null;
        if (data is not null)
        {
            DateTime from = liveFrom;
            foreach (EncounterSnapshot fight in data.Fights.OrderByDescending(f => f.StartTime))
            {
                if (fight.StartTime < from && fight.EndTime + FightJoin >= from)
                {
                    from = fight.StartTime;
                }
            }

            _liveFrom = from;
            _pipeline.HistoricalDps.Restore(data.Fights.Where(f => f.StartTime < from));
            foreach ((string log, LogMark mark) in data.Marks)
            {
                _logMarks[log] = mark;
            }

            foreach ((string log, DateTime? since) in data.Pending ?? new Dictionary<string, DateTime?>())
            {
                _pendingOthers[log] = since;
            }
        }

        _fightCacheLoaded = true;
        _nextFightCacheSave = DateTime.UtcNow + FightCacheSaveEvery;
        Volatile.Write(ref _trimMemoryAt, (DateTime.UtcNow + TimeSpan.FromMinutes(5)).Ticks); // once the start-up reads are through
    }

    /// <summary>Every tick: fights the live list let go join the history list; every 30 minutes the fight list is saved.</summary>
    private void RefreshFightHistory(DateTime nowUtc)
    {
        if (!_evicted.IsEmpty)
        {
            var moved = new List<EncounterSnapshot>();
            while (_evicted.TryDequeue(out EncounterSnapshot? fight))
            {
                moved.Add(fight);
            }

            _pipeline.HistoricalDps.Restore(moved);
        }

        if (nowUtc >= _nextFightCacheSave)
        {
            _nextFightCacheSave = nowUtc + FightCacheSaveEvery;
            SaveFightCacheSoon();
        }

        // Memory the big reads and saves used is handed back to Windows, never during a fight (it pauses the app for a moment).
        long trimAt = Volatile.Read(ref _trimMemoryAt);
        if (trimAt != 0 && nowUtc.Ticks >= trimAt && !IsInCombat)
        {
            Volatile.Write(ref _trimMemoryAt, 0);
            _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true));
        }
    }

    private long _trimMemoryAt;

    /// <summary>
    /// True when a periodic log scan has something to read: a watched log grew, or the list of logs changed, since its last run
    /// (<paramref name="seen"/> keeps what it saw). Always true until live monitoring runs.
    /// </summary>
    private bool LogsGrew(ref long seen, int logCount)
    {
        if (!_pipeline.IsLiveRunning)
        {
            return true;
        }

        long now = unchecked(LogTailService.Growth * 4099 + logCount);
        if (now == seen)
        {
            return false;
        }

        seen = now;
        return true;
    }

    /// <summary>Saves the fight list in the background (once at a time).</summary>
    private void SaveFightCacheSoon()
    {
        if (Interlocked.Exchange(ref _fightCacheSaving, 1) == 1)
        {
            return;
        }

        FightCacheData? data = FightCacheNow();
        string? path = FightCachePath;
        string? signature = data is null ? null : FightCacheSignature(data);
        if (data is null || path is null || signature == _savedFightCache)
        {
            Volatile.Write(ref _fightCacheSaving, 0); // nothing new since the last save: the big file is not written again
            return;
        }

        _savedFightCache = signature;

        _ = Task.Run(() =>
        {
            try
            {
                FightCache.Save(path, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the next save tries again
            }
            finally
            {
                Volatile.Write(ref _fightCacheSaving, 0);
                Volatile.Write(ref _trimMemoryAt, (DateTime.UtcNow + TimeSpan.FromSeconds(30)).Ticks);
            }
        });
    }

    private string? _savedFightCache;

    /// <summary>What the saved fight list holds, in short: the fights (count, last end, procs looked for) and how far each log was read.</summary>
    internal static string FightCacheSignature(FightCacheData data)
    {
        long marks = 0;
        foreach ((string log, LogMark mark) in data.Marks)
        {
            marks = unchecked(marks * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(log) + mark.Size * 7 + mark.Until.Ticks);
        }

        DateTime last = data.Fights.Count == 0 ? DateTime.MinValue : data.Fights.Max(f => f.EndTime);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{data.Fights.Count}|{last.Ticks}|{data.Marks.Count}|{marks}|{data.Pending?.Count ?? 0}|{data.Fights.Count(f => f.ProcsRead)}");
    }

    /// <summary>The final save when the app closes.</summary>
    private void SaveFightCacheNow()
    {
        if (FightCacheNow() is { } data && FightCachePath is { } path)
        {
            try
            {
                FightCache.Save(path, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the fights are read again from the logs next time
            }
        }
    }

    /// <summary>
    /// What to save: every finished fight (history and live), and how far each log was read. A read in progress counts up to where it
    /// got: its logs' fights to there, and the rest of what it reads (loot, drops, experience, progress) is left for next time.
    /// </summary>
    private FightCacheData? FightCacheNow()
    {
        if (!_fightCacheLoaded || _dataDirectory is null)
        {
            return null; // saving before the saved list was read would lose it
        }

        var marks = new Dictionary<string, LogMark>(_logMarks, StringComparer.OrdinalIgnoreCase);
        var pending = new Dictionary<string, DateTime?>(_pendingOthers, StringComparer.OrdinalIgnoreCase);
        if (_reloadingAll && _inFlight.Count > 0)
        {
            DateTime reached = _pipeline.HistoricalDps.LogClock - TimeSpan.FromMinutes(2);
            foreach ((string log, DateTime? since) in _inFlight)
            {
                if (!_inFlightState.TryGetValue(log, out LogFileState? state))
                {
                    continue;
                }

                if (_fightsPhaseDone)
                {
                    marks[log] = new LogMark(state.Size, state.Last ?? DateTime.MinValue);
                }
                else if (reached > (since ?? DateTime.MinValue) && reached > DateTime.MinValue.AddYears(1))
                {
                    marks[log] = new LogMark(-1, reached); // read to here: the next open goes on from it
                }
                else
                {
                    continue;
                }

                pending[log] = Earlier(pending, log, since);
            }
        }

        DateTime cutoff = _clock().AddDays(-FightCache.FullDetailDays);
        List<EncounterSnapshot> fights = _pipeline.HistoricalDps.CompletedNow().Concat(_pipeline.LiveDps.CompletedNow())
            .Select(f => f.StartTime < cutoff && !IsRaidBoss(f.TargetName, f.Zone) ? FightCache.Summarize(f) : f)
            .ToList();
        return new FightCacheData(fights, marks, pending);
    }

    private static string OpenedKey(EncounterSnapshot fight) =>
        string.Join("|", fight.TargetName.ToLowerInvariant(), fight.Server.ToLowerInvariant(), fight.StartTime.Ticks / TimeSpan.TicksPerSecond);

    /// <summary>A summarized fight was picked: its few minutes are read from the logs again for its full detail.</summary>
    private void OpenSummaryIfNeeded(EncounterRowViewModel? row)
    {
        FightDetailNote = string.Empty;
        if (row?.Snapshot is not { IsSummary: true } fight)
        {
            return;
        }

        string key = OpenedKey(fight);
        if (!_opening.Add(key))
        {
            FightDetailNote = fight.DetailsSaved ? "Reading this fight's details…" : "Reading this fight's details from your logs…";
            return;
        }

        FightDetailNote = fight.DetailsSaved ? "Reading this fight's details…" : "Reading this fight's details from your logs…";
        _ = OpenSummaryAsync(fight, row.IsImported, key);
    }

    private async Task OpenSummaryAsync(EncounterSnapshot fight, bool imported, string key)
    {
        long historyShown = -1;
        try
        {
            switch (await RestoreFullFightAsync(fight, imported, spans: null, () => historyShown = HistoryVersionShown()))
            {
                case FightRestore.LogMissing:
                    ShowDetailNote(fight, "This fight's log is no longer there: only its summary is kept.");
                    return;
                case FightRestore.NotFound:
                    ShowDetailNote(fight, "This fight could not be found in your logs again: only its summary is kept.");
                    return;
                case FightRestore.Restored:
                    ShowDetailNote(fight, string.Empty);
                    ShowReplacedFights(historyShown);
                    RefreshParticipants();
                    return;
                default:
                    ShowDetailNote(fight, string.Empty);
                    return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            ShowDetailNote(fight, "Could not read this fight's details: " + ex.Message);
        }
        finally
        {
            _opening.Remove(key);
            ReadOlderProcsIfNeeded(); // detail kept on disk from before procs were looked for, or a fight that stays a summary
        }
    }

    private enum FightRestore { Restored, LogMissing, NotFound, NotInList }

    /// <summary>
    /// Reads a summarized fight's few minutes from the logs again and puts the full fight in its place. <paramref name="spans"/> (the
    /// first and last line times of the logs) can be worked out once for many fights; null reads them now.
    /// </summary>
    private async Task<FightRestore> RestoreFullFightAsync(EncounterSnapshot fight, bool imported, IReadOnlyList<LogFileState>? spans, Action? replacing = null)
    {
        (FightRestore found, EncounterSnapshot? full) = await FindFullFightAsync(fight, spans);
        if (full is null)
        {
            return found;
        }

        replacing?.Invoke();
        bool replaced = (imported ? (Core.Services.DpsTrackerService)_pipeline.HistoricalDps : _pipeline.LiveDps).Replace(fight, full)
                        || _pipeline.HistoricalDps.Replace(fight, full);
        return replaced ? FightRestore.Restored : FightRestore.NotInList;
    }

    /// <summary>Reads a summarized fight's few minutes from the logs again: the full fight, or why there is none (nothing is replaced).</summary>
    private async Task<(FightRestore Result, EncounterSnapshot? Full)> FindFullFightAsync(EncounterSnapshot fight, IReadOnlyList<LogFileState>? spans)
    {
        if (fight.DetailsSaved && _dataDirectory is { } data
            && await Task.Run(() => new FightDetailStore(data).Load(fight)) is { } saved)
        {
            return (FightRestore.Restored, saved); // its detail was kept on disk: no need to read the logs
        }

        (FightRestore result, EncounterSnapshot? full) = await FindInLogsAsync(fight, spans);
        if (full is not null)
        {
            _opened[OpenedKey(fight)] = DateTime.UtcNow;
            _opened[OpenedKey(full)] = DateTime.UtcNow;
        }

        return (result, full);
    }

    /// <summary>Reads a fight's few minutes from the logs: the fight as they have it, or why there is none.</summary>
    private async Task<(FightRestore Result, EncounterSnapshot? Full)> FindInLogsAsync(EncounterSnapshot fight, IReadOnlyList<LogFileState>? spans)
    {
        DateTime from = fight.StartTime.AddMinutes(-2);
        DateTime to = fight.EndTime.AddMinutes(1);
        spans ??= await Task.Run(() => TrackedLogPaths().Select(p => LogRecheck.Read(p, WhoOf(p))).ToList());
        string server = "|" + fight.Server.ToLowerInvariant();
        List<string> paths = spans
            .Where(s => fight.Server.Length == 0 || s.Who.EndsWith(server, StringComparison.Ordinal) || !s.Who.Contains('|', StringComparison.Ordinal))
            .Where(s => s.First <= to && s.Last >= from)
            .Select(s => s.Path).ToList();
        if (paths.Count == 0)
        {
            return (FightRestore.LogMissing, null);
        }

        IReadOnlyList<EncounterSnapshot> found = await _pipeline.ReadWindowAsync(paths, from, to);
        EncounterSnapshot? full = found
            .Where(f => f.TargetName.Equals(fight.TargetName, StringComparison.OrdinalIgnoreCase)
                        && Math.Abs((f.StartTime - fight.StartTime).TotalSeconds) <= 5)
            .OrderByDescending(f => f.TotalDamage).FirstOrDefault();
        if (full is null)
        {
            return (FightRestore.NotFound, null);
        }

        return (FightRestore.Restored, full with { Server = fight.Server.Length > 0 ? fight.Server : full.Server });
    }

    /// <summary>The history list's version when the fight list shows it, or -1 when it changed since (read before fights are replaced).</summary>
    private long HistoryVersionShown() =>
        _pipeline.HistoricalDps.Snapshot.Version is var now && now == _lastHistoricalVersion ? now : -1;

    /// <summary>
    /// Shows fights that were swapped for fuller copies in their own rows: a rebuilt list would drop the fights picked for a combined
    /// parse. When something else changed too (<paramref name="shown"/> is -1), the next refresh rebuilds the list as usual.
    /// </summary>
    private void ShowReplacedFights(long shown)
    {
        DpsSnapshot imported = _pipeline.HistoricalDps.Snapshot;
        SyncEncounters(_pipeline.LiveDps.Snapshot, imported, rebuild: false);
        if (shown >= 0)
        {
            _lastHistoricalVersion = imported.Version;
        }
    }

    private void ShowDetailNote(EncounterSnapshot fight, string note)
    {
        if (SelectedEncounter?.Snapshot is { } shown && OpenedKey(shown) == OpenedKey(fight))
        {
            FightDetailNote = note;
        }
    }

    /// <summary>
    /// Once, the first time this version opens with logs but no saved fight list: says the app reads every log once (a new install, or an
    /// update from an older version).
    /// </summary>
    private void ShowFightHistoryNotice()
    {
        if (_fightHistoryNoticeShown || _hadFightCache || _restoring || _isShutDown || ExistingLogPaths().Count == 0)
        {
            return;
        }

        _fightHistoryNoticeShown = true;
        RequestSave();
        bool updating = _allLogsLoadOffered || _bossHistory.Fights().Any();
        string what =
            "EQ Overwatch is reading all of your logs once, so every fight you have ever had is in the Encounter DPS list. After that it " +
            "only reads what is new each time it opens.\n\n" +
            "• Triggers, timers, overlays and the live DPS meter work as usual while it reads.\n" +
            "• Reading pauses while you are in combat.\n" +
            "• If you close the app, it continues where it stopped next time.\n\n" +
            "The bar at the top shows how far it got.";
        _dialogs.Inform(updating ? "New in v1.14.0: your whole fight history" : "Reading your logs", what);
    }

    // ───────────────────────── Settings: app data size ─────────────────────────

    /// <summary>"App data: 52 MB · fights 9 MB · drops 13 MB · loot 13 MB · other 17 MB".</summary>
    [ObservableProperty]
    private string _appDataSizeText = string.Empty;

    /// <summary>Adds up the app's own files (each time Settings opens).</summary>
    public void RefreshAppDataSize()
    {
        if (_dataDirectory is null || !Directory.Exists(_dataDirectory))
        {
            AppDataSizeText = string.Empty;
            return;
        }

        long fights = 0, drops = 0, loot = 0, other = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(_dataDirectory, "*", SearchOption.AllDirectories))
            {
                long bytes = FileBytes(file);
                string name = Path.GetFileName(file).ToLowerInvariant();
                if (name.StartsWith("fights.", StringComparison.Ordinal))
                {
                    fights += bytes;
                }
                else if (name.StartsWith("drops", StringComparison.Ordinal))
                {
                    drops += bytes;
                }
                else if (name.StartsWith("loot", StringComparison.Ordinal))
                {
                    loot += bytes;
                }
                else
                {
                    other += bytes;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // what was counted is shown
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        AppDataSizeText = $"App data: {Size(fights + drops + loot + other, culture)} · fights {Size(fights, culture)} · drops {Size(drops, culture)}" +
                          $" · loot {Size(loot, culture)} · other {Size(other, culture)}";
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        if (_dataDirectory is not null)
        {
            _dialogs.ShowInFolder(_dataDirectory, select: false);
        }
    }
}
