using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Settings;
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

/// <summary>One row of the Server Class Ranking table (the selected class).</summary>
public sealed record ClassRankingRow(string Rank, string Name, string Server, string Score, string Sdps, string BestFight, string Bosses, string Verified, bool IsMine);

/// <summary>A class in the Server Class Ranking's class list, with its count of ranked players.</summary>
public sealed record RankingClassOption(string Class, int Players)
{
    public string PlayersText => Players.ToString(CultureInfo.CurrentCulture);
}

/// <summary>One server in the selected class's All servers summary.</summary>
public sealed record RankingServerRow(string Server, string Players, string AverageScore);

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
    /// <summary>Raised when the old-log read for the ranking must run again (1.12.0's could start during the start-up history load).</summary>
    private const int RankingBackfillRules = 3; // 3: taken from the saved fight list, which keeps every fight (v1.14.0)

    private int _rankingBackfillRead;
    private DateTime _nextRankingBackfill;

    /// <summary>True when the read of old logs found kills: they are sent at once rather than at the next sync.</summary>
    private bool _rankingSendNow;

    /// <summary>True once the start-up's history load finished: the ranking's read of old logs waits for it.</summary>
    private bool _startupLoadDone;
    private HashSet<string>? _rankingSent;

    /// <summary>The most kills one sync sends per server (50 a request).</summary>
    private const int RankingKillsPerSync = 2000;

    public ObservableCollection<RankingExpansionOption> RankingExpansions { get; } = new();
    public ObservableCollection<ClassRankingRow> ClassRankingRows { get; } = new();

    /// <summary>The ranking's server choices: All servers, then the servers of your logs.</summary>
    public ObservableCollection<string> RankingServers { get; } = new();

    /// <summary>The classes of the shown ranking; picking one fills the table.</summary>
    public ObservableCollection<RankingClassOption> RankingClasses { get; } = new();

    /// <summary>The selected class's servers (All servers only).</summary>
    public ObservableCollection<RankingServerRow> RankingServerRows { get; } = new();

    [ObservableProperty]
    private RankingClassOption? _selectedRankingClass;

    [ObservableProperty]
    private string _rankingTableTitle = string.Empty;

    private double _rankingClassListWidth = 200;
    private double _rankingSummaryHeight = 170;

    /// <summary>True when the ranking shows every server together.</summary>
    public bool IsAllRankingServers => SelectedRankingServer == AllServers;

    /// <summary>The class list's width (the splitter sets it; kept between runs).</summary>
    public GridLength RankingClassPaneWidth
    {
        get => new(_rankingClassListWidth);
        set
        {
            if (value.IsAbsolute && Math.Abs(value.Value - _rankingClassListWidth) > 0.5)
            {
                _rankingClassListWidth = Math.Clamp(value.Value, 100, 600);
                OnPropertyChanged();
                RequestSave();
            }
        }
    }

    /// <summary>The server summary's height: none unless All servers is picked (the splitter sets it; kept between runs).</summary>
    public GridLength RankingSummaryPaneHeight
    {
        get => IsAllRankingServers ? new GridLength(_rankingSummaryHeight) : new GridLength(0);
        set
        {
            if (IsAllRankingServers && value.IsAbsolute && Math.Abs(value.Value - _rankingSummaryHeight) > 0.5)
            {
                _rankingSummaryHeight = Math.Clamp(value.Value, 60, 800);
                OnPropertyChanged();
                RequestSave();
            }
        }
    }

    private void RestoreRankingPanes(AppSettings settings)
    {
        _rankingClassListWidth = settings.RankingClassListWidth is > 50 and < 2000 ? settings.RankingClassListWidth : 200;
        _rankingSummaryHeight = settings.RankingSummaryHeight is > 30 and < 2000 ? settings.RankingSummaryHeight : 170;
        OnPropertyChanged(nameof(RankingClassPaneWidth));
        OnPropertyChanged(nameof(RankingSummaryPaneHeight));
    }

    private void SaveRankingPanes(AppSettings settings)
    {
        settings.RankingClassListWidth = _rankingClassListWidth;
        settings.RankingSummaryHeight = _rankingSummaryHeight;
    }

    /// <summary>The service's name for the picked server.</summary>
    private static string RankingServiceKey(string server) => server == AllServers ? ClassRankingRules.AllServers : server.ToLowerInvariant();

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
        if (value)
        {
            SharingSwitchedOn();
        }
        else
        {
            _rankingPending.Clear();
            ForgetRankingSent();
            _rankingBackfillRead = 0; // taking part again reads every log again
            if (_rankingService is not null && _levelingId.Length > 0)
            {
                RankingTask = LeaveRankingAsync(_rankingService);
            }

            LeaveBossMarksWhenOff();
        }
    }

    partial void OnRankingByScoreChanged(bool value)
    {
        OnPropertyChanged(nameof(RankingByBestFight));
        ShowRanking();
    }

    partial void OnSelectedRankingServerChanged(string? value)
    {
        OnPropertyChanged(nameof(IsAllRankingServers));
        OnPropertyChanged(nameof(RankingSummaryPaneHeight));
        LoadRankingSoon();
    }

    partial void OnSelectedRankingClassChanged(RankingClassOption? value)
    {
        if (!_rankingFilling)
        {
            ShowRankingRows();
        }
    }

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

    /// <summary>
    /// Notes raid boss kills (live, caught up at start-up, or read from old logs) not sent before; your own characters' part is sent at
    /// the next sync when you take part. A boss counts when you ticked it or two installs did; the kill counts when the boss's expansion
    /// was the server's newest on the day of the fight.
    /// </summary>
    /// <param name="resendFor">A character whose class was fixed: their kills in <paramref name="completed"/> go again with the new class,
    /// even when sent before (the service replaces the class).</param>
    private void QueueClassRanking(IReadOnlyList<EncounterSnapshot> completed, string? resendFor = null)
    {
        ZoneDirectory? zones = null;
        Dictionary<string, string>? mobZones = null; // looked up once per call: a recheck can queue thousands of fights
        HashSet<(string Server, RankingKill Kill)>? pending = null;
        foreach (EncounterSnapshot fight in completed)
        {
            string key = fight.TargetName + "|" + fight.StartTime.Ticks.ToString(CultureInfo.InvariantCulture);
            // A fight is noted as seen only once its mob counts, so a mob that becomes a raid boss later still has its kills sent.
            if (fight.IsActive || !fight.Killed || string.IsNullOrEmpty(fight.Server) || !ParticipateClassRanking
                || !IsRankedBoss(fight.TargetName, fight.Zone) || _bossBlocks.IsBlocked(fight.TargetName, fight.Zone) || (resendFor is null && !_rankingSeen.Add(key)))
            {
                continue;
            }

            zones ??= LevelingZones();
            if (fight.Zone.Length == 0 && mobZones is null)
            {
                mobZones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var level in _mobLevels.All())
                {
                    if (level.Zone is not null)
                    {
                        mobZones.TryAdd(level.Mob, level.Zone);
                    }
                }
            }

            string zone = fight.Zone.Length > 0 ? fight.Zone : mobZones!.GetValueOrDefault(fight.TargetName) ?? string.Empty;
            int? expansion = zone.Length > 0 ? LevelingRanking.ExpansionOf(zones, zone) : null;
            DateOnly day = TlpServers.Today(DateTime.SpecifyKind(fight.StartTime, DateTimeKind.Local).ToUniversalTime());
            int? newest = TlpServers.Find(fight.Server)?.OpenExpansions(day) is { Count: > 0 } open ? open.Max() : null;
            string server = fight.Server.ToLowerInvariant();
            IEnumerable<string> mine = Logs.Where(l => string.Equals(l.ServerName, fight.Server, StringComparison.OrdinalIgnoreCase)).Select(l => l.CharacterName);
            foreach (RankingKill kill in ClassRankingRules.Build(fight.WithClassesAt(ClassLabelAt), mine, zone, expansion, newest))
            {
                if (resendFor is not null)
                {
                    if (kill.Name.Equals(resendFor, StringComparison.OrdinalIgnoreCase))
                    {
                        string sent = SentKey(server, kill);
                        _rankingPending.RemoveAll(p => p.Server == server && SentKey(p.Server, p.Kill) == sent); // one waiting with the old class
                        _rankingPending.Add((server, kill));
                        pending = null;
                    }

                    continue;
                }

                pending ??= new HashSet<(string Server, RankingKill Kill)>(_rankingPending);
                if (!RankingSent().Contains(SentKey(server, kill)) && pending.Add((server, kill)))
                {
                    _rankingPending.Add((server, kill));
                }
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
        List<string> choices = FirstsServers.Count > 0 ? FirstsServers.Prepend(AllServers).ToList() : new List<string>();
        if (!choices.SequenceEqual(RankingServers, StringComparer.OrdinalIgnoreCase))
        {
            string? keep = SelectedRankingServer;
            RankingServers.Clear();
            foreach (string s in choices)
            {
                RankingServers.Add(s);
            }

            SelectedRankingServer = keep is not null && choices.Contains(keep, StringComparer.OrdinalIgnoreCase) ? keep : null;
        }

        if (SelectedRankingServer is null || !RankingServers.Contains(SelectedRankingServer, StringComparer.OrdinalIgnoreCase))
        {
            SelectedRankingServer = FirstsServers.FirstOrDefault();
        }

        if (ParticipateClassRanking && _rankingBackfillRead < RankingBackfillRules && nowUtc >= _nextRankingBackfill && !_restoring
            && _startupLoadDone && !IsImporting && !_pipeline.IsImporting && !_reloadingAll && ExistingLogPaths().Count > 0)
        {
            _nextRankingBackfill = nowUtc + TimeSpan.FromMinutes(10);
            AutoImportTask = BackfillRankingAsync();
        }

        if (_rankingService is null || _rankingBusy)
        {
            return;
        }

        bool due = SelectedRankingServer is not null && nowUtc >= _nextRankingDownload;
        bool upload = _rankingPending.Count > 0 && ParticipateClassRanking && (SharedUploadsOpen || _rankingSendNow);
        if (!upload && !due)
        {
            return;
        }

        RankingTask = SyncClassRankingAsync(_rankingService, upload, due, nowUtc);
    }

    private async Task SyncClassRankingAsync(IClassRankingService service, bool upload, bool download, DateTime nowUtc)
    {
        _rankingBusy = true;
        try
        {
            if (upload && _rankingPending.Count > 0 && ParticipateClassRanking)
            {
                _rankingSendNow = false; // one try; what is left goes at the next sync
                EnsureSharingId();
                _rankingPending.RemoveAll(p => !EQOverwatch.Core.Drops.DropServers.CanShare(p.Server));
                foreach (IGrouping<string, (string Server, RankingKill Kill)> batch in _rankingPending.ToList().GroupBy(p => p.Server))
                {
                    foreach (List<RankingKill> kills in batch.Select(p => p.Kill).Take(RankingKillsPerSync).Chunk(50).Select(c => c.ToList()))
                    {
                        if (!await service.UploadAsync(batch.Key, _levelingId, _levelingKey, kills))
                        {
                            break; // too many today: the rest go at the next sync
                        }

                        _rankingShared += kills.Count;
                        _rankingPending.RemoveAll(p => p.Server == batch.Key && kills.Contains(p.Kill));
                        NoteRankingSent(batch.Key, kills);
                        download |= string.Equals(batch.Key, SelectedRankingServer, StringComparison.OrdinalIgnoreCase) || IsAllRankingServers;
                    }
                }
            }
            else if (!ParticipateClassRanking)
            {
                _rankingPending.Clear();
            }

            if (download && SelectedRankingServer is { } server && (server == AllServers || EQOverwatch.Core.Drops.DropServers.CanShare(server)))
            {
                _nextRankingDownload = nowUtc + RankingDownloadEvery;
                int expansion = SelectedRankingExpansion?.Number ?? 0;
                string key = RankingServiceKey(server);
                RankingBoard board = await service.DownloadAsync(key, expansion, _levelingId.Length > 0 ? _levelingId : "none");
                _rankingBoards[key] = board;
            }

            ReportSharing("Class ranking", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            ReportSharing("Class ranking", ex.Message, ex);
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
            ReportSharing("Class ranking", ex.Message, ex);
        }
    }

    /// <summary>
    /// Once when you take part (and again after leaving and joining): every fight the app keeps (all of them, from every log) goes to
    /// the ranking, so your characters' kills from past expansions are sent too (each counted for the expansion that was the server's
    /// newest on its day). Summaries keep what the ranking needs.
    /// </summary>
    private Task BackfillRankingAsync()
    {
        QueueClassRanking(_pipeline.HistoricalDps.Snapshot.Completed.Concat(_pipeline.LiveDps.Snapshot.Completed).ToList());
        _rankingSendNow = _rankingPending.Count > 0;
        _rankingBackfillRead = RankingBackfillRules;
        RequestSave();
        return Task.CompletedTask;
    }

    private Dictionary<string, string>? _classFixBefore;

    /// <summary>
    /// The character's class on each of their completed raid boss kills, by fight (kept as the "before" of a Class History change).
    /// </summary>
    public IReadOnlyDictionary<string, string> NoteRankedClasses(string name, string server)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (EncounterSnapshot fight in RankedFightsOf(name, server))
        {
            labels[RankedFightKey(fight)] = ClassLabelAt(name, server, fight.StartTime);
        }

        _classFixBefore = labels;
        return labels;
    }

    /// <summary>
    /// After a Class History change: the character's raid boss kills that now have a different class are sent again at the next sync.
    /// Returns how many fights.
    /// </summary>
    public int ResendFixedClasses(string name, string server)
    {
        Dictionary<string, string> before = _classFixBefore ?? new Dictionary<string, string>();
        _classFixBefore = null;
        List<EncounterSnapshot> changed = RankedFightsOf(name, server)
            .Where(f => before.TryGetValue(RankedFightKey(f), out string? was) && was != ClassLabelAt(name, server, f.StartTime))
            .ToList();
        if (changed.Count > 0 && ParticipateClassRanking)
        {
            QueueClassRanking(changed, resendFor: name); // sent at the next sync
        }

        return changed.Count;
    }

    private static string RankedFightKey(EncounterSnapshot fight) =>
        fight.TargetName + "|" + fight.StartTime.Ticks.ToString(CultureInfo.InvariantCulture);

    private IEnumerable<EncounterSnapshot> RankedFightsOf(string name, string server) =>
        _pipeline.HistoricalDps.CompletedNow().Concat(_pipeline.LiveDps.CompletedNow())
            .Where(f => f.Killed && !f.IsActive && IsRankedBoss(f.TargetName, f.Zone) && !_bossBlocks.IsBlocked(f.TargetName, f.Zone)
                        && (server.Length == 0 || f.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
                        && f.Participants.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));

    private static string SentKey(string server, RankingKill kill) =>
        string.Join("|", server, kill.Name, kill.Mob, kill.Start.ToString(CultureInfo.InvariantCulture)).ToLowerInvariant();

    private string? RankingSentPath => _dataDirectory is null ? null : Path.Combine(_dataDirectory, "ranking-sent.txt");

    /// <summary>The kills already sent to the ranking (kept on disk, so a restart or a reread of old logs doesn't send them again).</summary>
    private HashSet<string> RankingSent()
    {
        if (_rankingSent is not null)
        {
            return _rankingSent;
        }

        _rankingSent = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (RankingSentPath is { } path && File.Exists(path))
            {
                _rankingSent.UnionWith(File.ReadAllLines(path).Where(l => l.Length > 0));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // sent again; the service keeps one of each
        }

        return _rankingSent;
    }

    private void NoteRankingSent(string server, IEnumerable<RankingKill> kills)
    {
        List<string> keys = kills.Select(k => SentKey(server, k)).Where(RankingSent().Add).ToList();
        try
        {
            if (RankingSentPath is { } path && keys.Count > 0)
            {
                File.AppendAllLines(path, keys);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory for this session
        }
    }

    private void ForgetRankingSent()
    {
        _rankingSent = new HashSet<string>(StringComparer.Ordinal);
        _rankingSeen.Clear();
        try
        {
            if (RankingSentPath is { } path && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // left; the service keeps one of each
        }
    }

    private void UpdateRankingSummary() =>
        RankingShareSummary = ParticipateClassRanking
            ? $"Taking part. Sent this session: {_rankingShared.ToString(CultureInfo.CurrentCulture)} raid boss kill(s) of your own characters."
            : "Not taking part in the Server Class Ranking.";

    private RankingBoard _rankingShown = RankingBoard.Empty;

    /// <summary>Fills the class list from the downloaded ranking of the selected server.</summary>
    private void ShowRanking()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        string? server = SelectedRankingServer;
        RankingBoard board = server is not null && _rankingBoards.TryGetValue(RankingServiceKey(server), out RankingBoard? found) ? found : RankingBoard.Empty;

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

        _rankingShown = board;
        _rankingFilling = true;
        try
        {
            List<RankingClassOption> classes = board.Classes.OrderBy(c => c.Class, StringComparer.OrdinalIgnoreCase)
                .Select(c => new RankingClassOption(c.Class, c.Players)).ToList();
            string? keepClass = SelectedRankingClass?.Class;
            if (!classes.SequenceEqual(RankingClasses))
            {
                RankingClasses.Clear();
                foreach (RankingClassOption c in classes)
                {
                    RankingClasses.Add(c);
                }
            }

            // keep the picked class; else the class of the character you played last; else your first ranked class; else the first
            keepClass ??= LastPlayedLog() is { } played ? _pipeline.Roster.GetClass(played.CharacterName, played.ServerName) : null;
            keepClass = RankingClasses.Any(c => c.Class.Equals(keepClass, StringComparison.OrdinalIgnoreCase)) ? keepClass
                : board.Classes.FirstOrDefault(c => c.Rows.Any(r => r.Me == 1))?.Class;
            SelectedRankingClass = RankingClasses.FirstOrDefault(c => c.Class.Equals(keepClass, StringComparison.OrdinalIgnoreCase)) ?? RankingClasses.FirstOrDefault();
        }
        finally
        {
            _rankingFilling = false;
        }

        ShowRankingRows();

        string name = board.Expansion > 0 ? ZoneDirectory.ExpansionName(board.Expansion) : string.Empty;
        string age = board.Updated > 0 ? $" Updated {AgoText(DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(board.Updated).UtcDateTime)}." : string.Empty;
        int players = board.Classes.Sum(c => c.Players);
        string where = server == AllServers ? "on all servers" : server is null ? string.Empty : "on " + ServerNames.Display(server);
        RankingStatus = server is null ? "Add a character's log to see its server's ranking."
            : board.Classes.Count == 0 ? $"Nobody {where} has joined the ranking yet. Turn it on in Settings, Sharing.{age}"
            : $"{players.ToString(culture)} player(s) ranked {where} for {name}.{age}";
    }

    /// <summary>Fills the table (the top 10 and your own characters) and the server summary for the selected class.</summary>
    private void ShowRankingRows()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        ClassRankingRows.Clear();
        RankingServerRows.Clear();
        RankingClass? cls = SelectedRankingClass is { } pick
            ? _rankingShown.Classes.FirstOrDefault(c => c.Class.Equals(pick.Class, StringComparison.OrdinalIgnoreCase))
            : null;
        if (cls is null)
        {
            RankingTableTitle = string.Empty;
            return;
        }

        bool byScore = RankingByScore;
        int RankOf(RankingPlayer r) => byScore ? r.ScoreRank : r.FightRank;
        List<RankingPlayer> rows = cls.Rows.Where(r => RankOf(r) is > 0 and <= 10 || r.Me == 1)
            .OrderBy(r => RankOf(r) == 0 ? int.MaxValue : RankOf(r)).ToList();
        bool gap = false;
        foreach (RankingPlayer r in rows)
        {
            int rank = RankOf(r);
            if (!gap && (rank == 0 || rank > 10))
            {
                gap = true;
                ClassRankingRows.Add(new ClassRankingRow("⋯", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, false));
            }

            ClassRankingRows.Add(new ClassRankingRow(
                rank > 0 ? rank.ToString(culture) : "—",
                r.Name,
                r.Server is { Length: > 0 } sv ? ServerNames.Display(sv) : string.Empty,
                r.Score is { } s ? s.ToString("0.0", culture) : "needs 3 bosses",
                r.OverallSdps.ToString("N0", culture),
                r.Best is { } b ? $"{b.Mob} · {b.Sdps.ToString("N0", culture)}" : string.Empty,
                r.Bosses.ToString(culture),
                r.Verified == 1 ? "✓" : string.Empty,
                r.Me == 1));
        }

        int shown = Math.Min(10, cls.Players);
        RankingTableTitle = $"{cls.Class} · top {shown.ToString(culture)} of {cls.Players.ToString(culture)}";
        foreach (RankingServerSummary s in cls.Servers ?? Array.Empty<RankingServerSummary>())
        {
            RankingServerRows.Add(new RankingServerRow(ServerNames.Display(s.Server), s.Players.ToString(culture), s.AverageScore.ToString("0.0", culture)));
        }
    }
}
