using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.App.Services;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Discovery;
using EQOverwatch.Core.Loot;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.ResourceHunter;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>A row of the Loot Log's coin view: where coin came from, today and over the chosen range.</summary>
public sealed record CoinSourceRow(string Source, string TodayReceived, string TodayGiven, string Received, string Given);

/// <summary>A completed trade that moved coin.</summary>
public sealed record CoinTradeRow(string Time, string Character, string With, string Received, string Given);

// Hotbar 6 buttons on the Characters tab, the bonus zone pop-up at login, Gate collapses, Feign Death failures and coin by source.
public partial class MainViewModel
{
    /// <summary>How often the logs are read again for Gate, Feign Death and coin lines.</summary>
    public static readonly TimeSpan TallyScanEvery = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan ButtonCheckEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan GateDownloadEvery = TimeSpan.FromHours(6);

    private readonly LogTallyStore _tallies = new();
    private DateTime _nextTallyScan = DateTime.MinValue;
    private DateTime _nextButtonCheck = DateTime.MinValue;
    private DateTime _nextGateDownload = DateTime.MinValue;
    private bool _talliesBusy;
    private long _talliesShown = -1;
    private readonly Dictionary<string, string> _bonusAlerted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _gatesShared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Completed, int Collapsed)> _serverGates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The last read of the logs for Gate, Feign Death and coin, for tests.</summary>
    public Task TallyTask { get; private set; } = Task.CompletedTask;

    /// <summary>The totals read from the logs (tests feed it lines).</summary>
    public LogTallyStore Tallies => _tallies;

    /// <summary>When a character logs in, show today's bonus zones that fit its level (once a day).</summary>
    [ObservableProperty]
    private bool _bonusLoginAlert = true;

    partial void OnBonusLoginAlertChanged(bool value) => SaveUnlessRestoring();

    [ObservableProperty]
    private IReadOnlyList<CoinSourceRow> _coinSourceRows = Array.Empty<CoinSourceRow>();

    [ObservableProperty]
    private IReadOnlyList<CoinTradeRow> _coinTradeRows = Array.Empty<CoinTradeRow>();

    public bool IsCoinView => LootViewIndex == 6;

    partial void OnLootViewIndexChanged(int value) => OnPropertyChanged(nameof(IsCoinView));

    private void RestoreV180(AppSettings settings)
    {
        BonusLoginAlert = settings.BonusLoginAlert;
        _bonusAlerted.Clear();
        foreach (KeyValuePair<string, string> kv in settings.BonusAlerted ?? new())
        {
            _bonusAlerted[kv.Key] = kv.Value;
        }

        _gatesShared.Clear();
        foreach (KeyValuePair<string, string> kv in settings.GatesShared ?? new())
        {
            _gatesShared[kv.Key] = kv.Value;
        }
    }

    private void InitializeV180()
    {
        if (_dataDirectory is not null)
        {
            _tallies.SetStoragePath(Path.Combine(_dataDirectory, "tallies.json"));
        }

        _tallies.SetPersonaResolver((character, server, utc) => _pipeline.Progress.PersonaAt(character, server, utc));
    }

    private long _tallyGrowth = long.MinValue;

    private void TickV180(DateTime nowUtc)
    {
        if (!_talliesBusy && nowUtc >= _nextTallyScan)
        {
            _nextTallyScan = nowUtc + TallyScanEvery;
            // Only logs whose persona history is read, so each line is counted under the persona that was on.
            var logs = Logs.Where(l => !string.IsNullOrEmpty(l.FilePath) && _pipeline.Progress.IsScanned(l.CharacterName, l.ServerName))
                .Select(l => (l.FilePath, l.CharacterName, l.ServerName)).ToList();
            if (LogsGrew(ref _tallyGrowth, logs.Count))
            {
                TallyTask = ScanTalliesAsync(logs);
            }
        }

        if (_tallies.Version != _talliesShown)
        {
            ShowTallies();
        }

        if (nowUtc >= _nextButtonCheck)
        {
            _nextButtonCheck = nowUtc + ButtonCheckEvery;
            CheckHotbarButtons();
        }

        if (nowUtc >= _nextGateDownload && _resourceService is not null)
        {
            _nextGateDownload = nowUtc + GateDownloadEvery;
            _ = ShareGatesAsync(nowUtc);
        }

        AlertBonusesAtLogin(nowUtc);
    }

    /// <summary>Reads what is new in every log for Gate, Feign Death and coin lines (also called by tests).</summary>
    public async Task ScanTalliesAsync(IReadOnlyList<(string Path, string Character, string Server)> logs)
    {
        _talliesBusy = true;
        try
        {
            await Task.Run(() => _tallies.Scan(logs));
        }
        finally
        {
            _talliesBusy = false;
        }
    }

    /// <summary>Puts the Gate and Feign Death totals on the Characters tab and rebuilds the coin view.</summary>
    private void ShowTallies()
    {
        _talliesShown = _tallies.Version;
        CultureInfo culture = CultureInfo.CurrentCulture;
        foreach (WatchedLogConfig log in Logs)
        {
            ShowGate(log);
            IReadOnlyList<FeignBracket> feign = _tallies.Feign(log.CharacterName, log.ServerName, PersonaNow(log));
            int fails = feign.Sum(b => b.Fails);
            int casts = feign.Where(b => b.From == FeignBracket.Spell).Sum(b => b.Casts);
            log.FeignText = casts > 0 && fails == feign.Where(b => b.From == FeignBracket.Spell).Sum(b => b.Fails)
                ? GateRate(casts, fails, withCounts: true)
                : fails > 0 ? fails.ToString("N0", culture) : string.Empty;
        }

        RebuildCoin();
    }

    private void ShowGate(WatchedLogConfig log)
    {
        (int completed, int collapsed) = _tallies.Gate(log.CharacterName, log.ServerName, PersonaNow(log));
        log.GateText = GateRate(completed, collapsed, withCounts: true);
        log.ServerGateText = _serverGates.TryGetValue(log.ServerName, out (int Completed, int Collapsed) all) && all.Completed > 0
            ? GateRate(all.Completed, all.Collapsed, withCounts: false)
            : "—";
    }

    /// <summary>The persona that is on ("Bard"), or the class /who showed when the log hasn't named one.</summary>
    private string PersonaNow(WatchedLogConfig log)
    {
        string persona = _pipeline.Progress.CurrentPersona(log.CharacterName, log.ServerName);
        return persona.Length > 0 ? persona : log.ClassName;
    }

    /// <summary>"3 / 46 (6.5%)", or just "6.5%"; a dash with no completed casts.</summary>
    public static string GateRate(int completed, int collapsed, bool withCounts)
    {
        if (completed <= 0)
        {
            return "—";
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        string percent = (100.0 * collapsed / completed).ToString("0.0", culture) + "%";
        return withCounts ? $"{collapsed.ToString("N0", culture)} / {completed.ToString("N0", culture)} ({percent})" : percent;
    }

    /// <summary>Shares this install's Gate totals once a day per server and reads everyone's.</summary>
    private async Task ShareGatesAsync(DateTime nowUtc)
    {
        if (_resourceService is not { } service)
        {
            return;
        }

        string day = ResourceHunterText.Day(nowUtc);
        foreach (string server in _tallies.GateServers())
        {
            try
            {
                if (ShareMyMobStats && _gatesShared.GetValueOrDefault(server) != day)
                {
                    (int completed, int collapsed) = _tallies.GateOnServer(server);
                    EnsureAnonymousId();
                    if (AnonymousId.Length > 0 && AnonymousKey.Length > 0)
                    {
                        await service.UploadGatesAsync(server, AnonymousId, AnonymousKey, completed, collapsed);
                        _gatesShared[server] = day;
                        SaveUnlessRestoring();
                    }
                }

                if (UseSharedMobStats && await service.GatesAsync(server) is { } all)
                {
                    _serverGates[server] = all;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // tried again next time
            }
        }

        _talliesShown = -1;
    }

    // ───────────────────────── Feign Death ─────────────────────────

    [RelayCommand]
    private void ShowFeign(WatchedLogConfig? log)
    {
        if (log is null)
        {
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        var rows = _tallies.Feign(log.CharacterName, log.ServerName)
            .Select(b => new[]
            {
                b.Persona.Length > 0 ? b.Persona : "—", b.Range, b.Fails.ToString("N0", culture),
                b.From == FeignBracket.Spell ? b.Casts.ToString("N0", culture) + " casts" : b.SkillUps.ToString("N0", culture),
            })
            .ToList();
        _dialogs.ShowTable($"Feign Death: {log.CharacterName}",
            "Failures (\"has fallen to the ground\") for each persona: the monk ability by its skill at the time, which only counts failures because a "
            + "successful feign doesn't show in the log, and the necromancer and shadow knight spells against their casts.",
            new[] { "Persona", "Skill", "Failures", "Skill-ups / casts" }, rows);
    }

    // ───────────────────────── hotbar 6 buttons ─────────────────────────

    private IReadOnlyList<(string File, string ClassCode)> ButtonFiles(WatchedLogConfig log) =>
        HotbarButtons.FilesFor(EqDirectoryScanner.Normalize(EqFolderPath), log.CharacterName, log.ServerName, HotbarButtons.ClassCode(log.ClassName));

    /// <summary>Reads each character's settings files for the Data buttons on hotbar 6.</summary>
    private void CheckHotbarButtons()
    {
        if (string.IsNullOrWhiteSpace(EqFolderPath))
        {
            return;
        }

        foreach (WatchedLogConfig log in Logs)
        {
            ShowButtons(log);
        }
    }

    private void ShowButtons(WatchedLogConfig log)
    {
        IReadOnlyList<string>? missing;
        try
        {
            missing = HotbarButtons.MissingFor(ButtonFiles(log));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        log.DataButtonsText = missing is null ? "—" : missing.Count == 0 ? "✓ All" : "Missing " + string.Join(", ", missing);
        log.CanAddButtons = missing is { Count: > 0 };
    }

    [RelayCommand]
    private void AddHotbarButtons(WatchedLogConfig? log)
    {
        if (log is null)
        {
            return;
        }

        if (log.IsActiveNow)
        {
            _characterDataPresenter?.ShowMessage("Log out first",
                $"{log.CharacterName} is logged in. EverQuest rewrites its settings when it camps, so log {log.CharacterName} out and press Add again.");
            return;
        }

        try
        {
            int changed = HotbarButtons.AddTo(ButtonFiles(log));
            ShowButtons(log);
            _characterDataPresenter?.ShowMessage("Hotbar 6 buttons",
                changed == 0
                    ? $"Nothing was added for {log.CharacterName}: there was no free social or hotbar 6 slot."
                    : $"Added to {changed} settings file(s) of {log.CharacterName} (a copy of each is kept as .ini.bak). They are on hotbar 6 the next time it logs in.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _characterDataPresenter?.ShowMessage("Hotbar 6 buttons", $"The settings file couldn't be changed: {ex.Message}");
        }
    }

    // ───────────────────────── bonus pop-up at login ─────────────────────────

    private readonly HashSet<string> _activeForBonus = new(StringComparer.OrdinalIgnoreCase);

    private void AlertBonusesAtLogin(DateTime nowUtc)
    {
        foreach (WatchedLogConfig log in Logs)
        {
            string key = (log.CharacterName + "|" + log.ServerName).ToLowerInvariant();
            if (!log.IsActiveNow)
            {
                _activeForBonus.Remove(key);
                continue;
            }

            _activeForBonus.Add(key);
            string day = ResourceHunterText.Day(nowUtc);
            if (!BonusLoginAlert || _bonusAlerted.GetValueOrDefault(key) == day || TlpServers.Find(log.ServerName) is not { ResourceHunter: true })
            {
                continue;
            }

            int level = _pipeline.Roster.GetLevel(log.CharacterName, log.ServerName);
            if (level <= 0)
            {
                continue;
            }

            IReadOnlyList<ResourceZoneBonus> all = _pipeline.ResourceHunter.OnDay(log.ServerName, day);
            if (!all.Any(z => z.MaxLevel > 0))
            {
                continue; // today's list isn't in yet
            }

            _bonusAlerted[key] = day;
            SaveUnlessRestoring();
            List<BonusAlertZone> zones = BonusesFor(all, level);
            if (zones.Count == 0)
            {
                continue;
            }

            string server = log.ServerName;
            _dialogs.ShowBonusAlert($"Bonus zones for {log.CharacterName} ({level.ToString(CultureInfo.CurrentCulture)})", zones,
                zone => OpenResourceZone(server, zone));
        }
    }

    private static readonly ResourceBonus[] AlertOrder =
    {
        ResourceBonus.Experience, ResourceBonus.Aa, ResourceBonus.Loot, ResourceBonus.Coin, ResourceBonus.RareSpawn, ResourceBonus.Respawn,
        ResourceBonus.Skill, ResourceBonus.Faction,
    };

    /// <summary>Today's bonus zones whose level range holds <paramref name="level"/>: every bonus but "none" and "unknown".</summary>
    public static List<BonusAlertZone> BonusesFor(IEnumerable<ResourceZoneBonus> zones, int level)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        return zones.Where(z => z.MaxLevel > 0 && level >= z.MinLevel && level <= z.MaxLevel && Array.IndexOf(AlertOrder, z.Bonus) >= 0)
            .OrderBy(z => Array.IndexOf(AlertOrder, z.Bonus)).ThenBy(z => z.Zone, StringComparer.OrdinalIgnoreCase)
            .Select(z => new BonusAlertZone(z.Zone,
                $"{ResourceHunterText.Label(z.Bonus)} ({z.MinLevel.ToString(culture)}–{z.MaxLevel.ToString(culture)})"))
            .ToList();
    }

    /// <summary>Shows the zone on the Resource Hunter tab (today's tables, the zone's history picked).</summary>
    private void OpenResourceZone(string server, string zone)
    {
        DateTime now = DateTime.UtcNow;
        if (ResourceServers.FirstOrDefault(s => s.Equals(server, StringComparison.OrdinalIgnoreCase)) is { } key)
        {
            SelectedResourceServer = key;
        }

        SelectedResourceDay = ResourceDayToday;
        SelectedMainTab = ProgressTab;
        SelectedProgressTab = ResourceHunterTab;
        _resourcePickedZone = zone;
        ShowResourceBreakdown(now);
    }

    /// <summary>The Resource Hunter tab under Progress.</summary>
    public const int ResourceHunterTab = 4;

    // ───────────────────────── coin by source ─────────────────────────

    private void RebuildCoin()
    {
        string? serverFilter = ToolsServerFilter;
        int rangeDays = LootRangeIndex >= 0 && LootRangeIndex < LootSearch.RangeDays.Length ? LootSearch.RangeDays[LootRangeIndex] : 0;
        DateTime now = _clock();
        IReadOnlyList<string> terms = LootSearch.Terms(LootFilter?.Trim() ?? string.Empty);
        var mine = new HashSet<string>(Logs.Select(l => (l.CharacterName + "|" + l.ServerName).ToLowerInvariant()));
        List<CoinEntry> coin = _tallies.Coin()
            .Where(c => InServer(c.Server, c.Character, serverFilter) && LootSearch.InRange(c.Time, now, rangeDays))
            .Where(c => terms.Count == 0 || terms.All(t => c.Character.Contains(t, StringComparison.OrdinalIgnoreCase) || c.With.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        string Kind(CoinEntry c) => c.Source switch
        {
            CoinSource.Corpse => "Corpse loot",
            CoinSource.Split => "Split",
            _ => mine.Contains((c.With + "|" + c.Server).ToLowerInvariant()) ? "Between my characters" : "Trades with others",
        };

        static string Money(long copper) => copper > 0 ? LootLineParser.FormatCopper(copper) : "—";
        DateTime today = now.Date;
        CoinSourceRows = new[] { "Trades with others", "Between my characters", "Corpse loot", "Split" }
            .Select(kind =>
            {
                var of = coin.Where(c => Kind(c) == kind).ToList();
                var todays = of.Where(c => c.Time.Date == today).ToList();
                return new CoinSourceRow(kind,
                    Money(todays.Where(c => c.Copper > 0).Sum(c => c.Copper)), Money(-todays.Where(c => c.Copper < 0).Sum(c => c.Copper)),
                    Money(of.Where(c => c.Copper > 0).Sum(c => c.Copper)), Money(-of.Where(c => c.Copper < 0).Sum(c => c.Copper)));
            })
            .ToList();

        CoinTradeRows = coin.Where(c => c.Source == CoinSource.Trade)
            .OrderByDescending(c => c.Time)
            .Select(c => new CoinTradeRow(c.Time.ToString("MMM d HH:mm", CultureInfo.CurrentCulture), c.Character, c.With,
                c.Copper > 0 ? LootLineParser.FormatCopper(c.Copper) : string.Empty, c.Copper < 0 ? LootLineParser.FormatCopper(-c.Copper) : string.Empty))
            .ToList();
    }
}
