using System.IO;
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
        try
        {
            DateTime now = _clock();
            DateTime? start = AppSettings.GetHistoricalStart(HistoricalDaysLimit, now);
            string window = AppSettings.DescribeHistoricalDays(HistoricalDaysLimit);
            List<string> paths = InWindow(ExistingLogPaths(), start);
            if (paths.Count == 0)
            {
                ImportStatus = $"No log was written to in {window}.";
                return;
            }

            // Fights (players, pets and guilds from /who lines come with them)
            if (fightsUntil is null || start is null || fightsUntil > start)
            {
                await RunImportAsync(paths, start, fightsUntil,
                    startStatus: $"Reloading {window} of fights from {LogsText(paths.Count)}…", successSuffix: string.Empty);
            }

            // Loot Log
            int added = 0;
            foreach (string path in paths)
            {
                LootStatus = $"Reloading loot from {Path.GetFileName(path)}…";
                try
                {
                    added += await HistoryThrottle.Run(() => _pipeline.Loot.ScanLog(path, start));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the next log goes on
                }
            }

            RebuildLoot();
            LootStatus = $"Reloaded {window} of loot from {LogsText(paths.Count)}: {added:N0} new.";

            // Drop Table: the window of each log, and archived logs written to within it
            var inWindow = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            List<(string Path, string Character, string Server)> logs = WatchedLogsForDrops().Where(l => inWindow.Contains(l.Path)).ToList();
            IEnumerable<string> folders = Logs.Select(l => Path.GetDirectoryName(l.FilePath)).OfType<string>();
            List<(string Path, string Character, string Server)> archives =
                ArchiveLogs.Find(folders).Where(a => start is null || LastWriteLocal(a.Path) >= start.Value).ToList();
            await WaitWhile(() => _dropsScanning);
            await ScanDropsAsync(logs, archives, start);

            // Experience per mob, and skill-ups, factions, tradeskills and tells (these tables are built from a log's whole history)
            List<(string Path, string Character, string Server)> characters =
                WatchedLogsForMobExperience().Where(l => inWindow.Contains(l.Path)).ToList();
            await WaitWhile(() => _mobExperienceScanning);
            await ScanMobExperienceAsync(characters);
            await WaitWhile(() => _historyScanning);
            await ReadProgressHistoryAsync(characters);

            ImportStatus = $"Reloaded {window} of {LogsText(paths.Count)}: fights, loot, drops, experience, progress and players.";
        }
        catch (Exception ex)
        {
            ImportStatus = $"Could not reload the logs: {ex.Message}";
        }
        finally
        {
            _reloadingAll = false;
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
