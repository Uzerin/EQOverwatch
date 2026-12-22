using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.App.ViewModels;

// Every start, and Recheck All Logs in Settings: reads only what the logs gained since the app last read them (a new log, or one that
// was rewritten, is read whole) for everything the app learns from logs (fights, loot, drops, experience, progress and tells, and
// players and guilds, which come with the fights). The first time, that is every log from its first line. Live play comes first: the
// reading is on low priority and waits while a fight is in progress.
public sealed partial class MainViewModel
{
    /// <summary>The newest part of the logs read into the live DPS meter at start (the rest is read in the background).</summary>
    internal static readonly TimeSpan StartCatchUp = TimeSpan.FromHours(1);

    /// <summary>A live combat line this recent counts as a fight in progress: old history waits.</summary>
    internal static readonly TimeSpan FightPause = TimeSpan.FromSeconds(15);

    /// <summary>A fight that ended this close before where a read starts is read again too (it may go on after that point).</summary>
    private static readonly TimeSpan FightJoin = TimeSpan.FromSeconds(30);

    private bool _reloadingAll;
    private DateTime _reloadStartedUtc;
    private long _loadTotal;
    private long _loadDone;
    private long _fightBytes;
    private string _loadPart = string.Empty;
    private readonly List<(string Part, long Bytes)> _loadParts = new();
    private readonly Dictionary<string, long> _stepBytes = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _reloadSummaryUntil = DateTime.MinValue;
    private (DateTime? Utc, int Logs, long Bytes) _lastRecheck;

    /// <summary>True while the logs' history is being read (the bar at the top).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTablesHeld))]
    private bool _isHistoryLoading;

    /// <summary>
    /// While history loads, only the Encounter DPS tab and the overlays keep updating; every other table waits and catches up once the
    /// load is complete (its changes are kept, so the next tick after the load rebuilds it).
    /// </summary>
    public bool HoldTables => _reloadingAll;

    /// <summary>"Updates when history finishes loading" above a tab whose tables wait for the load.</summary>
    public bool ShowTablesHeld => IsHistoryLoading && SelectedMainTab is 0 or LootTab or RaidTab or ProgressTab;

    [ObservableProperty]
    private double _historyLoadPercent;

    /// <summary>"Loading history 42% · drops", or "… · paused while you fight".</summary>
    [ObservableProperty]
    private string _historyLoadText = string.Empty;

    [ObservableProperty]
    private string _historyLoadTip = string.Empty;

    [ObservableProperty]
    private bool _isHistoryLoadPaused;

    /// <summary>"+1,204 drops · +12 items · +3 players" for a few seconds after a reload.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReloadSummary))]
    private string _reloadSummary = string.Empty;

    public bool HasReloadSummary => ReloadSummary.Length > 0;

    /// <summary>Under Recheck All Logs: "Checked 2 min ago: 3 logs had new lines (4.1 MB read)".</summary>
    [ObservableProperty]
    private string _recheckStatus = string.Empty;

    internal static readonly TimeSpan ReloadSummaryShown = TimeSpan.FromSeconds(10);

    /// <summary>A file of the reload is done: its bytes count toward the bar.</summary>
    private void LoadStep(string path)
    {
        if (_reloadingAll)
        {
            _loadDone += _stepBytes.TryGetValue(path, out long bytes) ? bytes : FileBytes(path);
        }
    }

    private static long FileBytes(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private int _clockSetPending;

    /// <summary>Every tick: the loading bar, and the reload summary's time.</summary>
    private void UpdateHistoryLoad(DateTime nowUtc)
    {
        RefreshChainChannels();
        if (Interlocked.Exchange(ref _clockSetPending, 0) == 1)
        {
            RequestSave(); // /time set the Norrath clock
        }

        if (ReloadSummary.Length > 0 && nowUtc >= _reloadSummaryUntil)
        {
            ReloadSummary = string.Empty;
        }

        RecheckStatus = DescribeRecheck(_reloadingAll, _lastRecheck, DateTime.UtcNow);
        IsHistoryLoading = _reloadingAll && _loadTotal > 0;
        if (!IsHistoryLoading)
        {
            if (!ShowReadJob())
            {
                ShowBossRecheck();
            }

            return;
        }

        long done = _loadDone + (_loadPart == "fights" ? (long)(_fightBytes * Math.Clamp(ImportProgress, 0, 100) / 100.0) : 0);
        double percent = Math.Clamp(100.0 * done / _loadTotal, 0, 100);
        HistoryLoadPercent = percent;
        IsHistoryLoadPaused = HistoryThrottle.Busy?.Invoke() == true;
        string pct = percent.ToString("0", CultureInfo.CurrentCulture);
        string left = TimeLeft(DateTime.UtcNow - _reloadStartedUtc, percent / 100);
        HistoryLoadText = IsHistoryLoadPaused ? $"Loading history {pct}% · paused while you fight"
            : $"Loading history {pct}% · {_loadPart}" + (left.Length > 0 ? " · " + left : string.Empty);
        HistoryLoadTip = "Reading what your logs gained since they were last read:\n" +
                         string.Join("\n", _loadParts.Select(p => $"{p.Part}: {(p.Bytes / 1048576.0).ToString("N0", CultureInfo.CurrentCulture)} MB"))
                         + "\nLive overlays, DPS and triggers come first; reading waits while you fight. If you close the app, it goes on "
                         + "from where it stopped next time.";
    }

    /// <summary>"Checked 2 min ago: 3 logs had new lines (4.1 MB read)", "Checking…", or nothing before the first check.</summary>
    internal static string DescribeRecheck(bool running, (DateTime? Utc, int Logs, long Bytes) last, DateTime nowUtc)
    {
        if (running)
        {
            return "Checking your logs…";
        }

        if (last.Utc is not { } at)
        {
            return string.Empty;
        }

        TimeSpan ago = nowUtc - at;
        string when = ago < TimeSpan.FromMinutes(1) ? "just now"
            : ago < TimeSpan.FromHours(1) ? $"{(int)ago.TotalMinutes} min ago"
            : ago < TimeSpan.FromDays(1) ? $"{(int)ago.TotalHours} h ago"
            : at.ToLocalTime().ToString("MMM d", CultureInfo.CurrentCulture);
        string what = last.Logs == 0 ? "no log had new lines"
            : $"{(last.Logs == 1 ? "1 log" : $"{last.Logs} logs")} had new lines ({Size(last.Bytes, CultureInfo.CurrentCulture)} read)";
        return $"Checked {when}: {what}";
    }

    private (int Drops, int Items, int Players) Counts()
    {
        (int drops, int items) = _pipeline.Drops.OwnTotals();
        return (drops, items, _pipeline.Roster.ToSettings().Players.Count);
    }

    /// <summary>Where the live meter's own fights begin (the start-up catch-up); the background read of fights stops there.</summary>
    private DateTime? _liveFrom;
    private DateTime _nextFightPrune = DateTime.MinValue;

    /// <summary>The last recheck (for tests).</summary>
    public Task ReloadAllTask { get; private set; } = Task.CompletedTask;

    private void StartReloadAll(DateTime? fightsUntil) => ReloadAllTask = ReloadAllAsync(fightsUntil);

    private bool _reloadRestart;

    /// <summary>Recheck All Logs: reads what is new or unknown in the logs (never every log again).</summary>
    [RelayCommand]
    private void RecheckLogs()
    {
        if (!_reloadingAll)
        {
            StartReloadAll(fightsUntil: _liveFrom);
        }
    }

    /// <summary>
    /// Every fight is parsed again (a change to how fights are parsed): forgets what was read and reads every log again. Stops a read
    /// that is running first.
    /// </summary>
    private void RestartReloadAll()
    {
        _logMarks.Clear();
        _pendingOthers.Clear();
        _pipeline.HistoricalDps.Reset();
        if (!_reloadingAll)
        {
            StartReloadAll(fightsUntil: _liveFrom);
            return;
        }

        _reloadRestart = true;
        CancelImport();
    }

    /// <summary>True when a newer load was asked for: the running one stops between its parts.</summary>
    private bool ReloadSuperseded => _reloadRestart || _isShutDown;

    /// <summary>Every log and archived month the fight list is built from, as they are now (read off the UI thread).</summary>
    private List<string> TrackedLogPaths() =>
        ExistingLogPaths().Concat(ArchivedMonths(null)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string WhoOf(string path) =>
        Core.Drops.ArchiveLogs.Parse(Path.GetFileName(path)) is { } who ? (who.Character + "|" + who.Server).ToLowerInvariant() : path.ToLowerInvariant();

    /// <summary>The files being read, with where each starts (null: whole), while a read runs; what the marks become if the app closes.</summary>
    private Dictionary<string, DateTime?> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, LogFileState> _inFlightState = new(StringComparer.OrdinalIgnoreCase);
    private bool _fightsPhaseDone;

    /// <summary>
    /// Reads what the logs gained. <paramref name="fightsUntil"/>: fights after it are already in the live meter (the start-up
    /// catch-up), so the read of fights stops there.
    /// </summary>
    private async Task ReloadAllAsync(DateTime? fightsUntil)
    {
        if (_reloadingAll)
        {
            return;
        }

        _reloadingAll = true;
        _reloadStartedUtc = DateTime.UtcNow;
        RecheckStatus = DescribeRecheck(true, _lastRecheck, DateTime.UtcNow);
        try
        {
            List<string> tracked = TrackedLogPaths();
            if (tracked.Count == 0)
            {
                ImportStatus = Logs.Count == 0 ? "Add your characters' logs on the Characters tab first." : "None of the watched log files were found.";
                return;
            }

            List<LogFileState> states = await Task.Run(() => tracked.Select(p => LogRecheck.Read(p, WhoOf(p))).ToList());
            RecheckPlan plan = LogRecheck.Plan(_logMarks, states);
            foreach ((string path, LogMark mark) in plan.Marks)
            {
                _logMarks[path] = mark;
            }

            // What an earlier read left undone (the app closed): its loot, drops, experience and progress
            var since = new Dictionary<string, DateTime?>(plan.Since, StringComparer.OrdinalIgnoreCase);
            foreach ((string path, DateTime? from) in _pendingOthers)
            {
                if (states.Any(s => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && s.Last is not null))
                {
                    since[path] = Earlier(since, path, from);
                }
            }

            Dictionary<string, LogFileState> byPath = states.ToDictionary(s => s.Path, StringComparer.OrdinalIgnoreCase);
            if (since.Count == 0)
            {
                _lastRecheck = (DateTime.UtcNow, 0, 0);
                RequestSave();
                return;
            }

            (int Drops, int Items, int Players) before = Counts();
            long NewBytes(string path) =>
                since[path] is null || !_logMarks.TryGetValue(path, out LogMark? mark) || mark.Size < 0
                    ? byPath[path].Size
                    : Math.Max(0, byPath[path].Size - mark.Size);

            _inFlight = since;
            _inFlightState = byPath;
            _fightsPhaseDone = false;

            // Fights: from the earliest new line, every log with lines from then on (a fight several logs saw is read from all of them)
            List<string> fightPaths = new();
            DateTime? fightsFrom = plan.From;
            if (plan.Since.Count == 0 || (fightsUntil is { } until && fightsFrom >= until))
            {
                fightsFrom = null; // only loot and the rest were left to do, or the new lines are all in the live meter
            }

            if (fightsFrom is { } from0)
            {
                DateTime start = from0;
                while (_pipeline.HistoricalDps.RemoveEndingFrom(start - FightJoin) is { Count: > 0 } redo)
                {
                    start = redo.Min(f => f.StartTime) < start ? redo.Min(f => f.StartTime) : start;
                }

                fightsFrom = start;
                fightPaths = states.Where(s => s.Last >= start - FightJoin).Select(s => s.Path).ToList();
            }

            List<string> changed = since.Keys.ToList();
            var dropLogs = WatchedLogsForDrops().Where(l => since.ContainsKey(l.Path)).ToList();
            var characters = WatchedLogsForMobExperience().Where(l => since.ContainsKey(l.Path)).ToList();
            long changedBytes = changed.Sum(NewBytes);
            _stepBytes.Clear();
            foreach (string path in changed)
            {
                _stepBytes[path] = NewBytes(path);
            }

            _fightBytes = fightPaths.Count > 0 ? changedBytes : 0;
            long characterBytes = characters.Sum(c => byPath.TryGetValue(c.Path, out LogFileState? s) ? s.Size : 0);
            _loadParts.Clear();
            _loadParts.AddRange(new[]
            {
                ("Fights", _fightBytes), ("Loot", changedBytes), ("Drops", dropLogs.Sum(l => NewBytes(l.Path))),
                ("Experience", characterBytes), ("Progress", characterBytes),
            });
            _loadTotal = Math.Max(1, _loadParts.Sum(p => p.Bytes));
            _loadDone = 0;

            // Fights (players, pets and guilds from /who lines come with them)
            _loadPart = "fights";
            if (fightsFrom is { } fightStart && fightPaths.Count > 0)
            {
                bool done = await RunImportAsync(fightPaths, fightStart == DateTime.MinValue ? null : fightStart, fightsUntil,
                    startStatus: $"Reading the new lines of {LogsText(changed.Count)}…", successSuffix: string.Empty);
                if (!done)
                {
                    return; // the marks stay; the next check reads from where this one got to
                }
            }

            _fightsPhaseDone = true;
            _loadDone += _fightBytes;
            SummarizeOldFights();
            if (ReloadSuperseded)
            {
                return;
            }

            // Loot Log
            _loadPart = "loot";
            int added = 0;
            foreach (string path in changed)
            {
                LootStatus = $"Reading loot from {Path.GetFileName(path)}…";
                try
                {
                    DateTime? from = since[path];
                    added += await HistoryThrottle.Run(() => _pipeline.Loot.ScanLog(path, from));
                    LoadStep(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the next log goes on
                }
            }

            RebuildLoot();
            LootStatus = $"Read the new loot of {LogsText(changed.Count)}: {added:N0} new.";

            if (ReloadSuperseded)
            {
                return;
            }

            // Drop Table: each log from where it was read (archives the drops have not read yet go along)
            _loadPart = "drops";
            await WaitWhile(() => _dropsScanning);
            foreach (IGrouping<DateTime?, (string Path, string Character, string Server)> group in dropLogs.GroupBy(l => since[l.Path]))
            {
                await ScanDropsAsync(group.ToList(), group.Key is null ? UnreadArchives() : null, group.Key);
            }

            // Experience per mob, and skill-ups, factions, tradeskills and tells (these tables are built from a log's whole history)
            if (ReloadSuperseded)
            {
                return;
            }

            _loadPart = "experience";
            await WaitWhile(() => _mobExperienceScanning);
            await ScanMobExperienceAsync(characters);
            _loadPart = "progress";
            await WaitWhile(() => _historyScanning);
            await ReadProgressHistoryAsync(characters);
            if (ReloadSuperseded)
            {
                return;
            }

            // All read: the marks move to where the logs end now
            foreach (string path in changed)
            {
                LogFileState state = byPath[path];
                _logMarks[path] = new LogMark(state.Size, state.Last ?? DateTime.MinValue);
                _pendingOthers.Remove(path);
            }

            _inFlight = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
            _lastRecheck = (DateTime.UtcNow, changed.Count, changedBytes);
            SaveFightCacheSoon();
            RequestSave();

            (int Drops, int Items, int Players) after = Counts();
            var gained = new List<string>();
            void Gain(int n, string one, string many)
            {
                if (n > 0)
                {
                    gained.Add($"+{n.ToString("N0", CultureInfo.CurrentCulture)} {(n == 1 ? one : many)}");
                }
            }

            Gain(after.Drops - before.Drops, "drop", "drops");
            Gain(after.Items - before.Items, "item", "items");
            Gain(after.Players - before.Players, "player", "players");
            ReloadSummary = gained.Count > 0 ? string.Join(" · ", gained) : "Logs read: nothing new";
            _reloadSummaryUntil = DateTime.UtcNow + ReloadSummaryShown;

            ImportStatus = $"Read the new lines of {LogsText(changed.Count)}: fights, loot, drops, experience, progress and players.";
        }
        catch (Exception ex)
        {
            ImportStatus = $"Could not read the logs: {ex.Message}";
        }
        finally
        {
            _reloadingAll = false;
            _startupLoadDone = true;
            _loadTotal = 0;
            IsHistoryLoading = false;
            RecheckStatus = DescribeRecheck(false, _lastRecheck, DateTime.UtcNow);
            if (_reloadRestart && !_isShutDown)
            {
                _reloadRestart = false;
                StartReloadAll(fightsUntil: _liveFrom);
            }
        }
    }

    /// <summary>The earlier of where a log is already to be read from and <paramref name="from"/> (null: the whole log).</summary>
    private static DateTime? Earlier(IReadOnlyDictionary<string, DateTime?> since, string path, DateTime? from) =>
        !since.TryGetValue(path, out DateTime? had) ? from : had is null || from is null ? null : had < from ? had : from;

    private static async Task WaitWhile(Func<bool> busy)
    {
        for (int i = 0; i < 36000 && busy(); i++)
        {
            await Task.Delay(100);
        }
    }

    /// <summary>Every tick: hourly, fights older than <see cref="FightCache.FullDetailDays"/> days become summaries (raid boss fights stay in full).</summary>
    private void PruneOldFights(DateTime nowUtc)
    {
        if (nowUtc < _nextFightPrune || !_fightCacheLoaded || !_startupLoadDone)
        {
            return;
        }

        _nextFightPrune = nowUtc.AddHours(1);
        SummarizeOldFights();
    }

    private void SummarizeOldFights()
    {
        DateTime cutoff = _clock().AddDays(-FightCache.FullDetailDays);
        DateTime openedUntil = DateTime.UtcNow - TimeSpan.FromHours(1);
        bool Old(EncounterSnapshot fight) =>
            fight.StartTime < cutoff && !IsRaidBoss(fight.TargetName, fight.Zone)
            && !(_opened.TryGetValue(OpenedKey(fight), out DateTime at) && at > openedUntil); // one opened in the last hour stays full
        _pipeline.HistoricalDps.Summarize(Old);
        _pipeline.LiveDps.Summarize(Old);
        OffloadOldBossFights(cutoff, openedUntil);
    }

    private int _offloading;

    /// <summary>
    /// Older raid boss fights keep their full detail in fight-details on disk and only a summary in memory (they were most of the
    /// fight list's memory). Files are written in the background; opening such a fight reads its file.
    /// </summary>
    private void OffloadOldBossFights(DateTime cutoff, DateTime openedUntil)
    {
        if (_dataDirectory is null || !_fightCacheLoaded || Interlocked.Exchange(ref _offloading, 1) == 1)
        {
            return;
        }

        bool Due(EncounterSnapshot fight) =>
            !fight.IsSummary && !fight.IsActive && fight.StartTime < cutoff && IsRaidBoss(fight.TargetName, fight.Zone)
            && !(_opened.TryGetValue(OpenedKey(fight), out DateTime at) && at > openedUntil);
        List<EncounterSnapshot> due = _pipeline.HistoricalDps.CompletedNow().Concat(_pipeline.LiveDps.CompletedNow()).Where(Due).ToList();
        if (due.Count == 0)
        {
            Volatile.Write(ref _offloading, 0);
            return;
        }

        var store = new FightDetailStore(_dataDirectory);
        _ = Task.Run(() =>
        {
            try
            {
                var saved = new HashSet<EncounterSnapshot>(ReferenceEqualityComparer.Instance);
                foreach (EncounterSnapshot fight in due)
                {
                    if (store.Offload(fight) is not null)
                    {
                        saved.Add(fight);
                    }
                }

                EncounterSnapshot Saved(EncounterSnapshot full) => FightCache.Summarize(full) with { DetailsSaved = true };
                _pipeline.HistoricalDps.Summarize(saved.Contains, Saved);
                _pipeline.LiveDps.Summarize(saved.Contains, Saved);
            }
            finally
            {
                Volatile.Write(ref _offloading, 0);
            }
        });
    }
}
