using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.ResourceHunter;
using EQOverwatch.Core.Maps;

namespace EQOverwatch.App.ViewModels;

/// <summary>A zone on the Leveling tab.</summary>
public sealed record LevelingZoneView(string Zone, string Expansion, string XpPerHour, string KillsPerHour, int Players, string Hours, string Data,
    string PlatPerHour = "—", string MobLevels = "—", string BonusToday = "—", string WithBonus = "—", string YourXpPerHour = "—", int Rank = 0,
    bool Pinned = false, string MedianHp = "—");

/// <summary>A mob in the selected zone: its levels and the experience per kill your characters got near your level.</summary>
public sealed record BestMobView(string Mob, string Levels, string XpPerKill, int Kills, string Hp = "—", string HpPerPercent = "—");

/// <summary>One level band of the leveling path.</summary>
public sealed record LevelingPathView(string Levels, string Zone, string XpPerHour = "");

/// <summary>An expansion checkbox on the Leveling tab.</summary>
public sealed partial class ExpansionChoice : ObservableObject
{
    private readonly Action _changed;

    public ExpansionChoice(int number, string name, bool isOn, Action changed)
    {
        Number = number;
        Name = name;
        _isOn = isOn;
        _changed = changed;
    }

    public int Number { get; }
    public string Name { get; }

    [ObservableProperty]
    private bool _isOn;

    partial void OnIsOnChanged(bool value) => _changed();
}

// The Leveling tab: the best zones for a level band and a path to the top, from your logs and (when switched on) everyone's.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan LevelingScanEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LevelingDownloadEvery = TimeSpan.FromHours(1);
    private const int TopZones = 10;

    private readonly LevelingStore _leveling = new();
    private readonly Dictionary<string, SharedLeveling> _sharedLeveling = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _nextLevelingDownload = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _nextLevelingUpload = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<int>> _levelingExpansions = new(StringComparer.OrdinalIgnoreCase);
    private ILevelingService? _levelingService;
    private DateTime _nextLevelingScan = DateTime.MinValue;
    private bool _levelingBusy;
    private bool _levelingShowing;
    private readonly object _levelingShow = new(); // without a screen thread (tests), two reads can finish at the same time
    private ZoneDirectory? _levelingZones;
    private string _levelingZonesFolder = string.Empty;

    public ObservableCollection<string> LevelingServers { get; } = new();
    /// <summary>The level ranges to pick from, "1–5" to the server's level cap.</summary>
    public ObservableCollection<string> LevelingBands { get; } = new() { LevelingRanking.BandText(1) };

    /// <summary>
    /// The picked range of <see cref="LevelingLevel"/>. Picking one uses your character's level on the server when it is in the range, and
    /// the range's first level otherwise.
    /// </summary>
    public string? SelectedLevelingBand
    {
        get => LevelingRanking.BandText(LevelingRanking.BandOf(LevelingLevel));
        set
        {
            int index = value is null ? -1 : LevelingBands.IndexOf(value);
            if (index < 0 || value == SelectedLevelingBand)
            {
                return;
            }

            int first = (index * LevelingRanking.BandSize) + 1;
            int own = SelectedLevelingServer is { } server ? LevelOnServer(server) : 0;
            LevelingLevel = own > 0 && LevelingRanking.BandOf(own) == first ? own : first;
        }
    }

    public ObservableCollection<ExpansionChoice> LevelingExpansionChoices { get; } = new();
    public ObservableCollection<LevelingZoneView> LevelingZoneRows { get; } = new();
    public ObservableCollection<LevelingPathView> LevelingPathRows { get; } = new();

    [ObservableProperty]
    private string? _selectedLevelingServer;

    [ObservableProperty]
    private int _levelingLevel = 1;

    [ObservableProperty]
    private bool _useSharedLeveling;

    [ObservableProperty]
    private bool _shareMyLeveling;

    [ObservableProperty]
    private string _levelingBandText = "1–5";

    [ObservableProperty]
    private string _levelingStatus = "Reading your logs for leveling…";

    [ObservableProperty]
    private string _levelingExpansionHint = string.Empty;

    /// <summary>"Best zones for levels 51–55, from every server, in the expansions open on Teek".</summary>
    [ObservableProperty]
    private string _levelingScopeText = string.Empty;

    /// <summary>The last background scan, upload or download (for tests).</summary>
    public Task LevelingTask { get; private set; } = Task.CompletedTask;

    /// <summary>Connects the shared leveling service and where your stretches are kept.</summary>
    public void ConfigureLeveling(ILevelingService service, string storagePath)
    {
        _levelingService = service;
        _leveling.SetStoragePath(storagePath);
        ConfigureTaskRewards(storagePath);
        ConfigureHotZones(storagePath);
        _nextLevelingScan = DateTime.MinValue;
        ShowLeveling();
    }

    private void RestoreLeveling(Core.Settings.AppSettings settings)
    {
        _namedId = settings.LevelingId ?? string.Empty;
        _namedKey = settings.LevelingKey ?? string.Empty;
        _levelingExpansions = new Dictionary<string, List<int>>(settings.LevelingExpansions ?? new(), StringComparer.OrdinalIgnoreCase);
        LevelingAa = settings.LevelingAa;
        HasAdventurersPerk = settings.HasAdventurersPerk;
        UseSharedLeveling = settings.UseSharedLeveling;
        ShareMyLeveling = settings.ShareMyLeveling;
        ShareServerFirsts = settings.ShareServerFirsts;
        ParticipateClassRanking = settings.ParticipateClassRanking;
        _firstsDeletePending = settings.FirstsDeletePending && !ShareServerFirsts;
        _rankingDeletePending = settings.RankingDeletePending && !ParticipateClassRanking;
    }

    partial void OnUseSharedLevelingChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        _nextLevelingDownload.Clear();
        _nextLevelingScan = DateTime.MinValue;
        if (value)
        {
            SharingSwitchedOn();
        }

        ShowLeveling();
    }

    partial void OnShareMyLevelingChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        _nextLevelingUpload.Clear();
        _nextExpUpload.Clear();
        _nextLevelingScan = DateTime.MinValue;
        if (value)
        {
            SharingSwitchedOn();
        }
    }

    /// <summary>The Exp button.</summary>
    public bool LevelingExp
    {
        get => !LevelingAa;
        set
        {
            if (value)
            {
                LevelingAa = false;
            }
        }
    }

    /// <summary>The level was picked by hand: it stays until the app closes.</summary>
    private bool _levelingLevelByHand;
    private int _levelingLevelPicked;
    private bool _settingLevelingLevel;

    partial void OnLevelingLevelChanged(int value)
    {
        if (!_settingLevelingLevel)
        {
            _levelingLevelByHand = true;
            _levelingLevelPicked = value;
            LevelingFollowText = string.Empty;
        }

        OnPropertyChanged(nameof(SelectedLevelingBand));
        ShowLeveling();
    }

    /// <summary>Sets the level for a server (<see cref="LevelOnServer"/>), unless one was picked by hand (one above this server's cap shows as the cap).</summary>
    private void SetLevelFor(string server)
    {
        if (_levelingLevelByHand)
        {
            _levelingLevelServer = server;
            ShowLevelChoices(server, Math.Min(_levelingLevelPicked, LevelCapOf(server)));
            return;
        }

        int level = LevelOnServer(server);
        ShowLevelChoices(server, level);
    }

    /// <summary>The highest level a server allows today; the game's highest on a server without a cap.</summary>
    private static int LevelCapOf(string server) =>
        Core.Tlp.TlpServers.Find(server)?.LevelCap(Core.Tlp.TlpServers.Today(DateTime.UtcNow)) ?? Core.Tlp.TlpServers.MaxLevel;

    /// <summary>
    /// Lists the level ranges up to the server's cap (or <paramref name="level"/>, when a character is above it) and picks one. Ranges are added
    /// before and taken away after the pick, so the drop-down never loses its selection.
    /// </summary>
    private void ShowLevelChoices(string server, int level)
    {
        int count = ((Math.Max(LevelCapOf(server), level) - 1) / LevelingRanking.BandSize) + 1;
        lock (LevelingBands) // a finished log scan can get here at the same time when there is no window (tests)
        {
            while (LevelingBands.Count < count)
            {
                LevelingBands.Add(LevelingRanking.BandText((LevelingBands.Count * LevelingRanking.BandSize) + 1));
            }
        }

        _settingLevelingLevel = true;
        try
        {
            LevelingLevel = level;
        }
        finally
        {
            _settingLevelingLevel = false;
        }

        lock (LevelingBands)
        {
            while (LevelingBands.Count > count)
            {
                LevelingBands.RemoveAt(LevelingBands.Count - 1);
            }
        }
    }

    partial void OnSelectedLevelingServerChanged(string? value)
    {
        if (value is null)
        {
            return;
        }

        lock (_levelingShow)
        {
            ShowLevelingServer(value);
        }
    }

    private void ShowLevelingServer(string value)
    {
        bool another = !value.Equals(_levelingLevelServer, StringComparison.OrdinalIgnoreCase); // the same one again: its level stays
        if (_levelingShowing)
        {
            if (another)
            {
                SetLevelFor(value); // set while the tab is busy: its level still follows
            }

            return;
        }

        if (another)
        {
            _levelingShowing = true;
            SetLevelFor(value);
            _levelingShowing = false;
        }

        ShowLeveling(rebuildExpansions: true);
    }

    /// <summary>"Level of StackPrime, the lowest of your characters logged in here.", or empty when it isn't a character's or was typed.</summary>
    [ObservableProperty]
    private string _levelingFollowText = string.Empty;

    /// <summary>Your character on a server you played last (by its log's last line), or null.</summary>
    private string? LevelingCharacter(string server) =>
        Logs.Where(l => !l.IsRetired && string.Equals(l.ServerName, server, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(l.CharacterName))
            .OrderByDescending(l => _pipeline.Activity.LastLineOn(l.CharacterName, l.ServerName))
            .Select(l => l.CharacterName).FirstOrDefault();

    /// <summary>
    /// The level the Leveling tab gets for a server at a login: the lowest of your characters in the game there, else your character played last there (its current level), else the highest level of
    /// your newest leveling there (boxed characters share a start), else 1.
    /// </summary>
    private string? _levelingLevelServer;

    private int LevelOnServer(string server)
    {
        _levelingLevelServer = server;
        (string Name, int Level) lowest = _pipeline.Activity.InGameOn(server, DateTime.UtcNow)
            .Select(c => (Name: c, Level: _pipeline.Roster.GetLevel(c, server))).Where(c => c.Level > 0)
            .OrderBy(c => c.Level).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (lowest.Level > 0)
        {
            LevelingFollowText = $"Level of {lowest.Name}, the lowest of your characters logged in here.";
            return lowest.Level;
        }

        string? character = LevelingCharacter(server);
        int level = character is null ? 0 : _pipeline.Roster.GetLevel(character, server);
        LevelingFollowText = character is not null && level > 0 ? $"Level of {character}, the character you played last here." : string.Empty;
        if (level > 0)
        {
            return level;
        }

        IReadOnlyList<LevelingStretch> mine = _leveling.Stretches(server);
        long newest = mine.Select(s => s.Start).DefaultIfEmpty(0).Max();
        return mine.Where(s => s.Start == newest).Select(s => s.Level).DefaultIfEmpty(1).Max();
    }

    /// <summary>Goes back to the expansions found from the zones seen on the server.</summary>
    [RelayCommand]
    private void UseZonesSeenForExpansions()
    {
        if (SelectedLevelingServer is { } server && _levelingExpansions.Remove(server))
        {
            RequestSave();
        }

        ShowLeveling(rebuildExpansions: true);
    }

    /// <summary>Every tick: reads new log lines for leveling every few minutes, then shares and downloads when switched on.</summary>
    private void RefreshLeveling(DateTime nowUtc)
    {
        if (_levelingBusy || nowUtc < _nextLevelingScan || Logs.Count == 0 || (_dataDirectory is not null && _levelingService is null)) // not loaded yet
        {
            return;
        }

        _nextLevelingScan = nowUtc + LevelingScanEvery;
        var logs = Logs.Where(l => !string.IsNullOrEmpty(l.FilePath) && !string.IsNullOrEmpty(l.ServerName))
            .Select(l => (l.FilePath, l.ServerName)).Distinct().ToList();
        LevelingTask = RunLevelingAsync(logs, nowUtc);
    }

    private long _levelingGrowth = long.MinValue;

    private async Task RunLevelingAsync(List<(string Path, string Server)> logs, DateTime nowUtc)
    {
        _levelingBusy = true;
        try
        {
            if (LogsGrew(ref _levelingGrowth, logs.Count))
            {
                await Task.Run(() =>
                {
                    _leveling.CorrectLessons(logs);
                    _leveling.AddGroupSizes(logs);
                    foreach ((string path, int level) in _leveling.CorrectLevels(logs, nowUtc))
                    {
                        _taskRewards.SetLevel(path, level);
                    }

                    _leveling.Scan(logs, nowUtc);
                    ScanTaskRewards(logs);
                }); // sharing and downloads below go on either way
            }

            IEnumerable<string> servers = _leveling.Servers().Concat(_taskRewards.Servers()).Concat(logs.Select(l => l.Server.ToLowerInvariant())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (_levelingService is { } remover && _leveling.ReadAgain && ShareMyLeveling)
            {
                // Read again under a newer power-leveling rule: what was shared under the old one is taken down, then shared again.
                if (AnonymousId.Length > 0 && AnonymousKey.Length > 0)
                {
                    foreach (string server in servers)
                    {
                        await remover.DeleteAsync(server, AnonymousId, AnonymousKey);
                        _taskRewards.ForgetShared(server); // the task rewards and hot zones went with it: shared again
                        _hotZones.ForgetShared(server);
                        _nextExpUpload.Remove(server);
                    }
                }

                _leveling.ReadAgainHandled();
            }

            if (_levelingService is { } resender && ShareMyLeveling && SharedUploadsOpen && AnonymousId.Length > 0 && AnonymousKey.Length > 0)
            {
                // Shared with kills at double experience (Lesson of the Devoted): taken down there and shared again at the normal value.
                foreach (string server in _leveling.Resend)
                {
                    await resender.DeleteAsync(server, AnonymousId, AnonymousKey);
                    _leveling.ForgetShared(server);
                    _taskRewards.ForgetShared(server);
                    _hotZones.ForgetShared(server);
                    _nextLevelingUpload.Remove(server);
                    _nextExpUpload.Remove(server);
                }
            }

            if (_levelingService is { } service)
            {
                foreach (string server in servers)
                {
                    await ShareLevelingAsync(service, server, nowUtc);
                }

                await DownloadAllLevelingAsync(service, nowUtc);
                await SyncTaskRewardsAsync(service, servers, nowUtc);
                await SyncHotZonesAsync(service, nowUtc);
                await SyncExpLevelsAsync(service, nowUtc);

                ReportSharing("Leveling", null);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LevelingStatus = "Shared leveling: " + ex.Message;
            ReportSharing("Leveling", ex.Message, ex);
            _nextExpUpload.Clear();
            _nextLevelingUpload.Clear(); // try again at the next scan rather than in a day
        }
        finally
        {
            _levelingBusy = false;
        }

        // The first scan of a log can finish after the tab was filled: pick up the level and the expansions it found.
        if (SelectedLevelingServer is { } current)
        {
            if (LevelingLevel <= 1)
            {
                SetLevelFor(current);
            }

            ShowLeveling(rebuildExpansions: !_levelingExpansions.ContainsKey(current));
        }

        UpdateShareSummaries();
    }

    private async Task ShareLevelingAsync(ILevelingService service, string server, DateTime nowUtc)
    {
        // Servers the service doesn't take shared data from (the answer was "isn't supported") are kept on this PC only.
        if (!ShareMyLeveling || !SharedUploadsOpen || !Core.Drops.DropServers.CanShare(server) || nowUtc < _nextLevelingUpload.GetValueOrDefault(server))
        {
            return;
        }

        IReadOnlyList<LevelingStretch> unshared = _leveling.Unshared(server);
        _nextLevelingUpload[server] = nowUtc + SharedDropsUploadEvery; // once a sync (new stretches only)
        if (unshared.Count == 0)
        {
            return;
        }

        EnsureAnonymousId();
        List<LevelingStretch> batch = unshared.OrderBy(s => s.Start).Take(20_000).ToList();
        if (await service.UploadAsync(server, AnonymousId, AnonymousKey, batch))
        {
            _leveling.MarkShared(server, batch[^1].Start);
        }
    }

    /// <summary>Everyone's leveling on every server in one download (hourly), also kept per server for the Experience tab's zone median.</summary>
    private async Task DownloadAllLevelingAsync(ILevelingService service, DateTime nowUtc)
    {
        if (!UseSharedLeveling || nowUtc < _nextLevelingDownload.GetValueOrDefault(PooledKey))
        {
            return;
        }

        _nextLevelingDownload[PooledKey] = nowUtc + LevelingDownloadEvery;
        SetPooledLeveling(await service.DownloadAllAsync(AnonymousId.Length > 0 ? AnonymousId : "none"), DateTime.UtcNow);
        if (_pooledLeveling is { Sizes: true })
        {
            _leveling.ShareSizes(); // once: what was shared before goes up again with its group sizes
        }
    }

    private const string PooledKey = "all";

    private SharedLeveling? _pooledLeveling;
    private DateTime _pooledLevelingAt;

    /// <summary>Keeps a download of every server's leveling (also split per server).</summary>
    public void SetPooledLeveling(SharedLeveling pooled, DateTime atUtc)
    {
        _pooledLeveling = pooled;
        _pooledLevelingAt = atUtc;
        _sharedLeveling.Clear();
        foreach (var server in pooled.Rows.GroupBy(r => r.Server, StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length > 0))
        {
            _sharedLeveling[server.Key] = new SharedLeveling(server.ToList(),
                server.Select(r => r.Zone).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), server.Select(r => r.Player).Distinct().Count());
            _sharedLevelingAt[server.Key] = atUtc;
        }
    }

    /// <summary>Your own rows on every server you played, and everyone's on every server when shared leveling is on.</summary>
    private List<LevelingRow> PooledLevelingRows()
    {
        var rows = new List<LevelingRow>();
        foreach (string server in _leveling.Servers())
        {
            string key = server.ToLowerInvariant();
            rows.AddRange(LevelingRanking.Rows(ScaledStretches(server), "you").Select(r => r with { Server = key }));
        }

        if (UseSharedLeveling && _pooledLeveling is { } pooled)
        {
            rows.AddRange(pooled.Rows);
        }

        return rows;
    }

    /// <summary>Today's Resource Hunter bonus of a zone on a server, or null.</summary>
    private ResourceBonus? LevelingBonusToday(string server, string zone) =>
        _pipeline.ResourceHunter.TodayIn(server, zone, DateTime.UtcNow)?.Bonus;

    private ZoneDirectory LevelingZones()
    {
        string folder = EqFolderPath ?? string.Empty;
        if (_levelingZones is null || !folder.Equals(_levelingZonesFolder, StringComparison.OrdinalIgnoreCase))
        {
            _levelingZones = ZoneDirectory.Load(folder);
            _levelingZonesFolder = folder;
        }

        return _levelingZones;
    }

    /// <summary>Refills the Leveling tab from your stretches and the shared rows (UI thread).</summary>
    private void ShowLeveling(bool rebuildExpansions = false)
    {
        lock (_levelingShow)
        {
            ShowLevelingNow(rebuildExpansions);
        }
    }

    private void ShowLevelingNow(bool rebuildExpansions)
    {
        if (_levelingShowing)
        {
            return;
        }

        _levelingShowing = true;
        try
        {
            List<string> servers = _leveling.Servers()
                .Concat(Logs.Select(l => l.ServerName).Where(s => !string.IsNullOrEmpty(s)).Select(s => s.ToLowerInvariant()))
                .Concat(Core.Drops.DropServers.All)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            if (!servers.SequenceEqual(LevelingServers, StringComparer.OrdinalIgnoreCase))
            {
                string? keep = SelectedLevelingServer;
                LevelingServers.Clear();
                foreach (string s in servers)
                {
                    LevelingServers.Add(s);
                }

                // Every live and TLP server can be picked; it starts on one you play (the one played last first).
                string? played = _pipeline.Activity.Logins.Last?.Server.ToLowerInvariant() ?? Logs.Where(l => !string.IsNullOrEmpty(l.ServerName))
                    .OrderByDescending(l => _pipeline.Activity.LastLineOn(l.CharacterName, l.ServerName))
                    .Select(l => l.ServerName.ToLowerInvariant()).FirstOrDefault() ?? _leveling.Servers().FirstOrDefault();
                SelectedLevelingServer = keep is not null && servers.Contains(keep, StringComparer.OrdinalIgnoreCase) ? keep
                    : played is not null && servers.Contains(played, StringComparer.OrdinalIgnoreCase) ? played : servers.FirstOrDefault();
                if (SelectedLevelingServer is { } first && keep is null)
                {
                    SetLevelFor(first);
                }

                rebuildExpansions = true;
            }

            string? server = SelectedLevelingServer;
            if (server is not null && !server.Equals(_levelingLevelServer, StringComparison.OrdinalIgnoreCase))
            {
                SetLevelFor(server); // the server changed while the tab was busy (e.g. following a login)
            }

            LevelingZoneRows.Clear();
            LevelingPathRows.Clear();
            if (server is null)
            {
                LevelingStatus = "Add a character's log on the Characters tab to see leveling zones.";
                return;
            }

            IReadOnlyList<LevelingStretch> mine = _leveling.Stretches(server);
            List<LevelingRow> rows = PooledLevelingRows();
            LevelingMode mode = LevelingMode_;

            ZoneDirectory zones = LevelingZones();
            IEnumerable<string> seenHere = mine.Select(s => s.Zone).Concat(rows.Where(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).Select(r => r.Zone));
            IReadOnlySet<int> open = LevelingOpenExpansions(server, zones, seenHere, rebuildExpansions);
            Func<string, bool> allowed = zone => LevelingRanking.ExpansionOf(zones, zone) is not { } e || e == 0 || open.Contains(e);

            CultureInfo culture = CultureInfo.CurrentCulture;
            int band = LevelingRanking.BandOf(LevelingLevel);
            LevelingBandText = LevelingRanking.BandText(band);
            IReadOnlyList<ZoneRank> ranked = LevelingRanking.RankPooled(rows, band, mode, allowed);
            string? keepZone = SelectedLevelingZone?.Zone;

            // Today's Resource Hunter experience and AA bonus zones go first (AA ones first in AA mode), then the ranking.
            ResourceBonus pinFirst = mode == LevelingMode.Aa ? ResourceBonus.Aa : ResourceBonus.Experience;
            ResourceBonus pinSecond = mode == LevelingMode.Aa ? ResourceBonus.Experience : ResourceBonus.Aa;
            int Pin(ZoneRank r) => LevelingBonusToday(server, r.Zone) is { } b ? b == pinFirst ? 0 : b == pinSecond ? 1 : 2 : 2;
            var pinned = ranked.Where(r => Pin(r) < 2).OrderBy(Pin).ThenByDescending(r => r.Enough).ThenByDescending(r => r.XpPerHour).ToList();
            var rest = ranked.Where(r => Pin(r) == 2).ToList();
            var shown = pinned.Concat(rest.Where(r => r.Enough).Take(TopZones)).ToList();
            if (rest.Count(r => r.Enough) < TopZones)
            {
                shown.AddRange(rest.Where(r => !r.Enough).Take(TopZones - rest.Count(r => r.Enough)));
            }

            // Zones you played in this band and mode are always listed, under the others when they are not ranked yet.
            bool InMode(LevelingStretch st) => mode == LevelingMode.Aa ? st.Xp <= 0 && st.Aa > 0 : st.Xp > 0;
            var playedZones = mine.Where(st => LevelingRanking.BandOf(st.Level) == band && InMode(st)).Select(st => st.Zone).ToHashSet(StringComparer.OrdinalIgnoreCase);
            shown.AddRange(ranked.Where(r => playedZones.Contains(r.Zone) && !shown.Contains(r)));

            int rank = 0;
            int bandLow = LevelingRanking.BandOf(LevelingLevel);
            HashSet<string> killedMobs = KilledMobs();
            foreach (ZoneRank r in shown)
            {
                bool isPinned = Pin(r) < 2;
                ResourceBonus? bonus = LevelingBonusToday(server, r.Zone);
                string bonusText = bonus is { } b ? ResourceHunterText.Label(b) : "—";
                if (bonus == ResourceBonus.Experience && TodayExperienceSize(server, r.Zone) is { } pct)
                {
                    bonusText += " +" + pct.ToString("0", culture) + "%";
                }

                LevelingZoneRows.Add(new LevelingZoneView(
                    r.Zone,
                    LevelingRanking.ExpansionOf(zones, r.Zone) is { } e && e > 0 ? ZoneDirectory.ExpansionName(e) : "—",
                    "—",
                    r.KillsPerHour.ToString("0", culture),
                    r.Players,
                    r.Hours.ToString("0.0", culture),
                    r.DataText,
                    r.PlatPerHour > 0 ? r.PlatPerHour.ToString("N0", culture) + "p" : "—",
                    ZoneMobLevels(r.Zone),
                    bonusText,
                    YourXpPerHour: YourZoneXp(r.Zone),
                    Rank: ++rank,
                    Pinned: isPinned,
                    MedianHp: ZoneMedianHp(r.Zone, bandLow, bandLow + LevelingRanking.BandSize - 1, killedMobs)));
            }

            SelectedLevelingZone = LevelingZoneRows.FirstOrDefault(z => z.Zone == keepZone) ?? LevelingZoneRows.FirstOrDefault();
            foreach ((int pathBand, ZoneRank? best) in LevelingRanking.PathPooled(rows, LevelingLevel, mode, allowed, LevelCapOf(server)))
            {
                LevelingPathRows.Add(new LevelingPathView(LevelingRanking.BandText(pathBand), best?.Zone ?? "Not enough data"));
            }

            _levelingTopZone = shown.FirstOrDefault()?.Zone;
            LevelingEtaText = LevelingEta(server, mode, DateTime.UtcNow);
            LevelingScopeText = $"Best zones for levels {LevelingBandText}, from every server, in the expansions open on {EQOverwatch.Core.Tlp.ServerNames.Display(server)}";

            double hours = mine.Sum(s => s.Seconds) / 3600;
            int servers_ = rows.Where(r => r.Player != "you").Select(r => r.Server).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            string sharedText = !UseSharedLeveling ? "Shared leveling is off, so only your own logs are used."
                : _pooledLeveling is null ? "Shared leveling: not downloaded yet."
                : $"Shared leveling: {_pooledLeveling.Players.ToString(culture)} other player(s) on {servers_.ToString(culture)} server(s), from {AgoText(DateTime.UtcNow - _pooledLevelingAt)}.";
            LevelingStatus = $"Your logs: {mine.Count.ToString(culture)} stretches on {EQOverwatch.Core.Tlp.ServerNames.Display(server)} ({hours.ToString("0.0", culture)} h). {sharedText} " +
                             $"Each player's rate counts against their own server's typical rate, so experience rates and bonuses don't change the order, and group play counts for what the kills would give alone. " +
                             $"A zone is ranked once {LevelingRanking.MinPlayers} players and {LevelingRanking.MinHours.ToString(culture)} hours are in.";
        }
        finally
        {
            _levelingShowing = false;
        }

        ShowTasks();
        ShowHotZones();
    }

    /// <summary>The server's expansions: the ones set by hand on this tab, or every expansion up to the newest zone seen there.</summary>
    private IReadOnlySet<int> LevelingOpenExpansions(string server, ZoneDirectory zones, IEnumerable<string> seen, bool rebuild)
    {
        IReadOnlySet<int> inferred = LevelingRanking.InferExpansions(zones, seen);
        bool byHand = _levelingExpansions.TryGetValue(server, out List<int>? chosen);
        Core.Tlp.TlpServer? tlp = Core.Tlp.TlpServers.Find(server);
        // A TLP server offers only the expansions it has open (its unlock schedule); you can still untick some of them.
        IReadOnlySet<int>? tlpOpen = tlp?.OpenExpansions(Core.Tlp.TlpServers.Today(DateTime.UtcNow));
        bool live = tlpOpen is null && Core.Drops.DropServers.CanShare(server);
        if (live)
        {
            tlpOpen = Enumerable.Range(1, ZoneDirectory.ExpansionNames.Count).ToHashSet(); // a live server has every expansion
        }

        IReadOnlySet<int> open = tlpOpen is not null
            ? byHand ? tlpOpen.Where(n => chosen!.Contains(n) || n > chosen!.DefaultIfEmpty(0).Max()).ToHashSet() : tlpOpen // a newer unlock starts ticked
            : byHand ? chosen!.ToHashSet() : inferred;
        LevelingExpansionHint = zones.Expansions.Any()
            ? live ? "Every expansion is open on this live server. Untick any to leave their zones out."
            : tlpOpen is not null ? "The expansions open on this server, from its unlock dates. Untick any to leave their zones out."
            : byHand ? "Set by hand for this server."
            : "Found from the zones seen on this server. Tick or untick to change."
            : "Choose the EQ folder on the Characters tab to filter zones by expansion.";

        if (rebuild || LevelingExpansionChoices.Count == 0)
        {
            IEnumerable<int> offered = tlpOpen is not null
                ? tlpOpen.Order()
                : Enumerable.Range(1, Math.Min(ZoneDirectory.ExpansionNames.Count, Math.Max(5, Math.Max(inferred.DefaultIfEmpty(1).Max(), open.DefaultIfEmpty(1).Max()) + 3)));
            LevelingExpansionChoices.Clear();
            foreach (int n in offered)
            {
                LevelingExpansionChoices.Add(new ExpansionChoice(n, ZoneDirectory.ExpansionName(n), open.Contains(n), OnExpansionTicked));
            }
        }

        return open;
    }

    private void OnExpansionTicked()
    {
        if (_levelingShowing || SelectedLevelingServer is not { } server)
        {
            return;
        }

        _levelingExpansions[server] = LevelingExpansionChoices.Where(c => c.IsOn).Select(c => c.Number).ToList();
        RequestSave();
        ShowLeveling();
    }

    /// <summary>Your own XP per hour in the zone over the last 7 days (all your characters), or a dash.</summary>
    private string YourZoneXp(string zone) =>
        ZoneXpRows.FirstOrDefault(z => z.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase))?.XpPerHour ?? "—";
}
