using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// Every start, and Reload All Logs in Settings: reads the Historical Days to Load of every log again for everything the app learns from
// logs (fights, loot, drops, experience, progress and tells, and players and guilds, which come with the fights). Logs last written
// before that window are not opened. Live play comes first: the reading is on low priority and waits while a fight is in progress.
public sealed partial class MainViewModel
{
    /// <summary>The newest part of the logs read into the live DPS meter at start (the rest of the window is read in the background).</summary>
    internal static readonly TimeSpan StartCatchUp = TimeSpan.FromHours(1);

    /// <summary>A live combat line this recent counts as a fight in progress: old history waits.</summary>
    internal static readonly TimeSpan FightPause = TimeSpan.FromSeconds(15);

    private bool _reloadingAll;
    private DateTime _reloadStartedUtc;
    private long _loadTotal;
    private long _loadDone;
    private long _fightBytes;
    private string _loadPart = string.Empty;
    private readonly List<(string Part, long Bytes)> _loadParts = new();
    private DateTime _reloadSummaryUntil = DateTime.MinValue;

    /// <summary>True while the logs' history is being read (the bar at the top).</summary>
    [ObservableProperty]
    private bool _isHistoryLoading;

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

    internal static readonly TimeSpan ReloadSummaryShown = TimeSpan.FromSeconds(10);

    /// <summary>A file of the reload is done: its bytes count toward the bar.</summary>
    private void LoadStep(string path)
    {
        if (_reloadingAll)
        {
            _loadDone += FileBytes(path);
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

        IsHistoryLoading = _reloadingAll && _loadTotal > 0;
        if (!IsHistoryLoading)
        {
            ShowReadJob();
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
        HistoryLoadTip = "Reading your logs again for " + AppSettings.DescribeHistoricalDays(HistoricalDaysLimit) + ":\n" +
                         string.Join("\n", _loadParts.Select(p => $"{p.Part}: {(p.Bytes / 1048576.0).ToString("N0", CultureInfo.CurrentCulture)} MB"))
                         + "\nLive overlays, DPS and triggers come first; reading waits while you fight.";
    }

    private (int Drops, int Items, int Players) Counts()
    {
        (int drops, int items) = _pipeline.Drops.OwnTotals();
        return (drops, items, _pipeline.Roster.ToSettings().Players.Count);
    }

    /// <summary>Where the live meter's own fights begin (the start-up catch-up); the background read of fights stops there.</summary>
    private DateTime? _liveFrom;
    private DateTime _nextFightPrune = DateTime.MinValue;

    /// <summary>The last full reload (for tests).</summary>
    public Task ReloadAllTask { get; private set; } = Task.CompletedTask;

    /// <summary>Logs written to within the Historical Days to Load (all of them for Everything).</summary>
    private List<string> InWindow(IEnumerable<string> paths, DateTime? start) =>
        paths.Where(p => start is null || LastWriteLocal(p) >= start.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static DateTime LastWriteLocal(string path)
    {
        try
        {
            return File.GetLastWriteTime(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private void StartReloadAll(DateTime? fightsUntil) => ReloadAllTask = ReloadAllAsync(fightsUntil);

    private bool _reloadRestart;

    /// <summary>Stops a load that is running (it would finish with the old setting) and starts a new one; or just starts one.</summary>
    private void RestartReloadAll()
    {
        if (!_reloadingAll)
        {
            StartReloadAll(fightsUntil: _liveFrom);
            return;
        }

        _reloadRestart = true;
        CancelImport();
    }

    /// <summary>True when a newer load was asked for: the running one stops between its parts.</summary>
    private bool ReloadSuperseded => _reloadRestart;

    /// <summary>
    /// Reads the window again for every kind of data. <paramref name="fightsUntil"/>: fights after it are already in the live meter
    /// (the start-up catch-up), so the background read of fights stops there.
    /// </summary>
    private async Task ReloadAllAsync(DateTime? fightsUntil)
    {
        if (_reloadingAll)
        {
            return;
        }

        _reloadingAll = true;
        _reloadStartedUtc = DateTime.UtcNow;
        try
        {
            DateTime now = _clock();
            DateTime? start = AppSettings.GetHistoricalStart(HistoricalDaysLimit, now);
            string window = AppSettings.DescribeHistoricalDays(HistoricalDaysLimit);
            List<string> paths = InWindow(ExistingLogPaths(), start);
            List<string> monthArchives = ArchivedMonths(start); // kept-small logs' older months (fights and loot)
            if (paths.Count == 0)
            {
                ImportStatus = $"No log was written to in {window}.";
                return;
            }

            (int Drops, int Items, int Players) before = Counts();
            var inWindow = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            List<(string Path, string Character, string Server)> logs = WatchedLogsForDrops().Where(l => inWindow.Contains(l.Path)).ToList();
            IEnumerable<string> folders = Logs.Select(l => Path.GetDirectoryName(l.FilePath)).OfType<string>();
            List<(string Path, string Character, string Server)> archives =
                ArchiveLogs.Find(folders).Where(a => start is null || LastWriteLocal(a.Path) >= start.Value).ToList();
            List<(string Path, string Character, string Server)> characters =
                WatchedLogsForMobExperience().Where(l => inWindow.Contains(l.Path)).ToList();
            bool readFights = fightsUntil is null || start is null || fightsUntil > start;
            List<string> withArchives = paths.Concat(monthArchives).ToList();
            long logBytes = withArchives.Sum(FileBytes);
            long characterBytes = characters.Sum(c => FileBytes(c.Path));
            _fightBytes = readFights ? logBytes : 0;
            _loadParts.Clear();
            _loadParts.AddRange(new[]
            {
                ("Fights", _fightBytes), ("Loot", logBytes), ("Drops", logs.Sum(l => FileBytes(l.Path)) + archives.Sum(a => FileBytes(a.Path))),
                ("Experience", characterBytes), ("Progress", characterBytes),
            });
            _loadTotal = Math.Max(1, _loadParts.Sum(p => p.Bytes));
            _loadDone = 0;

            // Fights (players, pets and guilds from /who lines come with them)
            _loadPart = "fights";
            if (readFights)
            {
                await RunImportAsync(withArchives, start, fightsUntil,
                    startStatus: $"Reloading {window} of fights from {LogsText(paths.Count)}…", successSuffix: string.Empty);
            }

            _loadDone += _fightBytes;
            if (ReloadSuperseded)
            {
                return;
            }

            // Loot Log
            _loadPart = "loot";
            int added = 0;
            foreach (string path in withArchives)
            {
                LootStatus = $"Reloading loot from {Path.GetFileName(path)}…";
                try
                {
                    added += await HistoryThrottle.Run(() => _pipeline.Loot.ScanLog(path, start));
                    LoadStep(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the next log goes on
                }
            }

            RebuildLoot();
            LootStatus = $"Reloaded {window} of loot from {LogsText(paths.Count)}: {added:N0} new.";

            if (ReloadSuperseded)
            {
                return;
            }

            // Drop Table: the window of each log, and archived logs written to within it
            _loadPart = "drops";
            await WaitWhile(() => _dropsScanning);
            await ScanDropsAsync(logs, archives, start);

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
            ReloadSummary = gained.Count > 0 ? string.Join(" · ", gained) : "Reload done: nothing new";
            _reloadSummaryUntil = DateTime.UtcNow + ReloadSummaryShown;

            ImportStatus = $"Reloaded {window} of {LogsText(paths.Count)}: fights, loot, drops, experience, progress and players.";
        }
        catch (Exception ex)
        {
            ImportStatus = $"Could not reload the logs: {ex.Message}";
        }
        finally
        {
            _reloadingAll = false;
            _startupLoadDone = true;
            _loadTotal = 0;
            IsHistoryLoading = false;
            if (_reloadRestart)
            {
                _reloadRestart = false;
                StartReloadAll(fightsUntil: _liveFrom);
            }
        }
    }

    private static async Task WaitWhile(Func<bool> busy)
    {
        for (int i = 0; i < 36000 && busy(); i++)
        {
            await Task.Delay(100);
        }
    }

    /// <summary>Every tick: hourly, fights older than the Historical Days to Load leave the list (raid boss fights stay).</summary>
    private void PruneOldFights(DateTime nowUtc)
    {
        if (nowUtc < _nextFightPrune)
        {
            return;
        }

        _nextFightPrune = nowUtc.AddHours(1);
        if (AppSettings.GetHistoricalStart(HistoricalDaysLimit, _clock()) is { } start)
        {
            _pipeline.LiveDps.PruneOlderThan(start);
            _pipeline.HistoricalDps.PruneOlderThan(start);
        }
    }
}
