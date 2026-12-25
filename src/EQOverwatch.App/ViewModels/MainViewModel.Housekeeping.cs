using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.App.ViewModels;

// Keep logs small (Settings › General): once a month, while EverQuest is closed and before the logs are watched, each log's lines older
// than 30 days move into the Archive folder next to it, one file per month (Archive\2026-10\eqlog_Ream_frostreaver.txt).
public sealed partial class MainViewModel
{
    internal const int HousekeepingKeepDays = 30;

    private const string HousekeepingWarning =
        "Once a month, when EQ Overwatch opens while EverQuest is closed, each log's lines older than 30 days move into an Archive folder " +
        "next to your logs, one file per month. Nothing is deleted, and the archived months are still read.\n\n" +
        "This makes big logs much smaller, so EverQuest and the app read them faster.";

    private string _housekeepingMonth = string.Empty;

    /// <summary>Move log lines older than 30 days into the Archive folder once a month.</summary>
    [ObservableProperty]
    private bool _logHousekeeping;

    /// <summary>The last housekeeping (for tests).</summary>
    public Task HousekeepingTask { get; private set; } = Task.CompletedTask;

    /// <summary>Whether EverQuest is running (tests replace it).</summary>
    public Func<bool> IsEverQuestRunning { get; set; } = () => Process.GetProcessesByName("eqgame").Length > 0;

    partial void OnLogHousekeepingChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        if (value && !_dialogs.Confirm("Keep your logs small?", HousekeepingWarning))
        {
            _restoring = true;
            LogHousekeeping = false;
            _restoring = false;
            return;
        }

        RequestSave();
    }

    private Task HousekeepLogsAsync() => HousekeepingTask = RunHousekeepingAsync();

    private async Task RunHousekeepingAsync()
    {
        string month = _clock().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!LogHousekeeping || _housekeepingMonth == month || IsEverQuestRunning())
        {
            return;
        }

        DateTime keepFrom = _clock().Date.AddDays(-HousekeepingKeepDays);
        IReadOnlyList<string> paths = ExistingLogPaths();
        long moved = 0;
        int done = 0;
        foreach (string path in paths)
        {
            StatusMessage = $"Keeping logs small: moving {Path.GetFileName(path)}'s older months to Archive ({done + 1} of {paths.Count})…";
            string archive = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, ArchiveLogs.FolderName);
            try
            {
                moved += await Task.Run(() => LogHousekeeper.MoveOlderThan(path, keepFrom, archive, LogReaders(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a log in use stays as it is until next month
            }

            done++;
        }

        _housekeepingMonth = month;
        RequestSave();
        StatusMessage = moved > 0
            ? $"Kept logs small: moved {(moved / 1048576.0).ToString("N0", CultureInfo.CurrentCulture)} MB of older lines to Archive."
            : "Logs are already small: nothing older than 30 days to move.";
    }

    /// <summary>Everything that remembers how far it read a log, and how it reads the rest of one.</summary>
    private List<(ILogPositions, Action)> LogReaders(string path)
    {
        LoadPlaySessions();
        var readers = new List<(ILogPositions, Action)>
        {
            (_playSessions, () => { }),
            (Core.Maps.ZoneVisits.Shared, () => Core.Maps.ZoneVisits.Shared.Read(path)),
        };
        if (LogFileName.TryParse(path, out string character, out string server))
        {
            var named = new[] { (path, character, server) };
            var onServer = new[] { (path, server) };
            readers.Add((_leveling, () => _leveling.Scan(onServer, DateTime.UtcNow)));
            readers.Add((_taskRewards, () => _taskRewards.Scan(onServer)));
            readers.Add((_hotZones, () => _hotZones.Scan(named, _clock())));
            readers.Add((_plat, () => _plat.Scan(named)));
            readers.Add((_tallies, () => _tallies.Scan(named)));
            readers.Add((_vendors, () => _vendors.ScanLog(path, server)));
            readers.Add((_pipeline.ResourceHunter, () => _pipeline.ResourceHunter.Scan(onServer, DateTime.UtcNow)));
        }

        return readers;
    }

    /// <summary>The month files under Archive (Archive\2026-10\eqlog_….txt) for months that reach into the window.</summary>
    private List<string> ArchivedMonths(DateTime? start)
    {
        var found = new List<string>();
        foreach (string folder in Logs.Select(l => Path.GetDirectoryName(l.FilePath)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string archive = Path.Combine(folder, ArchiveLogs.FolderName);
            if (!Directory.Exists(archive))
            {
                continue;
            }

            foreach (string monthFolder in Directory.EnumerateDirectories(archive))
            {
                if (DateTime.TryParseExact(Path.GetFileName(monthFolder), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime first)
                    && (start is null || first.AddMonths(1) > start.Value))
                {
                    found.AddRange(Directory.EnumerateFiles(monthFolder, "eqlog_*_*.txt").Where(f => !LogFileName.IsCopyBesideOriginal(f)));
                }
            }
        }

        return found;
    }
}
