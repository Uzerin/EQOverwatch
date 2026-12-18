using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Drops;

namespace EQOverwatch.App.ViewModels;

// The online shared drop table: two switches, both off to start. "Share my drops" uploads this PC's new kills and drops (no character
// names) in a shared data sync, at most once an hour; "Use shared drops" downloads the merged table the service makes from everyone's
// uploads every 6 hours, in a sync (see MainViewModel.SharedSync), where a fight several players logged counts once. The anonymous player
// count (on unless switched off) is sent once a day.
public sealed partial class MainViewModel
{

    /// <summary>How often the tick looks whether an upload or a merged table is due (the checks themselves are local).</summary>
    private static readonly TimeSpan SharedDropsSyncEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SharedDropsRetryEvery = TimeSpan.FromMinutes(15);

    /// <summary>Each server gets at most one upload in each hourly sync (the service allows one every 50 minutes).</summary>
    public static readonly TimeSpan SharedDropsUploadEvery = TimeSpan.FromMinutes(55);

    /// <summary>After a merge, the next one is looked for this long after it is due (it takes a few minutes to run).</summary>
    private static readonly TimeSpan MergedCheckGrace = TimeSpan.FromMinutes(20);

    /// <summary>The service merges everyone's uploads every 6 hours (4, 10, 16 and 22 UTC).</summary>
    private static readonly TimeSpan MergeInterval = TimeSpan.FromHours(6);

    private readonly Dictionary<string, DateTime> _nextMergedCheckUtc = new(StringComparer.OrdinalIgnoreCase);
    private ISharedDropsService? _sharedDrops;
    private DateTime _nextSharedDropsSyncUtc = DateTime.MinValue;
    private bool _sharedDropsBusy;
    private string _sharedDropsId = string.Empty;
    private string _sharedDropsKey = string.Empty;
    private string _playerCountId = string.Empty;
    private string _playerCountDay = string.Empty;
    private DateTime _nextPlayerCountUtc = DateTime.MinValue;
    private bool _playerCountBusy;

    [ObservableProperty]
    private bool _useSharedDrops;

    [ObservableProperty]
    private bool _shareMyDrops;

    /// <summary>Send the anonymous player count once a day: a random id and the app version, nothing else.</summary>
    [ObservableProperty]
    private bool _countMeIn = true;

    [ObservableProperty]
    private string _sharedDropsStatus = "Both are off. Nothing is sent or downloaded until you switch one on.";

    /// <summary>The last sync (for tests).</summary>
    public Task SharedDropsTask { get; private set; } = Task.CompletedTask;

    /// <summary>The last player count (for tests).</summary>
    public Task PlayerCountTask { get; private set; } = Task.CompletedTask;

    /// <summary>Connects the online shared drop table and the player count. Without it the switches do nothing.</summary>
    public void ConfigureSharedDrops(ISharedDropsService service)
    {
        _sharedDrops = service;
        _nextSharedDropsSyncUtc = DateTime.MinValue;
        _nextPlayerCountUtc = DateTime.MinValue;
    }

    private void RestoreSharedDrops(Core.Settings.AppSettings settings)
    {
        _sharedDropsId = settings.SharedDropsId ?? string.Empty;
        _sharedDropsKey = settings.SharedDropsKey ?? string.Empty;
        _playerCountId = settings.PlayerCountId ?? string.Empty;
        _playerCountDay = settings.PlayerCountDay ?? string.Empty;
        CountMeIn = settings.CountMeIn;
        _allLogsLoadOffered = settings.AllLogsLoadOffered;
        _fightHistoryNoticeShown = settings.FightHistoryNoticeShown;
        _lastRecheck = (settings.LastRecheckUtc, settings.LastRecheckLogs, settings.LastRecheckBytes);
        UseSharedDrops = settings.UseSharedDrops;
        PoolNormalLootDrops = true; // All others always pools the servers with normal loot
        ShareMyDrops = settings.ShareMyDrops;
    }

    partial void OnCountMeInChanged(bool value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>
    /// Counts this install as using the app (a random id and the version): on the first tick of each UTC day, then hourly while the app is
    /// open, so "players today" (the last 24 hours) keeps it. Retries hourly when it fails.
    /// </summary>
    private void RefreshPlayerCount(DateTime nowUtc)
    {
        string today = nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_sharedDrops is null || !CountMeIn || _playerCountBusy || (today == _playerCountDay && nowUtc < _nextPlayerCountUtc))
        {
            return;
        }

        _nextPlayerCountUtc = nowUtc.AddHours(1);
        PlayerCountTask = SendPlayerCountAsync(today);
    }

    private async Task SendPlayerCountAsync(string today)
    {
        if (_playerCountId.Length == 0)
        {
            _playerCountId = HttpSharedDropsService.NewInstall().Id;
            RequestSave();
        }

        _playerCountBusy = true;
        try
        {
            await _sharedDrops!.PingAsync(_playerCountId, Core.AppInfo.Version, RecentServers());
            _playerCountDay = today;
            RequestSave();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // tried again in an hour
        }
        finally
        {
            _playerCountBusy = false;
        }
    }

    partial void OnUseSharedDropsChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        if (value)
        {
            RebuildDrops(tableToo: true);
            _nextMergedCheckUtc.Clear();
            SharingSwitchedOn();
            SharedDropsTask = SyncSharedDropsAsync();
        }
        else
        {
            _pipeline.Drops.RemoveShared();
            _ = Task.Run(_pipeline.Drops.Flush);
            SharedDropsStatus = "Other players' drops are out of your table.";
            RebuildDrops(tableToo: true);
        }

        ShowMarkedBy();
    }

    partial void OnShareMyDropsChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        if (value)
        {
            SharingSwitchedOn();
            SharedDropsTask = SyncSharedDropsAsync();
        }
        else
        {
            SharedDropsTask = DeleteMySharedDropsAsync();
            LeaveBossMarksWhenOff();
        }
    }

    /// <summary>The Drop Table always shows every source: your drops, imported files and, with sharing on, everyone's shared drops.</summary>
    private DropScope SelectedDropScope => UseSharedDrops ? DropScope.Everyone : DropScope.ImportedFiles;

    /// <summary>Called on every refresh: every few minutes, uploads or downloads whatever is due (not while the log history is read).</summary>
    private void RefreshSharedDrops(DateTime nowUtc)
    {
        RefreshPlayerCount(nowUtc);
        RefreshPlayerStats(nowUtc);
        RefreshPlaytime(nowUtc);
        RefreshSharingRetry(nowUtc);
        if (_sharedDrops is null || (!UseSharedDrops && !ShareMyDrops) || _dropsScanning || _sharedDropsBusy || nowUtc < _nextSharedDropsSyncUtc)
        {
            return;
        }

        _nextSharedDropsSyncUtc = nowUtc + SharedDropsSyncEvery;
        SharedDropsTask = SyncSharedDropsAsync();
    }

    /// <summary>Check now: a whole shared data sync (every part downloads and uploads), the drops at once.</summary>
    [RelayCommand]
    private Task SyncSharedDropsNow()
    {
        StartSharedSync(download: true, upload: true, DateTime.UtcNow);
        return SharedDropsTask = SyncSharedDropsAsync(force: true);
    }

    /// <summary>
    /// Uploads this PC's new drops (when sharing, at most once a day per server) and downloads a server's merged table when a newer one
    /// is out (when using shared drops: after each merge). <paramref name="force"/> ("Check now") skips the local waits.
    /// </summary>
    private async Task SyncSharedDropsAsync(bool force = false)
    {
        if (_sharedDrops is null || _sharedDropsBusy || (!UseSharedDrops && !ShareMyDrops))
        {
            return;
        }

        _sharedDropsBusy = true;
        DropStore store = _pipeline.Drops;
        int uploaded = 0, read = 0;
        List<string> notShared = new();
        try
        {
            List<string> servers = store.Servers()
                .Concat(WatchedLogsForDrops().Select(l => l.Server))
                .Where(s => s.Length > 0)
                .Select(s => s.ToLowerInvariant())
                .Distinct()
                .ToList();
            notShared = servers.Where(s => !Core.Drops.DropServers.CanShare(s)).ToList();
            servers = servers.Where(s => Core.Drops.DropServers.CanShare(s)).ToList();

            if (ShareMyDrops && (force || SharedUploadsOpen))
            {
                EnsureSharedDropsInstall();
                foreach (string server in servers)
                {
                    DateTime now = DateTime.UtcNow;
                    if (!force && store.LastSharedUpload(server) is { } last && now - last < SharedDropsUploadEvery)
                    {
                        continue; // once a sync: again in the next one
                    }

                    if (_dropsScanning && store.ReplacesUploads(server))
                    {
                        continue; // the replacement goes once the logs are read again
                    }

                    bool all = store.UploadsAll(server);
                    SharedDropsUpload? upload = await Task.Run(() => store.ExportShared(server));
                    if (upload is null)
                    {
                        continue; // nothing new
                    }

                    SharedDropsStatus = all
                        ? $"Sharing {upload.Drops:N0} drops, older ones from newly read logs included…"
                        : "Uploading your new drops…";
                    if (await _sharedDrops.UploadAsync(_sharedDropsId, _sharedDropsKey, upload))
                    {
                        store.RecordSharedUpload(server, now, upload.Through);
                        uploaded++;
                    }
                }
            }

            if (UseSharedDrops && (force || SharedDownloadsOpen))
            {
                await RefreshMergedServersAsync(force);
                foreach (string server in servers.Concat(servers.SelectMany(PoolFor)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                {
                    DateTime now = DateTime.UtcNow;
                    if (!force && _nextMergedCheckUtc.TryGetValue(server, out DateTime next) && now < next)
                    {
                        continue;
                    }

                    SharedDropsStatus = "Checking the shared drops…";
                    MergedDropsDownload? merged = await _sharedDrops.DownloadMergedAsync(server, store.MergedInfo(server)?.Updated ?? 0);
                    if (merged?.Gzip is { } gzip)
                    {
                        try
                        {
                            await Task.Run(() => store.ImportMerged(server, merged.Updated, merged.Players, gzip));
                            read++;
                        }
                        catch (InvalidDataException)
                        {
                            // a damaged file is fetched again next time
                        }
                    }

                    _nextMergedCheckUtc[server] = NextMergedCheck(merged?.LastMerge ?? 0, now);
                }

                _ = Task.Run(store.Flush);
            }

            if (ShareMyDrops && (force || SharedUploadsOpen))
            {
                await ReportNotMobsAsync(servers);
            }

            SharedDropsStatus = SharedDropsSummary(servers, uploaded, read)
                + (notShared.Count == 0 ? string.Empty
                    : $" {Join(notShared.Select(ServerTitle).ToList())} {(notShared.Count == 1 ? "isn't" : "aren't")} supported for shared data, so {(notShared.Count == 1 ? "its" : "their")} drops aren't uploaded.");
            ReportSharing("Drops", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            SharedDropsStatus = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden }
                ? ex.Message // the service's own words: "Legends isn't supported for shared data, so its drops aren't uploaded."
                : ex is HttpRequestException { StatusCode: not null }
                    ? $"The shared drops service turned this down: {ex.Message} It tries again in 15 minutes."
                    : $"Couldn't reach the shared drops service ({ex.Message}). It tries again in 15 minutes.";
            ReportSharing("Drops", ex.Message, ex);
            _nextSharedDropsSyncUtc = DateTime.UtcNow + SharedDropsRetryEvery;
        }
        finally
        {
            _sharedDropsBusy = false;
        }

        RebuildDrops(tableToo: true);
    }

    /// <summary>
    /// When to look for a server's next merged table: shortly after the next merge is due (6 hours after the last one finished), or in
    /// an hour when that time has passed and no new merge was seen yet.
    /// </summary>
    public static DateTime NextMergedCheck(long lastMergeUnix, DateTime nowUtc)
    {
        if (lastMergeUnix <= 0)
        {
            return nowUtc.AddHours(6);
        }

        DateTime due = DateTimeOffset.FromUnixTimeSeconds(lastMergeUnix).UtcDateTime + MergeInterval + MergedCheckGrace;
        return due > nowUtc ? due : nowUtc.AddHours(1);
    }

    /// <summary>"Shared drops from 12 players, updated today 10:04 UTC. Your new drops are uploaded once a day (last: today 9:12 AM)."</summary>
    private string SharedDropsSummary(IReadOnlyList<string> servers, int uploaded, int read)
    {
        DropStore store = _pipeline.Drops;
        DateTime nowUtc = DateTime.UtcNow;
        var parts = new List<string>();
        if (UseSharedDrops)
        {
            (string Server, MergedDropsInfo Info)? best = servers
                .Select(s => (Server: s, Info: store.MergedInfo(s)))
                .Where(x => x.Info is not null)
                .Select(x => ((string, MergedDropsInfo)?)(x.Server, x.Info!))
                .OrderByDescending(x => x!.Value.Item2.Players)
                .FirstOrDefault();
            if (best is { } b)
            {
                DateTime made = DateTimeOffset.FromUnixTimeSeconds(b.Info.Updated).UtcDateTime;
                string when = made.Date == nowUtc.Date ? "today" : made.Date == nowUtc.Date.AddDays(-1) ? "yesterday"
                    : made.ToString("MMM d", CultureInfo.InvariantCulture);
                parts.Add($"Shared drops from {b.Info.Players:N0} player{(b.Info.Players == 1 ? string.Empty : "s")}, updated {when} " +
                          $"{made.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC" + (read > 0 ? " (just downloaded)." : "."));
            }
            else
            {
                parts.Add("No merged shared drops yet: the service merges everyone's uploads every 6 hours.");
            }
        }

        if (ShareMyDrops)
        {
            DateTime? last = servers.Select(store.LastSharedUpload).Where(d => d is not null).Max();
            parts.Add(uploaded > 0
                ? "Your new drops were uploaded; they join the table at the next merge."
                : last is { } l
                    ? $"Your new drops are uploaded once a day (last: {l.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.CurrentCulture)})."
                    : "Your drops are uploaded once there is a drop to share.");
        }

        return string.Join(" ", parts);
    }

    /// <summary>Takes this install's files off the service when sharing is switched off.</summary>
    private async Task DeleteMySharedDropsAsync()
    {
        if (_sharedDrops is null || _sharedDropsId.Length == 0)
        {
            SharedDropsStatus = "Your drops are not shared.";
            return;
        }

        try
        {
            List<string> servers = _pipeline.Drops.Servers().Concat(WatchedLogsForDrops().Select(l => l.Server))
                .Where(s => s.Length > 0).Select(s => s.ToLowerInvariant()).Distinct().ToList();
            foreach (string server in servers)
            {
                await _sharedDrops.DeleteAsync(server, _sharedDropsId, _sharedDropsKey);
            }

            _pipeline.Drops.ForgetSharedUploads();
            SharedDropsStatus = "Your drops are no longer shared; they were taken off the service and leave the table at the next merge.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            SharedDropsStatus = $"Sharing is off, but your files couldn't be taken off the service yet ({ex.Message}).";
        }
    }

    private readonly HashSet<string> _notMobsReported = new(StringComparer.Ordinal);

    /// <summary>
    /// Tells the service which "killed mobs" in the shared tables are players or pets this PC knows (from /who, guild rosters and raid
    /// dumps, or pets and damage dealers that are no known spawn), as hashes of the names. Each name is sent once per run of the app.
    /// </summary>
    private async Task ReportNotMobsAsync(IReadOnlyList<string> servers)
    {
        HashSet<string>? attackers = null;
        foreach (string server in servers)
        {
            IReadOnlyList<(string Mob, bool HasDrops)> mobs = _pipeline.Drops.MergedMobs(server);
            if (mobs.Count == 0)
            {
                continue;
            }

            attackers ??= _pipeline.HistoricalDps.Snapshot.Completed.Concat(_pipeline.LiveDps.Snapshot.Completed)
                .SelectMany(e => e.Participants).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<string> names = NotMobs.Find(mobs,
                name => _pipeline.Roster.IsVerifiedPlayer(name, server),
                name => _pipeline.Roster.IsPet(name, server) || attackers.Contains(name));
            List<string> hashes = names.Select(NotMobs.Hash).Where(h => !_notMobsReported.Contains(server + "|" + h)).ToList();
            if (hashes.Count == 0)
            {
                continue;
            }

            await _sharedDrops!.ReportNotMobsAsync(server, _sharedDropsId, _sharedDropsKey, hashes);
            foreach (string h in hashes)
            {
                _notMobsReported.Add(server + "|" + h);
            }
        }
    }

    private void EnsureSharedDropsInstall()
    {
        if (_sharedDropsId.Length > 0 && _sharedDropsKey.Length > 0)
        {
            return;
        }

        (_sharedDropsId, _sharedDropsKey) = HttpSharedDropsService.NewInstall();
        RequestSave();
    }
}
