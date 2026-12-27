using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Sharing;

namespace EQOverwatch.App.ViewModels;

// When shared data syncs: on open it downloads (only when a character was played since the last open), on close it uploads (only when a
// character was played), and every hour while a character plays it does both. Between syncs the tabs show the last download (kept on
// disk by SharedDataCacheHandler). Server First kills still upload at once, and switching a sharing option on syncs at once.
public sealed partial class MainViewModel
{
    /// <summary>How long a sync lets downloads and uploads through (every part starts within a few ticks).</summary>
    private static readonly TimeSpan SharedSyncWindow = TimeSpan.FromMinutes(5);

    /// <summary>The most a close waits for its upload.</summary>
    public static readonly TimeSpan CloseSyncLimit = TimeSpan.FromSeconds(10);

    private DateTime _sharedUploadsUntil;
    private bool _sharedSyncStarted;
    private DateTime _sharedOpenUtc;
    private DateTime _lastSharedSyncUtc;
    private DateTime _lastSharedUploadUtc;
    private DateTime _nextSharedPlayCheck;
    private DateTime? _sharedClosedUtc;
    private bool _sharedPlayedLastSession;
    private bool _sharedUploadPending;
    private bool _sharedPlayedBeforeOpen;
    private bool _closeSyncDone;
    private bool _closeSyncSkipped;
    private Dictionary<string, long> _sharedLogSizes = new(StringComparer.OrdinalIgnoreCase);
    private DateTime? _lastSyncDoneUtc;
    private int _syncRunningTicks;
    private bool _syncRunning;
    private string? _manualSyncDay;
    private bool _sharedCloseNoted;
    private DateTime _nextSharedCheckpoint;

    /// <summary>How often the app saves where sharing stands, so a crash or forced stop still knows whether a character played.</summary>
    private static readonly TimeSpan SharedCheckpointEvery = TimeSpan.FromMinutes(5);

    /// <summary>Settings, Sharing: when the last sync finished, "Syncing…" while one runs, or "Never".</summary>
    [ObservableProperty]
    private string _lastSyncedText = "Never";

    /// <summary>Settings, Sharing: why Sync now can't be used (empty when it can).</summary>
    [ObservableProperty]
    private string _syncNowHint = string.Empty;

    /// <summary>The local day as Sync now counts it.</summary>
    private static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Sync now can be used once a calendar day, while no sync is running and a sharing option is on.</summary>
    public bool CanSyncNow => AnySharingOn && !_syncRunning && _manualSyncDay != Today();

    /// <summary>Sync now (Settings, Sharing): a whole shared data sync, once a day.</summary>
    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    private Task SyncNow()
    {
        if (!CanSyncNow)
        {
            return Task.CompletedTask;
        }

        _manualSyncDay = Today();
        RequestSave();
        Task drops = SyncSharedDropsNow();
        ShowLastSynced(DateTime.UtcNow);
        return drops;
    }

    /// <summary>Every tick: notes when a running sync finished, and keeps the Last synced line and Sync now button current.</summary>
    private void ShowLastSynced(DateTime nowUtc)
    {
        bool idle = SharedDropsTask.IsCompleted && LevelingTask.IsCompleted && MobStatsTask.IsCompleted && FirstsTask.IsCompleted
            && RankingTask.IsCompleted && BossMarksTask.IsCompleted;
        if (_syncRunning && idle && ++_syncRunningTicks > 2) // every part has had a tick to start
        {
            _syncRunning = false;
            _lastSyncDoneUtc = nowUtc;
            RequestSave();
        }

        LastSyncedText = _syncRunning ? "Syncing…"
            : _lastSyncDoneUtc is { } done
                ? $"{done.ToLocalTime().ToString("MMM d, yyyy h:mm tt", CultureInfo.CurrentCulture)} ({AgoText(nowUtc - done)})"
                : "Never";
        SyncNowHint = !AnySharingOn ? "Turn on a sharing option to sync."
            : _manualSyncDay == Today() && !_syncRunning ? "Used today; available again tomorrow." : string.Empty;
        SyncNowCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Lets shared data downloads through; the app's HTTP client answers them from disk while it is closed.</summary>
    public SharedSyncGate SharedGate { get; } = new();

    /// <summary>True while a sync lets uploads through.</summary>
    public bool SharedUploadsOpen => DateTime.UtcNow < _sharedUploadsUntil;

    /// <summary>True while a sync lets downloads through.</summary>
    public bool SharedDownloadsOpen => SharedGate.IsOpen;

    /// <summary>The last sync's start (for tests and the Sharing tab).</summary>
    public DateTime LastSharedSyncUtc => _lastSharedSyncUtc;

    private bool AnySharingOn =>
        UseSharedDrops || ShareMyDrops || UseSharedLeveling || ShareMyLeveling || ShareServerFirsts || ParticipateClassRanking || UseSharedMobStats || ShareMyMobStats;

    private void RestoreSharedSync(AppSettings settings)
    {
        _sharedClosedUtc = settings.SharedSyncClosedUtc;
        _sharedPlayedLastSession = settings.SharedSyncPlayedLastSession;
        _sharedUploadPending = settings.SharedSyncUploadPending;
        _sharedLogSizes = new Dictionary<string, long>(settings.SharedSyncLogSizes ?? new(), StringComparer.OrdinalIgnoreCase);
        _lastSyncDoneUtc = settings.SharedSyncLastDoneUtc is { } done ? DateTime.SpecifyKind(done, DateTimeKind.Utc) : null;
        _manualSyncDay = settings.SharedSyncManualDay;
        _rankingBackfillRead = settings.RankingBackfillRead;
        RestoreRankingPanes(settings);
    }

    private void SaveSharedSync(AppSettings settings)
    {
        if (_sharedSyncStarted && !_sharedCloseNoted)
        {
            // still running: save as if it closed now, so a crash or forced stop is judged like a normal close
            settings.SharedSyncClosedUtc = DateTime.UtcNow;
            settings.SharedSyncPlayedLastSession = PlayedSince(_sharedOpenUtc);
            settings.SharedSyncUploadPending = _sharedUploadPending || PlayedSince(_lastSharedUploadUtc) || _sharedPlayedBeforeOpen;
            settings.SharedSyncLogSizes = CurrentLogSizes();
        }
        else
        {
            settings.SharedSyncClosedUtc = _sharedClosedUtc;
            settings.SharedSyncPlayedLastSession = _sharedPlayedLastSession;
            settings.SharedSyncUploadPending = _sharedUploadPending;
            settings.SharedSyncLogSizes = new Dictionary<string, long>(_sharedLogSizes, StringComparer.OrdinalIgnoreCase);
        }

        settings.SharedSyncLastDoneUtc = _lastSyncDoneUtc;
        settings.SharedSyncManualDay = _manualSyncDay;
        settings.RankingBackfillRead = _rankingBackfillRead;
        SaveRankingPanes(settings);
    }

    /// <summary>Every tick (before the sharing parts): starts the open download, then a sync every hour while a character plays.</summary>
    private void RefreshSharedSync(DateTime nowUtc)
    {
        ShowLastSynced(nowUtc);
        if (!_sharedSyncStarted)
        {
            if (_restoring || Logs.Count == 0)
            {
                return; // starts once the logs are known (a new install: once the first log is added)
            }

            _sharedSyncStarted = true;
            _sharedOpenUtc = nowUtc;
            _nextSharedCheckpoint = nowUtc + SharedCheckpointEvery;
            _lastSharedSyncUtc = nowUtc;
            _lastSharedUploadUtc = nowUtc;
            _sharedPlayedBeforeOpen = _sharedClosedUtc is not null && SharedSyncRules.LogsChanged(_sharedLogSizes, CurrentLogSizes());
            if (SharedSyncRules.DownloadOnOpen(_sharedClosedUtc is null, _sharedPlayedLastSession, _sharedPlayedBeforeOpen))
            {
                StartSharedSync(download: true, upload: false, nowUtc);
            }

            return;
        }

        if (nowUtc >= _nextSharedCheckpoint)
        {
            _nextSharedCheckpoint = nowUtc + SharedCheckpointEvery;
            RequestSave();
        }

        if (nowUtc >= _nextSharedPlayCheck)
        {
            _nextSharedPlayCheck = nowUtc + TimeSpan.FromMinutes(1);
            if (SharedSyncRules.SyncDue(nowUtc, _lastSharedSyncUtc, PlayedSince(_lastSharedSyncUtc)))
            {
                StartSharedSync(download: true, upload: true, nowUtc);
            }
        }
    }

    /// <summary>Opens a sync: every sharing part downloads and/or uploads at its next tick.</summary>
    private void StartSharedSync(bool download, bool upload, DateTime nowUtc)
    {
        if (AnySharingOn)
        {
            _syncRunning = true;
            _syncRunningTicks = 0;
            LastSyncedText = "Syncing…";
        }

        if (download)
        {
            SharedGate.Open(SharedSyncWindow);
        }

        if (upload)
        {
            _sharedUploadsUntil = DateTime.UtcNow + SharedSyncWindow;
            _lastSharedUploadUtc = nowUtc;
            _sharedPlayedBeforeOpen = false;
            _sharedUploadPending = false;
        }

        _lastSharedSyncUtc = nowUtc;
        _nextSharedDropsSyncUtc = DateTime.MinValue;
        _nextMergedCheckUtc.Clear();
        _nextMergedServersUtc = DateTime.MinValue;
        _nextPlayerStatsUtc = DateTime.MinValue;
        _nextFirstsDownload.Clear();
        _nextRankingDownload = DateTime.MinValue;
        _nextLevelingScan = DateTime.MinValue;
        _nextHotZoneDownload = DateTime.MinValue;
        _nextLevelingDownload.Clear();
        _nextLevelingUpload.Clear();
        _nextMobStatsUpload.Clear();
        _nextMobStatsDownload.Clear();
        _nextGateDownload = DateTime.MinValue;
        _nextBossMarks = DateTime.MinValue;
        _bossMarksRetryAt = DateTime.MinValue;
        _platReadDue = download;
    }

    /// <summary>A sharing option was switched on: sync now rather than at the next open, close or hour.</summary>
    private void SharingSwitchedOn()
    {
        if (!_restoring)
        {
            StartSharedSync(download: true, upload: true, DateTime.UtcNow);
        }
    }

    /// <summary>True when one of your characters wrote a log line (while the app was open) after <paramref name="sinceUtc"/>.</summary>
    private bool PlayedSince(DateTime sinceUtc) => _pipeline.Activity.LastLines().Any(l => l.LastLineUtc > sinceUtc);

    /// <summary>Each watched log's size now (read through the file, so it is current while EverQuest writes to it).</summary>
    private Dictionary<string, long> CurrentLogSizes()
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Logs.Select(l => l.FilePath).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                sizes[path] = stream.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a missing log isn't played
            }
        }

        return sizes;
    }

    /// <summary>True when closing should upload first: a character was played since the last upload (with or without the app).</summary>
    public bool NeedsCloseSync =>
        !_closeSyncDone && !_closeSyncSkipped && _sharedSyncStarted && AnySharingOn
        && SharedSyncRules.UploadOnClose(PlayedSince(_lastSharedUploadUtc), _sharedPlayedBeforeOpen, _sharedUploadPending);

    /// <summary>
    /// The close's upload: every sharing part sends what is new, for at most <paramref name="limit"/>. False when it didn't finish (or
    /// failed): the next sync sends it.
    /// </summary>
    public async Task<bool> SyncOnCloseAsync(TimeSpan limit)
    {
        _closeSyncDone = true;
        DateTime now = DateTime.UtcNow;
        StartSharedSync(download: false, upload: true, now);
        _sharingErrors.Clear();
        RefreshSharedDrops(now);
        RefreshLeveling(now);
        RefreshMobStats(now);
        RefreshServerFirsts(now);
        RefreshClassRanking(now);
        RefreshBossMarks(now);
        Task all = Task.WhenAll(SharedDropsTask, LevelingTask, MobStatsTask, FirstsTask, RankingTask, BossMarksTask);
        bool done = await Task.WhenAny(all, Task.Delay(limit)) == all;
        _sharedUploadPending = !done || _sharingErrors.Count > 0;
        _syncRunning = false;
        if (done)
        {
            _lastSyncDoneUtc = DateTime.UtcNow;
        }
        return done && _sharingErrors.Count == 0;
    }

    /// <summary>Windows is shutting down or logging off: close at once (the next sync sends what is new).</summary>
    public void SkipCloseSync() => _closeSyncSkipped = true;

    /// <summary>True when Windows is shutting down or logging off: the app closes at once, without the Closing window.</summary>
    public bool IsClosingFast => _closeSyncSkipped;

    /// <summary>At shutdown: remembers when the app closed, whether a character played and each log's size, for the next open.</summary>
    private void NoteSharedClose()
    {
        if (!_sharedSyncStarted)
        {
            return;
        }

        _sharedPlayedLastSession = PlayedSince(_sharedOpenUtc);
        if (!_closeSyncDone && AnySharingOn && (PlayedSince(_lastSharedUploadUtc) || _sharedPlayedBeforeOpen))
        {
            _sharedUploadPending = true; // closed without the upload (Windows shutting down): sent at the next sync
        }

        _sharedClosedUtc = DateTime.UtcNow;
        _sharedLogSizes = CurrentLogSizes();
        _sharedCloseNoted = true;
    }
}
