using System.IO;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// Every character's log feeds the DPS parse, the catch-up at start-up and the history load (a line several logs saw counts once). The
// character you played last (the newest log line) decides the map's zone and where the Server box starts.
public partial class MainViewModel
{
    private bool _allLogsLoadOffered;
    private WatchedLogConfig? _lastWrittenLog;
    private bool _lastWrittenKnown;

    /// <summary>
    /// The log of the character you played last: the one whose log had the newest line since the app opened, or before any line came in,
    /// the log file written most recently. Null with no logs.
    /// </summary>
    public WatchedLogConfig? LastPlayedLog()
    {
        if (Logs.Count == 0)
        {
            return null;
        }

        if (_pipeline.Activity.MostRecentCharacter() is { } name
            && Logs.FirstOrDefault(l => l.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } active)
        {
            return active;
        }

        if (!_lastWrittenKnown || (_lastWrittenLog is not null && !Logs.Contains(_lastWrittenLog)))
        {
            _lastWrittenKnown = true;
            _lastWrittenLog = Logs.OrderByDescending(l => LastWrite(l.FilePath)).First();
        }

        return _lastWrittenLog;

        static DateTime LastWrite(string path)
        {
            try
            {
                return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return DateTime.MinValue;
            }
        }
    }

    /// <summary>The list of logs changed: the log written last is looked up again.</summary>
    private void ForgetLastPlayedLog() => _lastWrittenKnown = false;

    /// <summary>Every watched log that exists, in the order of the Characters tab.</summary>
    private IReadOnlyList<string> ExistingLogPaths() =>
        Logs.Select(l => l.FilePath).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private DateTime? _backfillFrom;
    private string _backfillKey = string.Empty;
    private bool _encounterListRebuilt;

    /// <summary>A minute either side of every recorded fight against a raid boss, read before the recent logs at start-up.</summary>
    private IReadOnlyList<(DateTime Start, DateTime End)> RaidBossWindows() =>
        _bossHistory.Fights()
            .Where(f => IsRaidBoss(f.Boss) || (ParticipateClassRanking && IsRankedBoss(f.Boss)))
            .Select(f => (f.Start.AddMinutes(-1), f.Start.AddSeconds(Math.Max(0, f.Seconds)).AddMinutes(1)))
            .ToList();

    /// <summary>Which logs and history setting a remembered start belongs to.</summary>
    private static string BackfillKey(IReadOnlyList<string> paths) =>
        string.Join("|", paths.Select(p => p.ToUpperInvariant()).Order(StringComparer.Ordinal));

    /// <summary>
    /// After a read: when the meter is full, the next start only needs the logs from an hour before its oldest fight (older fights
    /// would be dropped again anyway).
    /// </summary>
    private void RememberBackfillStart(string key)
    {
        // Raid boss fights are kept apart (read from their own windows), so only the other fights decide where the next read starts.
        List<Core.Models.EncounterSnapshot> completed = _pipeline.LiveDps.Snapshot.Completed.Where(e => !IsRaidBoss(e.TargetName)).ToList();
        _backfillKey = key;
        _backfillFrom = null; // no fight limit any more: each start reads its window again
        RequestSave();
    }

    /// <summary>Catches the DPS meter up from every log at start-up (the last hour), as if the app had been open all along.</summary>
    private async Task CatchUpLiveDpsAsync(IReadOnlyList<string> paths)
    {
        using var cts = new CancellationTokenSource();
        _importCts = cts;
        IsImporting = true;
        ImportProgress = 0;

        DateTime now = _clock();
        ImportStatus = $"Loading the last hour of {LogsText(paths.Count)} into the DPS meter…";

        var progress = new Progress<double>(fraction => ImportProgress = fraction * 100.0);
        try
        {
            // Only the last hour goes into the live meter before live play starts (a fight in progress); older fights come from the saved
            // fight list, and what the logs gained before the last hour is read in the background afterwards (ReloadAllAsync).
            DateTime start = _liveFrom ?? now - StartCatchUp;
            _liveFrom = start;
            paths = InWindow(paths, start); // logs not written to since then have nothing for the meter
            string key = BackfillKey(paths);
            bool rebuild = !_encounterListRebuilt;
            IReadOnlyList<(DateTime Start, DateTime End)> windows = Array.Empty<(DateTime, DateTime)>();
            HistoricalImportResult result = await _pipeline.BackfillLiveAsync(paths, start, now, progress, cts.Token, windows);
            if (rebuild)
            {
                _encounterListRebuilt = true;
            }

            RememberBackfillStart(key);
            ImportProgress = 100;
            ImportStatus = $"Loaded {result.LinesRead:N0} lines from {LogsText(result.Logs)} in {result.Elapsed.TotalSeconds:0.0}s: " +
                           $"{_pipeline.LiveDps.Snapshot.All.Count():N0} encounters.";
        }
        catch (OperationCanceledException)
        {
            ImportStatus = "Loading the logs was cancelled.";
        }
        catch (Exception ex)
        {
            ImportStatus = $"Could not load the logs: {ex.Message}";
        }
        finally
        {
            _importCts = null;
            IsImporting = false;
        }
    }

    /// <summary>Logs written to since <paramref name="start"/>.</summary>
    private static List<string> InWindow(IEnumerable<string> paths, DateTime? start) =>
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

    private static string LogsText(int count) => count == 1 ? "1 log" : $"{count} logs";
}
