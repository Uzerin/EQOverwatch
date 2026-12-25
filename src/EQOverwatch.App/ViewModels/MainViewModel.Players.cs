using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;
using EQOverwatch.App.Presentation;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// "6 players today" at the top of the app, players per server in the Server picker and on the TLP tab, from the anonymous player count
// (read once an hour; each copy of the app counts itself once a day, with the servers its characters played on lately).
public sealed partial class MainViewModel
{
    private static readonly TimeSpan PlayerStatsEvery = TimeSpan.FromHours(1);
    private DateTime _nextPlayerStatsUtc;
    private bool _playerStatsBusy;
    private PlayerStats? _playerStats;
    private SharingStats? _sharing;
    private int _sharingVersion;

    /// <summary>Players in the last 30 days and today per server (and <see cref="AllServers"/> for all), for the Server picker.</summary>
    [ObservableProperty]
    private IReadOnlyDictionary<string, ServerPlayerCount> _serverPlayers = new Dictionary<string, ServerPlayerCount>(StringComparer.OrdinalIgnoreCase);

    /// <summary>"6 players today"; empty until the count has been read.</summary>
    [ObservableProperty]
    private string _playersText = string.Empty;

    /// <summary>"· Shared data: 60,871 kills · 58,861 drops · 2,851 items" for the Server picker's server; empty without a shared table.</summary>
    [ObservableProperty]
    private string _sharedDropsText = string.Empty;

    private (string Server, long Updated, int Sharing) _sharedDropsTextFor;

    /// <summary>"You've shared 190,614 drops: 31% of Oakwynd's shared data." (Settings › Sharing), empty when not sharing.</summary>
    [ObservableProperty]
    private string _sharedDropsShareText = string.Empty;

    /// <summary>Every tick: the header's shared drop counts, worked out again only when the server or its shared table changed.</summary>
    private void ShowSharedDropsTotals()
    {
        bool all = ToolsServerFilter is null && SelectedToolsServer == AllServers && UseSharedDrops && _sharing is not null;
        string server = all ? AllServers : ToolsServerFilter ?? LastPlayedLog()?.ServerName ?? string.Empty;
        MergedDropsInfo? info = !all && UseSharedDrops && server.Length > 0 ? _pipeline.Drops.MergedInfo(server) : null;
        var key = (server.ToLowerInvariant(), info?.Updated ?? 0, all ? _sharingVersion : 0);
        if (key == _sharedDropsTextFor)
        {
            return;
        }

        _sharedDropsTextFor = key;
        if (all)
        {
            // every server's shared table together, as the service counted them
            SharingCounts everyone = _sharing!.All;
            SharedDropsShareText = string.Empty;
            SharedDropsText = everyone.Kills == 0 ? string.Empty
                : $"· Shared data: {everyone.Kills:N0} kill{S(everyone.Kills)} · {everyone.Drops:N0} drop{S(everyone.Drops)} · {everyone.Items:N0} item{S(everyone.Items)}";
            return;
        }

        MergedDropsTotals? totals = info is null ? null : _pipeline.Drops.MergedTotals(server);
        int mine = ShareMyDrops && server.Length > 0 ? _pipeline.Drops.OwnTotals(server).Drops : 0;
        SharedDropsShareText = totals is null || totals.Drops <= 0 || mine <= 0 ? string.Empty
            : $"You've shared {mine:N0} drops: {Math.Min(100, 100.0 * mine / totals.Drops):0}% of {ServerTitle(server)}'s shared data.";
        SharedDropsText = totals is null || totals.Kills == 0 ? string.Empty
            : $"· Shared data: {totals.Kills:N0} kill{S(totals.Kills)} · {totals.Drops:N0} drop{S(totals.Drops)} · {totals.Items:N0} item{S(totals.Items)}";

        static string S(long n) => n == 1 ? string.Empty : "s";
    }

    private void RefreshPlayerStats(DateTime nowUtc)
    {
        ShowSharedDropsTotals();
        if (_sharedDrops is null || _playerStatsBusy || nowUtc < _nextPlayerStatsUtc)
        {
            return;
        }

        _nextPlayerStatsUtc = nowUtc + PlayerStatsEvery;
        _ = ReadPlayerStatsAsync();
    }

    private async Task ReadPlayerStatsAsync()
    {
        _playerStatsBusy = true;
        try
        {
            if (await _sharedDrops!.StatsAsync() is { } stats)
            {
                SetPlayerStats(stats);
            }

            if (await _sharedDrops.CommunityAsync() is { } community)
            {
                SetCommunity(community);
            }

            if (UseSharedDrops && await _sharedDrops.SharingAsync() is { } sharing)
            {
                SetSharing(sharing);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // read again in an hour
        }
        finally
        {
            _playerStatsBusy = false;
        }
    }

    /// <summary>Players sharing and every server's shared table (also called by tests).</summary>
    public void SetSharing(SharingStats sharing)
    {
        _sharing = sharing;
        _sharingVersion++;
        ShowSharedDropsTotals();
    }

    /// <summary>The anonymous player count (also called by tests).</summary>
    public void SetPlayerStats(PlayerStats stats)
    {
        _playerStats = stats;
        ShowPlayerStats();
        _tlpBuiltFor = default; // the TLP tabs show the per-server counts on their next refresh
    }

    private void ShowPlayerStats()
    {
        if (_playerStats is not { } stats)
        {
            return;
        }

        PlayersText = $"{stats.ActiveToday:N0} player{(stats.ActiveToday == 1 ? string.Empty : "s")} today"
                      + (stats.EverSeen > 0 ? $" · {stats.EverSeen:N0} all time" : string.Empty);

        // Everyone who ever used the app; an older service has only recent counts.
        IReadOnlyDictionary<string, int> recent = stats.ServersEver.Count > 0 ? stats.ServersEver
            : stats.Servers30Days.Count > 0 ? stats.Servers30Days : stats.Servers7Days;
        var players = new Dictionary<string, ServerPlayerCount>(StringComparer.OrdinalIgnoreCase)
        {
            [AllServers] = new(Math.Max(Math.Max(stats.EverSeen, stats.Active30Days), stats.ActiveToday), stats.ActiveToday),
        };
        foreach (string server in recent.Keys.Concat(stats.ServersToday.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            int today = stats.ServersToday.GetValueOrDefault(server);
            players[server] = new(Math.Max(recent.GetValueOrDefault(server), today), today);
        }

        // The Drop Table's groups of servers.
        foreach ((string group, int ever) in stats.GroupsEver)
        {
            int today = stats.GroupsToday.GetValueOrDefault(group);
            players[group] = new(Math.Max(ever, today), today);
        }

        ServerPlayers = players;
    }

    /// <summary>"41 EQ Overwatch players on Frostreaver" (everyone who ever used the app there) for a TLP server's tab.</summary>
    private string PlayersOnServerText(TlpServer server)
    {
        if (_playerStats is not { } stats)
        {
            return string.Empty;
        }

        IReadOnlyDictionary<string, int> counts = stats.ServersEver.Count > 0 ? stats.ServersEver : stats.Servers7Days;
        int count = counts.Where(p => TlpServers.Find(p.Key)?.Key == server.Key).Sum(p => p.Value);
        return count == 0 ? string.Empty : $"{count:N0} EQ Overwatch player{(count == 1 ? string.Empty : "s")} on {server.Name}";
    }

    /// <summary>The servers of the logs written in the last day, sent with the daily player count (names only).</summary>
    private IReadOnlyList<string> RecentServers()
    {
        DateTime since = DateTime.UtcNow.AddDays(-1);
        return Logs
            .Where(l => l.ServerName.Length > 0 && SafeLastWrite(l.FilePath) >= since)
            .Select(l => l.ServerName.ToLowerInvariant())
            .Distinct()
            .Take(10)
            .ToList();
    }

    private static DateTime SafeLastWrite(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return DateTime.MinValue;
        }
    }
}
