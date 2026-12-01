using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// "6 players today · 3 on vaniki" at the top of the app and players per server on the TLP tab, from the anonymous player count
// (read once an hour; each copy of the app counts itself once a day, with the servers its characters played on lately).
public sealed partial class MainViewModel
{
    private static readonly TimeSpan PlayerStatsEvery = TimeSpan.FromHours(1);
    private DateTime _nextPlayerStatsUtc;
    private bool _playerStatsBusy;
    private PlayerStats? _playerStats;

    /// <summary>"6 players today · 3 on vaniki"; empty until the count has been read.</summary>
    [ObservableProperty]
    private string _playersText = string.Empty;

    /// <summary>"· Shared data: 60,871 kills · 58,861 drops · 2,851 items" for the Server picker's server; empty without a shared table.</summary>
    [ObservableProperty]
    private string _sharedDropsText = string.Empty;

    private (string Server, long Updated) _sharedDropsTextFor;

    /// <summary>"You've shared 190,614 drops: 31% of Oakwynd's shared data." (Settings › Sharing), empty when not sharing.</summary>
    [ObservableProperty]
    private string _sharedDropsShareText = string.Empty;

    /// <summary>Every tick: the header's shared drop counts, worked out again only when the server or its shared table changed.</summary>
    private void ShowSharedDropsTotals()
    {
        string server = ToolsServerFilter ?? LastPlayedLog()?.ServerName ?? string.Empty;
        MergedDropsInfo? info = UseSharedDrops && server.Length > 0 ? _pipeline.Drops.MergedInfo(server) : null;
        var key = (server.ToLowerInvariant(), info?.Updated ?? 0);
        if (key == _sharedDropsTextFor)
        {
            return;
        }

        _sharedDropsTextFor = key;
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
                _playerStats = stats;
                ShowPlayerStats();
                _tlpBuiltFor = default; // the TLP tabs show the per-server counts on their next refresh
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

    private void ShowPlayerStats()
    {
        if (_playerStats is not { } stats)
        {
            return;
        }

        string text = $"{stats.ActiveToday:N0} player{(stats.ActiveToday == 1 ? string.Empty : "s")} today";
        string server = LastPlayedLog()?.ServerName ?? string.Empty;
        if (server.Length > 0 && stats.ServersToday.TryGetValue(server, out int here) && here > 0)
        {
            text += $" · {here:N0} on {EQOverwatch.Core.Tlp.ServerNames.Display(server)}";
        }

        PlayersText = text;
    }

    /// <summary>"3 EQ Overwatch players this week" for a TLP server's tab.</summary>
    private string PlayersOnServerText(TlpServer server)
    {
        if (_playerStats is not { } stats)
        {
            return string.Empty;
        }

        int count = stats.Servers7Days.Where(p => TlpServers.Find(p.Key)?.Key == server.Key).Sum(p => p.Value);
        return count == 0 ? string.Empty : $"{count:N0} EQ Overwatch player{(count == 1 ? string.Empty : "s")} this week";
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
