using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>An expansion in the Server Class Ranking picker.</summary>
public sealed record RankingExpansionOption(int Number, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One row of the Server Class Ranking table.</summary>
public sealed record ClassRankingRow(string Class, string Rank, string Name, string Score, string Sdps, string BestFight, string Bosses, string Verified, bool IsMine);

// Server Class Ranking: your own characters' damage on raid boss kills (opt-in, names of your own characters only), ranked per class on
// each server for the boss's expansion while it was the server's newest.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan RankingDownloadEvery = TimeSpan.FromMinutes(30);

    private readonly HashSet<string> _rankingSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Server, RankingKill Kill)> _rankingPending = new();
    private readonly Dictionary<string, RankingBoard> _rankingBoards = new(StringComparer.OrdinalIgnoreCase);
    private IClassRankingService? _rankingService;
    private DateTime _nextRankingDownload;
    private bool _rankingBusy;
    private bool _rankingFilling;
    private int _rankingShared;

    public ObservableCollection<RankingExpansionOption> RankingExpansions { get; } = new();
    public ObservableCollection<ClassRankingRow> ClassRankingRows { get; } = new();

    /// <summary>Send your own characters' raid boss kills to the Server Class Ranking (off until switched on).</summary>
    [ObservableProperty]
    private bool _participateClassRanking;

    [ObservableProperty]
    private string? _selectedRankingServer;

    [ObservableProperty]
    private RankingExpansionOption? _selectedRankingExpansion;

    /// <summary>Rank by score (true) or by the best single fight (false).</summary>
    [ObservableProperty]
    private bool _rankingByScore = true;

    [ObservableProperty]
    private string _rankingStatus = "The ranking loads in a moment.";

    [ObservableProperty]
    private string _rankingShareSummary = "Not taking part in the Server Class Ranking.";

    /// <summary>The Best fight button: the other side of <see cref="RankingByScore"/>.</summary>
    public bool RankingByBestFight
    {
        get => !RankingByScore;
        set => RankingByScore = !value;
    }

    /// <summary>The last ranking upload or download (for tests).</summary>
    public Task RankingTask { get; private set; } = Task.CompletedTask;

    public void ConfigureClassRanking(IClassRankingService service)
    {
        _rankingService = service;
        _nextRankingDownload = DateTime.MinValue;
    }

    partial void OnParticipateClassRankingChanged(bool value)
    {
        UpdateRankingSummary();
        if (_restoring)
        {
            return;
        }

        RequestSave();
        if (!value)
        {
            _rankingPending.Clear();
            if (_rankingService is not null && _levelingId.Length > 0)
            {
                RankingTask = LeaveRankingAsync(_rankingService);
            }
        }
    }

    partial void OnRankingByScoreChanged(bool value)
    {
        OnPropertyChanged(nameof(RankingByBestFight));
        ShowRanking();
    }

    partial void OnSelectedRankingServerChanged(string? value) => LoadRankingSoon();

    partial void OnSelectedRankingExpansionChanged(RankingExpansionOption? value)
    {
        if (!_rankingFilling)
        {
            LoadRankingSoon();
        }
    }

    private void LoadRankingSoon()
    {
        _nextRankingDownload = DateTime.MinValue;
        ShowRanking();
    }

    /// <summary>Notes live raid boss kills that just ended; your own characters' part is sent when you take part.</summary>
    private void QueueClassRanking(IReadOnlyList<EncounterSnapshot> completed)
    {
        ZoneDirectory? zones = null;
        foreach (EncounterSnapshot fight in completed)
        {
            string key = fight.TargetName + "|" + fight.StartTime.Ticks.ToString(CultureInfo.InvariantCulture);
            if (fight.IsActive || !fight.Killed || string.IsNullOrEmpty(fight.Server) || !_rankingSeen.Add(key) || !ParticipateClassRanking
                || !IsRaidBoss(fight.TargetName))
            {
                continue;
            }

            zones ??= LevelingZones();
            string zone = fight.Zone.Length > 0 ? fight.Zone
                : _mobLevels.All().FirstOrDefault(l => l.Zone is not null && l.Mob.Equals(fight.TargetName, StringComparison.OrdinalIgnoreCase))?.Zone ?? string.Empty;
            int? expansion = zone.Length > 0 ? LevelingRanking.ExpansionOf(zones, zone) : null;
            DateOnly day = TlpServers.Today(DateTime.SpecifyKind(fight.StartTime, DateTimeKind.Local).ToUniversalTime());
            int? newest = TlpServers.Find(fight.Server)?.OpenExpansions(day) is { Count: > 0 } open ? open.Max() : null;
            string server = fight.Server.ToLowerInvariant();
            IEnumerable<string> mine = Logs.Where(l => string.Equals(l.ServerName, fight.Server, StringComparison.OrdinalIgnoreCase)).Select(l => l.CharacterName);
            foreach (RankingKill kill in ClassRankingRules.Build(fight.WithClassesOnServer(ClassLabelOnServer), mine, zone, expansion, newest))
            {
                _rankingPending.Add((server, kill));
            }
        }

        if (_rankingSeen.Count > 5000)
        {
            _rankingSeen.Clear();
        }
    }

    /// <summary>Every tick: sends pending kills and downloads the selected ranking now and then.</summary>
    private void RefreshClassRanking(DateTime nowUtc)
    {
        if (SelectedRankingServer is null || !FirstsServers.Contains(SelectedRankingServer, StringComparer.OrdinalIgnoreCase))
        {
            SelectedRankingServer = FirstsServers.FirstOrDefault();
        }

        if (_rankingService is null || _rankingBusy)
        {
            return;
        }

        bool due = SelectedRankingServer is not null && nowUtc >= _nextRankingDownload;
        if (_rankingPending.Count == 0 && !due)
        {
            return;
        }

        RankingTask = SyncClassRankingAsync(_rankingService, due, nowUtc);
    }

    private async Task SyncClassRankingAsync(IClassRankingService service, bool download, DateTime nowUtc)
    {
        _rankingBusy = true;
        try
        {
            if (_rankingPending.Count > 0 && ParticipateClassRanking)
            {
                EnsureSharingId();
                foreach (IGrouping<string, (string Server, RankingKill Kill)> batch in _rankingPending.ToList().GroupBy(p => p.Server))
                {
                    List<RankingKill> kills = batch.Select(p => p.Kill).Take(50).ToList();
                    if (await service.UploadAsync(batch.Key, _levelingId, _levelingKey, kills))
                    {
                        _rankingShared += kills.Count;
                        _rankingPending.RemoveAll(p => p.Server == batch.Key && kills.Contains(p.Kill));
                        download |= string.Equals(batch.Key, SelectedRankingServer, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            else if (!ParticipateClassRanking)
            {
                _rankingPending.Clear();
            }

            if (download && SelectedRankingServer is { } server)
            {
                _nextRankingDownload = nowUtc + RankingDownloadEvery;
                int expansion = SelectedRankingExpansion?.Number ?? 0;
                RankingBoard board = await service.DownloadAsync(server, expansion, _levelingId.Length > 0 ? _levelingId : "none");
                _rankingBoards[server.ToLowerInvariant()] = board;
            }

            ReportSharing("Class ranking", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            ReportSharing("Class ranking", ex.Message);
            RankingStatus = "Couldn't load the ranking: " + ex.Message;
        }
        finally
        {
            _rankingBusy = false;
        }

        ShowRanking();
        UpdateRankingSummary();
    }

    private async Task LeaveRankingAsync(IClassRankingService service)
    {
        try
        {
            foreach (string server in FirstsServers.ToList())
            {
                await service.DeleteAsync(server, _levelingId, _levelingKey);
            }

            RankingShareSummary = "Your characters were taken out of the ranking.";
            ReportSharing("Class ranking", null);
            LoadRankingSoon();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            RankingShareSummary = "Couldn't take your characters out yet: " + ex.Message;
            ReportSharing("Class ranking", ex.Message);
        }
    }

    private void UpdateRankingSummary() =>
        RankingShareSummary = ParticipateClassRanking
            ? $"Taking part. Sent this session: {_rankingShared.ToString(CultureInfo.CurrentCulture)} raid boss kill(s) of your own characters."
            : "Not taking part in the Server Class Ranking.";

    /// <summary>Fills the table from the downloaded ranking of the selected server.</summary>
    private void ShowRanking()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        string? server = SelectedRankingServer;
        RankingBoard board = server is not null && _rankingBoards.TryGetValue(server.ToLowerInvariant(), out RankingBoard? found) ? found : RankingBoard.Empty;

        _rankingFilling = true;
        try
        {
            List<RankingExpansionOption> options = board.Expansions.OrderByDescending(x => x)
                .Select(x => new RankingExpansionOption(x, ZoneDirectory.ExpansionName(x))).ToList();
            if (!options.SequenceEqual(RankingExpansions))
            {
                int keep = SelectedRankingExpansion?.Number ?? board.Expansion;
                RankingExpansions.Clear();
                foreach (RankingExpansionOption o in options)
                {
                    RankingExpansions.Add(o);
                }

                SelectedRankingExpansion = RankingExpansions.FirstOrDefault(o => o.Number == keep) ?? RankingExpansions.FirstOrDefault(o => o.Number == board.Expansion);
            }
            else if (SelectedRankingExpansion is null)
            {
                SelectedRankingExpansion = RankingExpansions.FirstOrDefault(o => o.Number == board.Expansion);
            }
        }
        finally
        {
            _rankingFilling = false;
        }

        ClassRankingRows.Clear();
        bool byScore = RankingByScore;
        foreach (RankingClass cls in board.Classes.OrderBy(c => c.Class, StringComparer.OrdinalIgnoreCase))
        {
            IEnumerable<RankingPlayer> rows = byScore
                ? cls.Rows.Where(r => (r.ScoreRank is > 0 and <= 10) || r.Me == 1).OrderBy(r => r.ScoreRank == 0 ? int.MaxValue : r.ScoreRank)
                : cls.Rows.Where(r => (r.FightRank is > 0 and <= 10) || r.Me == 1).OrderBy(r => r.FightRank == 0 ? int.MaxValue : r.FightRank);
            foreach (RankingPlayer r in rows)
            {
                int rank = byScore ? r.ScoreRank : r.FightRank;
                ClassRankingRows.Add(new ClassRankingRow(
                    cls.Class,
                    rank > 0 ? rank.ToString(culture) : "—",
                    r.Name,
                    r.Score is { } s ? s.ToString("0.0", culture) : "needs 3 bosses",
                    r.OverallSdps.ToString("N0", culture),
                    r.Best is { } b ? $"{b.Mob} · {b.Sdps.ToString("N0", culture)}" : string.Empty,
                    r.Bosses.ToString(culture),
                    r.Verified == 1 ? "✓" : string.Empty,
                    r.Me == 1));
            }
        }

        string name = board.Expansion > 0 ? ZoneDirectory.ExpansionName(board.Expansion) : string.Empty;
        string age = board.Updated > 0 ? $" Updated {AgoText(DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(board.Updated).UtcDateTime)}." : string.Empty;
        int players = board.Classes.Sum(c => c.Players);
        RankingStatus = server is null ? "Add a character's log to see its server's ranking."
            : board.Classes.Count == 0 ? $"Nobody on {ServerNames.Display(server)} has joined the ranking yet. Turn it on in Settings, Sharing.{age}"
            : $"{players.ToString(culture)} player(s) ranked on {ServerNames.Display(server)} for {name}.{age}";
    }
}
