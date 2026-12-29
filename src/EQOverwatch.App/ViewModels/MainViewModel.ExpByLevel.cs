using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.GameNotes;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.ResourceHunter;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>A zone to pick on Exp by Level; kills made while it was the hot zone are an entry of their own.</summary>
public sealed record ExpZoneChoice(string Zone, bool Hot)
{
    public string Label => Hot ? Zone + " (hot)" : Zone;
}

/// <summary>One amount of the table; <paramref name="Thin"/> when it rests on fewer than 5 kills.</summary>
public sealed record ExpCellView(string Text, bool Thin, string? Tip);

/// <summary>A character level's row.</summary>
public sealed record ExpLevelRowView(string Level, IReadOnlyList<ExpCellView> Cells);

/// <summary>A zone's experience modifier.</summary>
public sealed record ZoneModifierView(string Zone, string Zem, string WhileHot, int Matchups)
{
    public bool IsKnown => Zem != MainViewModel.ZemUnknown;

    public bool IsHotKnown => WhileHot != "—";
}

// Progress, Leveling, Exp by Level: experience per kill by your level and the mob's, zone by zone, and how the zones compare.
public sealed partial class MainViewModel
{
    public const string ZemUnknown = "Not known yet";
    public const string WithoutServerBonus = "Without";
    public const string WithServerBonus = "With";

    private static readonly TimeSpan ExpWorkEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ExpShareEvery = TimeSpan.FromHours(24);

    private readonly Dictionary<string, DateTime> _nextExpUpload = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ExpCell> _sharedExp = Array.Empty<ExpCell>();
    private IReadOnlyList<ExpCell> _expCells = Array.Empty<ExpCell>();
    private ZoneModifiers _expFit = ZoneModifiers.None;
    private DateTime _nextExpDownload = DateTime.MinValue;
    private DateTime _nextExpWork = DateTime.MinValue;
    private (long, int, int, int, bool, bool) _expWorked = (-1, 0, 0, 0, false, false);
    private bool _expBusy;
    private bool _expShowing;
    private bool _expZoneByHand;

    public ObservableCollection<string> ExpServers { get; } = new();

    public ObservableCollection<ExpZoneChoice> ExpZones { get; } = new();

    public IReadOnlyList<string> ExpBonusChoices { get; } = new[] { WithoutServerBonus, WithServerBonus };

    [ObservableProperty]
    private string? _selectedExpServer;

    [ObservableProperty]
    private ExpZoneChoice? _selectedExpZone;

    [ObservableProperty]
    private string _selectedExpBonus = WithoutServerBonus;

    /// <summary>One server is picked, so its bonus can be shown.</summary>
    [ObservableProperty]
    private bool _canShowExpBonus;

    /// <summary>The Adventurer's Perk multiplies your experience by 1.05: taken out of every number here.</summary>
    [ObservableProperty]
    private bool _hasAdventurersPerk;

    [ObservableProperty]
    private string _expTableTitle = "Full group exp per kill";

    [ObservableProperty]
    private string _expRateNote = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _expMobLevels = Array.Empty<string>();

    [ObservableProperty]
    private IReadOnlyList<ExpLevelRowView> _expLevelRows = Array.Empty<ExpLevelRowView>();

    [ObservableProperty]
    private IReadOnlyList<ZoneModifierView> _zoneModifierRows = Array.Empty<ZoneModifierView>();

    [ObservableProperty]
    private string _zoneModifierNote = string.Empty;

    /// <summary>The last time the numbers were worked out (for tests).</summary>
    public Task ExpByLevelTask { get; private set; } = Task.CompletedTask;

    partial void OnSelectedExpServerChanged(string? value)
    {
        if (!_expShowing && value is not null)
        {
            MarkServerPickedByHand("ExpByLevel"); // until then it follows the server you play on
        }

        ShowExpTable();
    }

    partial void OnSelectedExpZoneChanged(ExpZoneChoice? value)
    {
        if (!_expShowing)
        {
            _expZoneByHand = value is not null;
            ShowExpTable();
        }
    }

    partial void OnSelectedExpBonusChanged(string value) => ShowExpTable();

    partial void OnHasAdventurersPerkChanged(bool value)
    {
        if (!_restoring)
        {
            _nextExpWork = DateTime.MinValue;
            RequestSave();
        }
    }

    /// <summary>For tests: a download of everyone's experience by level.</summary>
    public void SetSharedExpLevels(IReadOnlyList<ExpCell> cells)
    {
        _sharedExp = cells;
        _nextExpWork = DateTime.MinValue;
    }

    /// <summary>Every tick, while the Leveling tab is open: works the numbers out again when there are new kills.</summary>
    private void RefreshExpByLevel(DateTime nowUtc)
    {
        if (_expBusy || nowUtc < _nextExpWork || SelectedMainTab != ProgressTab || SelectedProgressTab != LevelingProgressTab)
        {
            return;
        }

        _nextExpWork = nowUtc + ExpWorkEvery;
        ExpByLevelTask = WorkOutExpAsync();
    }

    /// <summary>Works out every amount and the zone modifiers in the background, then fills the tab.</summary>
    public async Task WorkOutExpAsync()
    {
        IReadOnlyList<HotZoneSighting> hot = AllHotSightings();
        IReadOnlyList<ExpCell> shared = UseSharedLeveling ? _sharedExp : Array.Empty<ExpCell>();
        bool perk = HasAdventurersPerk;
        List<DateOnly> updates = GameUpdateDays();
        var state = (_pipeline.MobExperience.DaysVersion, hot.Count, shared.Count, updates.Count, perk, UseSharedLeveling);
        if (state == _expWorked)
        {
            ShowExpTable(); // your character may have moved to another zone or server
            return;
        }

        _expBusy = true;
        try
        {
            (_expCells, _expFit) = await Task.Run(() =>
            {
                List<ExpCell> cells = OwnExpCells(_pipeline.MobExperience.DayKills(), hot, updates, perk).Concat(shared).ToList();
                return ((IReadOnlyList<ExpCell>)cells, ExpByLevel.Fit(cells));
            });
            _expWorked = state;
        }
        finally
        {
            _expBusy = false;
        }

        ShowExpTable();
    }

    private IReadOnlyList<HotZoneSighting> AllHotSightings()
    {
        var all = _hotZones.Servers().SelectMany(s => _hotZones.Sightings(s));
        return (UseSharedLeveling ? all.Concat(_sharedHotZones) : all).ToList();
    }

    private List<DateOnly> GameUpdateDays() =>
        _gameNotes?.Notes.Where(n => n.Kind == GameNoteKind.Patch).Select(n => TlpServers.Today(n.PostedUtc)).Distinct().ToList() ?? new List<DateOnly>();

    private IReadOnlyList<ExpCell> OwnExpCells(IReadOnlyList<DayKillRow> kills, IReadOnlyList<HotZoneSighting> hot, IReadOnlyList<DateOnly> updates, bool perk)
    {
        var days = new HotZoneDays(hot, updates);
        return ExpByLevel.Cells(kills, "you", perk, days.On, BonusExpDays());
    }

    /// <summary>Whether a zone gave bonus experience on a day (Resource Hunter servers).</summary>
    private Func<string, string, int, bool> BonusExpDays()
    {
        var known = new Dictionary<(string, string, int), bool>();
        return (server, zone, day) =>
        {
            if (TlpServers.Find(server) is not { ResourceHunter: true })
            {
                return false;
            }

            if (!known.TryGetValue((server, zone, day), out bool bonus))
            {
                known[(server, zone, day)] = bonus = _pipeline.ResourceHunter.BonusOnDay(server,
                    DateOnly.FromDayNumber(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), zone) == ResourceBonus.Experience;
            }

            return bonus;
        };
    }

    /// <summary>Fills the pickers, the table and the modifiers from the last numbers (UI thread).</summary>
    private void ShowExpTable()
    {
        if (_expShowing)
        {
            return;
        }

        _expShowing = true;
        try
        {
            FillExpPickers();
            string? server = SelectedExpServer is null or AllServers ? null : SelectedExpServer;
            CanShowExpBonus = server is not null;
            FillExpTable(server);
            FillZoneModifiers();
        }
        finally
        {
            _expShowing = false;
        }
    }

    private void FillExpPickers()
    {
        List<string> servers = _expCells.Select(c => c.Server).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Prepend(AllServers).ToList();
        if (!servers.SequenceEqual(ExpServers))
        {
            string? keep = SelectedExpServer;
            ExpServers.Clear();
            servers.ForEach(ExpServers.Add);
            SelectedExpServer = keep is not null && servers.Contains(keep) ? keep : null;
        }

        if (SelectedLevelingServer is { } played && !_serverPickedByHand.Contains("ExpByLevel"))
        {
            SelectedExpServer = servers.FirstOrDefault(s => s.Equals(played, StringComparison.OrdinalIgnoreCase)) ?? AllServers;
        }

        SelectedExpServer ??= AllServers;
        string? one = SelectedExpServer == AllServers ? null : SelectedExpServer;
        List<ExpCell> here = _expCells.Where(c => one is null || c.Server.Equals(one, StringComparison.OrdinalIgnoreCase)).ToList();
        List<ExpZoneChoice> zones = here.GroupBy(c => (Zone: c.Zone.ToLowerInvariant(), Hot: c.Heat == ZoneHeat.Hot)).Select(g => new ExpZoneChoice(g.First().Zone, g.Key.Hot))
            .OrderBy(z => z.Zone, StringComparer.OrdinalIgnoreCase).ThenBy(z => z.Hot).ToList();
        ExpZoneChoice? picked = SelectedExpZone;
        if (!zones.SequenceEqual(ExpZones))
        {
            ExpZones.Clear();
            zones.ForEach(ExpZones.Add);
        }

        if (picked is null || !_expZoneByHand || !zones.Contains(picked))
        {
            string? at = SelectedLevelingServer is { } on && LevelingCharacter(on) is { } character ? _pipeline.Zones.Get(character, on)?.Zone : null;
            picked = zones.LastOrDefault(z => z.Zone.Equals(at, StringComparison.OrdinalIgnoreCase))
                ?? here.GroupBy(c => (Zone: c.Zone.ToLowerInvariant(), Hot: c.Heat == ZoneHeat.Hot)).OrderByDescending(g => g.Sum(c => c.Kills))
                    .Select(g => new ExpZoneChoice(g.First().Zone, g.Key.Hot)).FirstOrDefault();
        }

        SelectedExpZone = picked;
    }

    private void FillExpTable(string? server)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (SelectedExpZone is not { } zone)
        {
            ExpTableTitle = "No kills with a known mob level yet";
            ExpMobLevels = Array.Empty<string>();
            ExpLevelRows = Array.Empty<ExpLevelRowView>();
            ExpRateNote = "/con a mob before you kill it.";
            return;
        }

        var table = ExpByLevel.Table(_expCells, _expFit, server, zone.Zone, zone.Hot);
        bool with = server is not null && SelectedExpBonus == WithServerBonus;
        double? rate = server is null ? null : ExpByLevel.RateOn(server, ExpByLevel.Day(DateTime.UtcNow));
        double times = with && rate is { } today ? today : 1;
        string name = ServerNames.Display(server);
        ExpRateNote = server is null ? "Shown at a 100% exp rate, exact mob levels only."
            : rate is null ? $"{name}'s exp rate isn't published, so this is what its kills really gave. Exact mob levels only."
            : with ? $"Shown at {name}'s {(rate.Value * 100).ToString("0", culture)}% exp rate, exact mob levels only."
            : "Shown at a 100% exp rate, exact mob levels only.";
        ExpTableTitle = $"Full group exp per kill in {zone.Label}";
        List<int> mobs = table.Keys.Select(k => k.MobLevel).Distinct().Order().ToList();
        List<string> columns = mobs.Select(m => m.ToString(culture)).ToList();
        if (!columns.SequenceEqual(ExpMobLevels))
        {
            ExpMobLevels = columns;
        }

        ExpLevelRows = table.Keys.Select(k => k.Level).Distinct().Order().Select(level => new ExpLevelRowView(level.ToString(culture), mobs.Select(mob =>
            table.TryGetValue((level, mob), out var cell)
                ? new ExpCellView(ExpPercent(cell.Average * times, culture), cell.Kills < ExpByLevel.KillsNeeded, cell.Kills == 1 ? "1 kill" : $"{cell.Kills.ToString("N0", culture)} kills")
                : new ExpCellView("—", true, null)).ToList())).ToList();
    }

    private static string ExpPercent(double value, CultureInfo culture) => value.ToString(value < 0.1 ? "0.000" : "0.00", culture) + "%";

    private void FillZoneModifiers()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        List<ZoneModifierView> rows = _expFit.Zones.GroupBy(z => z.Zone, StringComparer.OrdinalIgnoreCase).Where(g => g.Any(z => z.Matchups > 0)).Select(g =>
        {
            ZoneModifier? normal = g.FirstOrDefault(z => z.Heat == ZoneHeat.Normal), hot = g.FirstOrDefault(z => z.Heat == ZoneHeat.Hot);
            return new ZoneModifierView(g.Key, normal is { Known: true } ? normal.Value.ToString("0.00", culture) : ZemUnknown,
                hot is { Known: true } ? hot.Value.ToString("0.00", culture) : "—", g.Sum(z => z.Matchups));
        }).OrderByDescending(z => z.IsKnown || z.IsHotKnown).ThenBy(z => z.Zone, StringComparer.OrdinalIgnoreCase).ToList();
        if (!rows.SequenceEqual(ZoneModifierRows))
        {
            ZoneModifierRows = rows;
        }

        ZoneModifierNote = _expFit.HotBonus is { } bonus
            ? $"The hot zone bonus is about {((bonus - 1) * 100).ToString("0", culture)}%."
            : "While Hot includes the hot zone bonus.";
    }

    /// <summary>Shares your averages once a day (with shared leveling) and downloads everyone's.</summary>
    private async Task SyncExpLevelsAsync(ILevelingService service, DateTime nowUtc)
    {
        if (ShareMyLeveling && SharedUploadsOpen && AnonymousId.Length > 0 && AnonymousKey.Length > 0)
        {
            IReadOnlyList<HotZoneSighting> hot = AllHotSightings();
            List<DateOnly> updates = GameUpdateDays();
            bool perk = HasAdventurersPerk;
            foreach (var server in _pipeline.MobExperience.DayKills().GroupBy(k => k.Server).Where(g => Core.Drops.DropServers.CanShare(g.Key)))
            {
                if (nowUtc < _nextExpUpload.GetValueOrDefault(server.Key))
                {
                    continue;
                }

                _nextExpUpload[server.Key] = nowUtc + ExpShareEvery;
                List<DayKillRow> kills = server.ToList();
                IReadOnlyList<ExpCell> cells = await Task.Run(() => OwnExpCells(kills, hot, updates, perk));
                if (cells.Count > 0 && !await service.UploadExpLevelsAsync(server.Key, AnonymousId, AnonymousKey, cells))
                {
                    _nextExpUpload[server.Key] = nowUtc + TimeSpan.FromHours(4); // shared earlier today
                }
            }
        }

        if (UseSharedLeveling && nowUtc >= _nextExpDownload)
        {
            _nextExpDownload = nowUtc + ExpShareEvery;
            SetSharedExpLevels(await service.DownloadExpLevelsAsync(AnonymousId.Length > 0 ? AnonymousId : "none"));
        }
    }
}
