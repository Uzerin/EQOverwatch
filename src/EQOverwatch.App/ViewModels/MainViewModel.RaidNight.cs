using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Loot;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// Fight details (boss abilities, healing), recommended raid triggers, loot, attendance, and the cross-character item and scroll tools.

/// <summary>One boss spell of the selected fight.</summary>
public sealed record BossAbilityDisplayRow(string Spell, int Casts, string Every, string Times);

/// <summary>One healer of the selected fight.</summary>
public sealed record UptimeDisplayRow(string Spell, string Target, string Up, string Percent);

public sealed record HealingDisplayRow(int Rank, string Name, double Hps, long Total, long Effective, long Overheal, double OverhealPercent, int Casts, int MaxHeal)
{
    /// <summary>"296,818 (21.2%)": the overheal and its share of everything healed.</summary>
    public string OverhealText => Overheal.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " (" +
                                  OverhealPercent.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + "%)";
}

/// <summary>One death of the selected fight, with how far into the fight it happened.</summary>
public sealed record DeathDisplayRow(string When, string Name, string KilledBy, string KillingBlow = "");

/// <param name="Rate">The item's drop rate from that mob in the shared drop table ("12.5%"), or empty.</param>
public sealed record LootLineRow(string Time, string Item, string Looter, string Mob, string Roll, string Rate = "", int Count = 1);

public sealed record LootMobRow(string Mob, string Item, int Count, string Looters);

public sealed record LootSummaryRow(string Item, int Count, string Looters, string Mobs);

public sealed record LootCharacterRow(string Looter, string Item, int Count, string Mobs);

/// <summary>A line of the money views: who or what it is for, the splits behind it and the total.</summary>
public sealed record LootMoneyRow(string Name, string Detail, int Splits, string Total);

public sealed record AttendanceRaidRow(RaidAttendance Record, string When, string Server, int Members);

public sealed record RosterDisplayRow(int Group, string Name, int Level, string Class, string Role, string Rank = "");

public sealed record AttendanceTotalRow(string Name, string Class, int Present, int Raids, double Percent, string LastSeen);

public sealed record ScrollDisplayRow(string Server, string Spell, string HeldBy, string NeededBy);

public sealed record ShoppingDisplayRow(string Server, int Level, string Spell, string NeededBy);

/// <summary>A raid trigger offered by "Recommended triggers", with the numbers behind the suggestion.</summary>
public sealed partial class RecommendedTriggerViewModel : ObservableObject
{
    public RecommendedTriggerViewModel(RaidTriggerSuggestion suggestion)
    {
        Suggestion = suggestion;
    }

    public RaidTriggerSuggestion Suggestion { get; }
    public string SpellName => Suggestion.SpellName;
    public string Description =>
        $"{Suggestion.SpellName}: every {Suggestion.RecastSeconds}s · {Suggestion.Casts:N0} casts in {Suggestion.Fights:N0} fight{(Suggestion.Fights == 1 ? string.Empty : "s")} · {Source}";

    /// <summary>Where the suggestion comes from: your fights, other players' shared fights, or both.</summary>
    public string Source => (Suggestion.Yours, Suggestion.SharedBy) switch
    {
        (true, 0) => "you",
        (true, int n) => $"you + shared by {n}",
        (false, int n) => $"shared by {n}",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText))]
    private bool _isAdded;

    public string ButtonText => IsAdded ? "Added" : "Add";
}

public sealed partial class MainViewModel
{
    private static readonly TimeSpan AttendanceScanEvery = TimeSpan.FromSeconds(15);

    private readonly RaidRosterStore _raidRoster;
    private volatile bool _lootDirty = true;
    private DateTime _lastLootRebuild;
    private bool _toolsDirty = true;
    private DateTime _lastAttendanceScan;

    /// <summary>Called once from the constructor, after the stores exist.</summary>
    private void InitializeRaidNight()
    {
        _pipeline.Loot.Changed += () => _lootDirty = true;
        _characterData.Changed += () => _toolsDirty = true;
        _raidRoster.Changed += RebuildAttendance;
        _pipeline.Loot.ServerLookup = name => _serverByCharacter.TryGetValue(name, out string? server) ? server : string.Empty;
        InitializeArchive();
        ApplySyncMode(); // start the multi-PC sync chosen when the app was last closed
    }

    /// <summary>Called from <see cref="Refresh"/> (about four times a second): rebuilds only what changed.</summary>
    private void RefreshRaidNight()
    {
        RefreshSyncStatus();
        RefreshArchive();

        DateTime utc = DateTime.UtcNow;
        if (_lootDirty && !HoldTables && utc - _lastLootRebuild >= TableRefreshEvery)
        {
            _lastLootRebuild = utc;
            _lootDirty = false;
            RebuildLoot();
        }

        string primaryServer = LastLoginServer() ?? string.Empty;
        if (!primaryServer.Equals(_lastPrimaryServer, StringComparison.Ordinal))
        {
            _lastPrimaryServer = primaryServer;
            _toolsDirty = true;
        }

        if (_toolsDirty)
        {
            _toolsDirty = false;
            RebuildCharacterTools();
        }

        DateTime now = _clock();
        if (now - _lastAttendanceScan >= AttendanceScanEvery)
        {
            _lastAttendanceScan = now;
            _raidRoster.ScanAll(EqFolderPath);
        }
    }

    /// <summary>The main window's selected tab; remembered between runs.</summary>
    [ObservableProperty]
    private int _selectedMainTab;

    partial void OnSelectedMainTabChanged(int value)
    {
        OnPropertyChanged(nameof(ShowTablesHeld));
        ClearBadgeFor(value);
        if (value == GameUpdatesTab)
        {
            OnGameUpdatesShown();
        }
        else if (value == TriggersTab)
        {
            RefreshLogIntervalTip();
        }
        else if (_gameNotesNewSince is not null)
        {
            _gameNotesNewSince = null;
            RebuildGameNotes();
        }

        if (value == SettingsMainTab)
        {
            RefreshLogSizes();
            RefreshAppDataSize();
        }

        OnTabShown();

        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>The Triggers tab's selected sub-tab; remembered between runs.</summary>
    [ObservableProperty]
    private int _selectedTriggersTab;

    partial void OnSelectedTriggersTabChanged(int value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>The Loot tab's selected sub-tab; remembered between runs.</summary>
    [ObservableProperty]
    private int _selectedLootTab;

    partial void OnSelectedLootTabChanged(int value)
    {
        OnTabShown();
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>The Raid tab's selected sub-tab; remembered between runs.</summary>
    [ObservableProperty]
    private int _selectedRaidTab;

    partial void OnSelectedRaidTabChanged(int value)
    {
        if (value == GuildRaidTab)
        {
            RebuildGuildTab();
        }

        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>The Progress tab's selected sub-tab; remembered between runs.</summary>
    [ObservableProperty]
    private int _selectedProgressTab;

    partial void OnSelectedProgressTabChanged(int value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>The Logs tab's selected sub-tab; remembered between runs.</summary>
    [ObservableProperty]
    private int _selectedLogsTab;

    partial void OnSelectedLogsTabChanged(int value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>Restores the main tab and each group's sub-tab, moving a tab saved with an older arrangement to where it is now.</summary>
    private void RestoreTabs(AppSettings settings)
    {
        SelectedTriggersTab = Math.Clamp(settings.LastTriggersTab, 0, 3);
        SelectedLootTab = Math.Clamp(AppSettings.MigrateLootTab(settings.LastLootTab, settings.TabLayout), 0, 4);
        SelectedRaidTab = Math.Clamp(settings.LastRaidTab, 0, DkpRaidTab);
        SelectedProgressTab = Math.Clamp(settings.LastProgressTab, 0, PopFlagsProgressTab);
        SelectedLogsTab = Math.Clamp(settings.LastLogsTab, 0, 1);

        (int main, int sub) = AppSettings.MigrateTabIndex(settings.LastTabIndex, settings.TabLayout);
        SelectedMainTab = Math.Clamp(main, 0, MainTabCount - 1);
        if (sub >= 0)
        {
            switch (main)
            {
                case TriggersTab: SelectedTriggersTab = sub; break;
                case LootTab: SelectedLootTab = sub; break;
                case RaidTab: SelectedRaidTab = sub; break;
                case ProgressTab: SelectedProgressTab = sub; break;
                case LogsTab: SelectedLogsTab = sub; break;
            }
        }
    }

    // ───────────────────────── selected fight: boss abilities and healing ─────────────────────────

    [ObservableProperty]
    private IReadOnlyList<BossAbilityDisplayRow> _bossAbilityRows = Array.Empty<BossAbilityDisplayRow>();

    [ObservableProperty]
    private IReadOnlyList<HealingDisplayRow> _healingRows = Array.Empty<HealingDisplayRow>();

    [ObservableProperty]
    private IReadOnlyList<DeathDisplayRow> _deathRows = Array.Empty<DeathDisplayRow>();

    [ObservableProperty]
    private IReadOnlyList<UptimeDisplayRow> _uptimeRows = Array.Empty<UptimeDisplayRow>();

    [ObservableProperty]
    private string _uptimeSummary = string.Empty;

    [ObservableProperty]
    private string _bossAbilitySummary = string.Empty;

    [ObservableProperty]
    private string _healingSummary = string.Empty;

    private void UpdateEncounterDetails(EncounterSnapshot? encounter)
    {
        UpdateSpellCasts(encounter);
        UpdateProcs(encounter);
        if (encounter is null)
        {
            BossAbilityRows = Array.Empty<BossAbilityDisplayRow>();
            HealingRows = Array.Empty<HealingDisplayRow>();
            DeathRows = Array.Empty<DeathDisplayRow>();
            BossAbilitySummary = string.Empty;
            HealingSummary = string.Empty;
            UptimeRows = Array.Empty<UptimeDisplayRow>();
            UptimeSummary = string.Empty;
            return;
        }

        UptimeDisplayRow[] uptime = _pipeline.Uptime.Uptime(encounter)
            .Select(u => new UptimeDisplayRow(
                u.Spell, u.Target,
                $"{(int)u.Seconds / 60}:{(int)u.Seconds % 60:00}",
                u.Percent.ToString("0", CultureInfo.CurrentCulture) + "%"))
            .ToArray();
        if (!uptime.SequenceEqual(UptimeRows))
        {
            UptimeRows = uptime;
        }

        UptimeSummary = uptime.Length == 0
            ? "No tracked buff or debuff was seen during this fight. Uptime covers the spells on your Spells list and the songs your characters sing, from fights watched live."
            : $"How long each tracked spell was up during this {(int)encounter.DurationSeconds / 60}:{(int)encounter.DurationSeconds % 60:00} fight. A debuff on the mob counts from when it lands until it runs out.";

        BossAbilityDisplayRow[] abilities = BossAbilityTimeline.Build(encounter)
            .Select(a => new BossAbilityDisplayRow(a.Spell, a.Casts, a.EveryText, a.TimesText))
            .ToArray();
        if (!abilities.SequenceEqual(BossAbilityRows))
        {
            BossAbilityRows = abilities;
        }

        BossAbilitySummary = abilities.Length == 0
            ? $"No spells cast by {encounter.TargetName} were seen in this fight."
            : $"Spells {encounter.TargetName} cast, with the time since the fight began.";

        IReadOnlyList<HealingSnapshot> healers = encounter.HealingRows;
        HealingDisplayRow[] healing = healers
            .Select((h, i) => new HealingDisplayRow(i + 1, h.Name, h.Hps, h.Effective + h.Overheal, h.Effective, h.Overheal, h.OverhealPercent, h.Heals, h.MaxHeal))
            .ToArray();
        if (!healing.SequenceEqual(HealingRows))
        {
            HealingRows = healing;
        }

        DeathDisplayRow[] deaths = encounter.DeathRows
            .Select(d =>
            {
                double seconds = Math.Max(0.0, (d.Time - encounter.StartTime).TotalSeconds);
                string when = d.Time == default ? string.Empty : $"{(int)seconds / 60}:{(int)seconds % 60:00}";
                return new DeathDisplayRow(when, d.Name, d.KilledBy, string.IsNullOrEmpty(d.KillingBlow) ? "—" : d.KillingBlow);
            })
            .ToArray();
        if (!deaths.SequenceEqual(DeathRows))
        {
            DeathRows = deaths;
        }

        long total = healers.Sum(h => h.Effective);
        HealingSummary = healers.Count == 0
            ? "No heals were seen during this fight."
            : $"Healing during this fight: {total:N0} effective.";
    }

    // ───────────────────────── recommended raid triggers ─────────────────────────

    public ObservableCollection<RecommendedTriggerViewModel> RecommendedTriggers { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecommendationPanel))]
    private string _recommendedStatus = string.Empty;

    public bool HasRecommendationPanel => !string.IsNullOrEmpty(RecommendedStatus);

    /// <summary>Looks through the fights against the chosen boss for spells cast at a steady interval.</summary>
    [RelayCommand]
    private void SuggestRaidTriggers()
    {
        RecommendedTriggers.Clear();
        string mob = RaidMobName?.Trim() ?? string.Empty;
        if (mob.Length == 0)
        {
            RecommendedStatus = "Pick a boss in the Boss (mob) box first, then ask for recommendations.";
            return;
        }

        List<EncounterSnapshot> fights = _pipeline.LiveDps.Snapshot.All.Concat(_pipeline.HistoricalDps.Snapshot.All).ToList();
        int fightCount = fights.Count(f => f.TargetName.Equals(mob, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<RaidTriggerSuggestion> found = RaidTriggerSuggester.Suggest(mob, fights, ReadsBossMarks ? _sharedBossTimers : Array.Empty<SharedBossTimer>());
        foreach (RaidTriggerSuggestion suggestion in found)
        {
            RecommendedTriggers.Add(new RecommendedTriggerViewModel(suggestion));
        }

        int yours = found.Count(f => f.Yours);
        int sharedBy = found.Select(f => f.SharedBy).DefaultIfEmpty(0).Max();
        string where = (yours > 0, sharedBy > 0) switch
        {
            (true, true) => $"in your {fightCount} fight{(fightCount == 1 ? string.Empty : "s")} and fights shared by other players",
            (false, true) => "in fights shared by other players",
            _ => $"across {fightCount} fight{(fightCount == 1 ? string.Empty : "s")}",
        };
        RecommendedStatus = found.Count > 0
            ? $"{found.Count} spell{(found.Count == 1 ? string.Empty : "s")} of {mob} repeat at a steady interval {where}."
            : fightCount == 0
                ? $"No fights against {mob} are loaded, and nobody has shared its spells yet. Raise Historical Days to Load in Settings, or fight it first."
                : $"No spell of {mob} repeats at a steady interval in the {fightCount} loaded fight{(fightCount == 1 ? string.Empty : "s")} yet (it needs at least {RaidTriggerSuggester.MinimumGaps + 1} casts at about the same spacing).";
    }

    [RelayCommand]
    private void AddRecommendedTrigger(RecommendedTriggerViewModel? item)
    {
        if (item is null || item.IsAdded)
        {
            return;
        }

        if (AddRecommended(item.Suggestion))
        {
            item.IsAdded = true;
            RaidBuilderStatus = $"Added {item.SpellName} ({item.Suggestion.RecastSeconds}s) for {item.Suggestion.MobName}.";
        }
        else
        {
            item.IsAdded = true;
            RaidBuilderStatus = $"{item.SpellName} for {item.Suggestion.MobName} is already in the list.";
        }
    }

    [RelayCommand]
    private void AddAllRecommendedTriggers()
    {
        int added = 0;
        foreach (RecommendedTriggerViewModel item in RecommendedTriggers.Where(r => !r.IsAdded))
        {
            if (AddRecommended(item.Suggestion))
            {
                added++;
            }

            item.IsAdded = true;
        }

        RaidBuilderStatus = added == 0 ? "Nothing new to add." : $"Added {added} recommended raid trigger{(added == 1 ? string.Empty : "s")}.";
    }

    /// <summary>Adds the rule unless the same boss and spell are already listed. Returns whether it was added.</summary>
    private bool AddRecommended(RaidTriggerSuggestion suggestion)
    {
        bool exists = RaidRules.Any(r =>
            r.SpellName.Equals(suggestion.SpellName, StringComparison.OrdinalIgnoreCase)
            && r.MobText.Equals(suggestion.MobName, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            return false;
        }

        var rule = new RaidBossTimerRule
        {
            MobName = suggestion.MobName,
            SpellName = suggestion.SpellName,
            MatchText = suggestion.MatchText,
            RecastSeconds = suggestion.RecastSeconds,
            OverlayCategory = RaidCategory,
        };
        RaidRules.Add(CreateRaidRule(rule));
        OnRaidRulesChanged();
        return true;
    }

    // ───────────────────────── loot ─────────────────────────

    public IReadOnlyList<string> LootViews { get; } = new[] { "Line by line", "Grouped by mob", "Summary", "By character", "Money by mob", "Money by character", "Coin by source" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLootLinesView))]
    [NotifyPropertyChangedFor(nameof(IsLootMobView))]
    [NotifyPropertyChangedFor(nameof(IsLootSummaryView))]
    [NotifyPropertyChangedFor(nameof(IsLootCharacterView))]
    [NotifyPropertyChangedFor(nameof(IsMoneyMobView))]
    [NotifyPropertyChangedFor(nameof(IsMoneyCharacterView))]
    private int _lootViewIndex;

    public bool IsLootLinesView => LootViewIndex == 0;
    public bool IsLootMobView => LootViewIndex == 1;
    public bool IsLootSummaryView => LootViewIndex == 2;
    public bool IsLootCharacterView => LootViewIndex == 3;
    public bool IsMoneyMobView => LootViewIndex == 4;
    public bool IsMoneyCharacterView => LootViewIndex == 5;

    [ObservableProperty]
    private string _lootFilter = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<LootLineRow> _lootLineRows = Array.Empty<LootLineRow>();

    [ObservableProperty]
    private IReadOnlyList<LootMobRow> _lootMobRows = Array.Empty<LootMobRow>();

    [ObservableProperty]
    private IReadOnlyList<LootSummaryRow> _lootSummaryRows = Array.Empty<LootSummaryRow>();

    [ObservableProperty]
    private IReadOnlyList<LootCharacterRow> _lootCharacterRows = Array.Empty<LootCharacterRow>();

    [ObservableProperty]
    private IReadOnlyList<LootMoneyRow> _moneyMobRows = Array.Empty<LootMoneyRow>();

    [ObservableProperty]
    private IReadOnlyList<LootMoneyRow> _moneyCharacterRows = Array.Empty<LootMoneyRow>();

    [ObservableProperty]
    private string _lootStatus = "No loot seen yet. It is collected from every watched log that has triggers turned on.";

    partial void OnLootFilterChanged(string value) => RebuildLoot();

    /// <summary>How far back the loot list looks: all time, 7, 30 or 90 days.</summary>
    public IReadOnlyList<string> LootRanges { get; } = LootSearch.RangeNames;

    [ObservableProperty]
    private int _lootRangeIndex;

    partial void OnLootRangeIndexChanged(int value) => RebuildLoot();

    private void RebuildLoot()
    {
        string? serverFilter = ToolsServerFilter;
        int rangeDays = LootRangeIndex >= 0 && LootRangeIndex < LootSearch.RangeDays.Length ? LootSearch.RangeDays[LootRangeIndex] : 0;
        DateTime now = _clock();
        IReadOnlyList<LootEntry> all = _pipeline.Loot.Entries
            .Where(e => InServer(e.Server, e.Looter, serverFilter) && LootSearch.InRange(e.Time, now, rangeDays))
            .ToList();
        string filter = LootFilter?.Trim() ?? string.Empty;
        IReadOnlyList<string> terms = LootSearch.Terms(filter);
        List<LootEntry> entries = terms.Count == 0
            ? all.ToList()
            : all.Where(e => LootSearch.Matches(e, terms)).ToList();

        LootLineRows = entries
            .OrderByDescending(e => e.Time)
            .Select(e => new LootLineRow(
                e.Time.ToString("MMM d HH:mm:ss", CultureInfo.CurrentCulture), e.Item, e.Looter, e.Mob,
                e.Roll > 0 ? $"{e.RollType} {e.Roll}" : string.Empty,
                DropRate(e.Server.Length > 0 ? e.Server : LastPlayedLog()?.ServerName ?? string.Empty, e.Mob, e.Item),
                e.Quantity))
            .ToList();

        LootMobRows = entries
            .GroupBy(e => e.Mob, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Max(e => e.Time))
            .SelectMany(mob => mob
                .GroupBy(e => e.Item, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(item => new LootMobRow(mob.Key, item.Key, item.Sum(e => e.Quantity), DescribeLooters(item))))
            .ToList();

        LootSummaryRows = entries
            .GroupBy(e => e.Item, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LootSummaryRow(
                g.Key, g.Sum(e => e.Quantity), DescribeLooters(g),
                string.Join(", ", g.Select(e => e.Mob).Distinct(StringComparer.OrdinalIgnoreCase))))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Item, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LootCharacterRows = entries
            .GroupBy(e => e.Looter, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(who => who
                .GroupBy(e => e.Item, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(item => new LootCharacterRow(
                    who.Key, item.Key, item.Sum(e => e.Quantity),
                    string.Join(", ", item.Select(e => e.Mob).Distinct(StringComparer.OrdinalIgnoreCase)))))
            .ToList();

        IReadOnlyList<MoneyEntry> allMoney = _pipeline.Loot.Money
            .Where(m => InServer(m.Server, m.Character, serverFilter) && LootSearch.InRange(m.Time, now, rangeDays))
            .ToList();
        List<MoneyEntry> money = terms.Count == 0
            ? allMoney.ToList()
            : allMoney.Where(m => terms.All(t => m.Mob.Contains(t, StringComparison.OrdinalIgnoreCase)
                                                 || m.Character.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();

        MoneyMobRows = money
            .GroupBy(m => m.Mob, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Max(m => m.Time))
            .Select(g => new LootMoneyRow(
                g.Key,
                string.Join(", ", g.GroupBy(m => m.Character, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(c => $"{c.Key} {LootLineParser.FormatCopper(c.Sum(m => m.Copper))}")),
                g.Count(),
                LootLineParser.FormatCopper(g.Sum(m => m.Copper))))
            .ToList();

        MoneyCharacterRows = money
            .GroupBy(m => m.Character, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(m => m.Copper))
            .Select(g => new LootMoneyRow(
                g.Key,
                $"{g.Select(m => m.Mob).Distinct(StringComparer.OrdinalIgnoreCase).Count():N0} mob(s)",
                g.Count(),
                LootLineParser.FormatCopper(g.Sum(m => m.Copper))))
            .ToList();

        string moneyNote = allMoney.Count == 0
            ? string.Empty
            : $" Money received by your characters: {LootLineParser.FormatCopper(allMoney.Sum(m => m.Copper))} from {allMoney.Count:N0} split{(allMoney.Count == 1 ? string.Empty : "s")}.";
        LootStatus = all.Count == 0 && allMoney.Count == 0
            ? "No loot seen yet. It is collected from every watched log that has triggers turned on."
            : $"{entries.Count:N0} of {all.Count:N0} item{(all.Count == 1 ? string.Empty : "s")} looted.{moneyNote}" +
              (LootSearch.LastLootedLine(entries) is { Length: > 0 } lastLine && terms.Count > 0 ? " " + lastLine : string.Empty);
        RebuildCoin();
    }

    /// <summary>"Nasti, Warshield (2)": who looted the items, with a count when someone got more than one.</summary>
    private static string DescribeLooters(IEnumerable<LootEntry> entries) =>
        string.Join(", ", entries
            .GroupBy(e => e.Looter, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Sum(e => e.Quantity) is > 1 and int n ? $"{g.Key} ({n})" : g.Key));

    [RelayCommand]
    private async Task ScanLootLogAsync()
    {
        string? path = _dialogs.PickImportLogFile();
        if (path is null)
        {
            return;
        }

        await ScanLootAsync(path, from: null);
    }

    [RelayCommand]
    private async Task ScanLootFromPrimaryLogAsync()
    {
        IReadOnlyList<string> paths = ExistingLogPaths();
        if (paths.Count == 0)
        {
            LootStatus = "Add your characters' logs on the Characters tab first.";
            return;
        }

        // Loot seen in several logs is recorded once.
        DateTime? from = null; // every log from its first line
        int added = 0;
        foreach (string path in paths)
        {
            LootStatus = $"Reading loot from {Path.GetFileName(path)}…";
            try
            {
                added += await Task.Run(() => _pipeline.Loot.ScanLog(path, from));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LootStatus = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
                return;
            }
        }

        RebuildLoot();
        LootStatus = $"Added {added:N0} looted item{(added == 1 ? string.Empty : "s")} from {LogsText(paths.Count)}.";
    }

    private async Task ScanLootAsync(string path, DateTime? from)
    {
        LootStatus = $"Reading loot from {Path.GetFileName(path)}…";
        try
        {
            int added = await Task.Run(() => _pipeline.Loot.ScanLog(path, from));
            RebuildLoot();
            LootStatus = $"Added {added:N0} looted item{(added == 1 ? string.Empty : "s")} from {Path.GetFileName(path)}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LootStatus = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ClearLoot()
    {
        _pipeline.Loot.Clear();
        RebuildLoot();
    }

    /// <summary>Copies the loot in the view that is showing, as text for Discord.</summary>
    [RelayCommand]
    private void CopyLoot()
    {
        var sb = new StringBuilder();
        switch (LootViewIndex)
        {
            case 1:
                foreach (IGrouping<string, LootMobRow> mob in LootMobRows.GroupBy(r => r.Mob))
                {
                    sb.AppendLine(mob.Key);
                    foreach (LootMobRow row in mob)
                    {
                        sb.AppendLine($"  {(row.Count > 1 ? row.Count + "x " : string.Empty)}{row.Item} - {row.Looters}");
                    }
                }

                break;
            case 2:
                foreach (LootSummaryRow row in LootSummaryRows)
                {
                    sb.AppendLine($"{(row.Count > 1 ? row.Count + "x " : string.Empty)}{row.Item} - {row.Looters}");
                }

                break;
            case 3:
                foreach (IGrouping<string, LootCharacterRow> who in LootCharacterRows.GroupBy(r => r.Looter))
                {
                    sb.AppendLine(who.Key);
                    foreach (LootCharacterRow row in who)
                    {
                        sb.AppendLine($"  {(row.Count > 1 ? row.Count + "x " : string.Empty)}{row.Item}");
                    }
                }

                break;
            case 4:
                foreach (LootMoneyRow row in MoneyMobRows)
                {
                    sb.AppendLine($"{row.Name}: {row.Total} ({row.Detail})");
                }

                break;
            case 5:
                foreach (LootMoneyRow row in MoneyCharacterRows)
                {
                    sb.AppendLine($"{row.Name}: {row.Total} over {row.Splits} split{(row.Splits == 1 ? string.Empty : "s")}");
                }

                break;
            default:
                foreach (LootLineRow row in LootLineRows.Reverse())
                {
                    sb.AppendLine($"{row.Time}  {row.Looter} - {(row.Count > 1 ? row.Count + "x " : string.Empty)}{row.Item} ({row.Mob}){(row.Roll.Length > 0 ? ", " + row.Roll : string.Empty)}");
                }

                break;
        }

        CopyText(sb.ToString().TrimEnd(), "loot", LootViews[Math.Clamp(LootViewIndex, 0, LootViews.Count - 1)]);
    }

    private void CopyText(string text, string what, string detail)
    {
        if (text.Length == 0)
        {
            StatusMessage = $"There is no {what} to copy.";
            return;
        }

        try
        {
            _clipboard.SetText(text);
            StatusMessage = $"Copied the {what} ({detail.ToLowerInvariant()}).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"The clipboard could not be used: {ex.Message}";
        }
    }

    // ───────────────────────── attendance ─────────────────────────

    [ObservableProperty]
    private IReadOnlyList<AttendanceRaidRow> _attendanceRaids = Array.Empty<AttendanceRaidRow>();

    [ObservableProperty]
    private AttendanceRaidRow? _selectedAttendanceRaid;

    [ObservableProperty]
    private IReadOnlyList<RosterDisplayRow> _rosterRows = Array.Empty<RosterDisplayRow>();

    [ObservableProperty]
    private IReadOnlyList<AttendanceTotalRow> _attendanceTotals = Array.Empty<AttendanceTotalRow>();

    [ObservableProperty]
    private string _attendanceStatus = "No raid roster dumps read yet. In the game, open the Raid window and click Dump.";

    partial void OnSelectedAttendanceRaidChanged(AttendanceRaidRow? value) => RebuildRoster();

    public IReadOnlyList<string> AttendanceRanges { get; } = new[] { "All raids", "Last 30 days", "Last 60 days", "Last 90 days" };

    [ObservableProperty]
    private int _attendanceRangeIndex;

    partial void OnAttendanceRangeIndexChanged(int value)
    {
        RebuildAttendance();
        SaveUnlessRestoring();
    }

    private int AttendanceRangeDays => AttendanceRangeIndex switch { 1 => 30, 2 => 60, 3 => 90, _ => 0 };

    private void RebuildAttendance()
    {
        // Attendance is always one server's: the picked one, or with "All servers" the server of the newest raid dump.
        string? attendanceServer = ToolsServerFilter
            ?? _raidRoster.Records().OrderByDescending(r => r.Taken).Select(r => r.Server).FirstOrDefault(s => !string.IsNullOrEmpty(s));
        IReadOnlyList<RaidAttendance> records = _raidRoster.Records()
            .Where(r => attendanceServer is null || r.Server.Equals(attendanceServer, StringComparison.OrdinalIgnoreCase))
            .ToList();
        string serverName = attendanceServer is null ? string.Empty
            : (EQOverwatch.Core.Tlp.TlpServers.Find(attendanceServer)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(attendanceServer)) + ": ";
        AttendanceRaidRow? selected = SelectedAttendanceRaid;
        AttendanceRaids = records
            .Select(r => new AttendanceRaidRow(r, r.Taken.ToString("ddd MMM d yyyy, HH:mm", CultureInfo.CurrentCulture), r.Server, r.Members.Count))
            .ToList();
        SelectedAttendanceRaid = selected is null
            ? AttendanceRaids.FirstOrDefault()
            : AttendanceRaids.FirstOrDefault(r => r.Record.FileName == selected.Record.FileName) ?? AttendanceRaids.FirstOrDefault();

        int rangeDays = AttendanceRangeDays;
        IReadOnlyList<RaidAttendance> counted = rangeDays == 0
            ? records
            : records.Where(r => r.Taken >= _clock().AddDays(-rangeDays)).ToList();
        AttendanceTotals = RaidRosterStore.Totals(counted)
            .Select(t => new AttendanceTotalRow(t.Name, t.Class, t.Present, t.Raids, t.Percent, t.LastSeen.ToString("MMM d", CultureInfo.CurrentCulture)))
            .ToList();

        AttendanceStatus = records.Count == 0
            ? "No raid roster dumps read yet. In the game, open the Raid window and click Dump."
            : rangeDays == 0
                ? $"{serverName}{records.Count} raid{(records.Count == 1 ? string.Empty : "s")} recorded."
                : $"{serverName}{records.Count} raid{(records.Count == 1 ? string.Empty : "s")} recorded; the totals count {counted.Count} in the last {rangeDays} days.";
        RebuildRoster();
    }

    private void RebuildRoster()
    {
        RosterRows = SelectedAttendanceRaid is null
            ? Array.Empty<RosterDisplayRow>()
            : SelectedAttendanceRaid.Record.Members
                .OrderBy(m => m.Group == 0 ? int.MaxValue : m.Group)
                .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new RosterDisplayRow(m.Group, m.Name, m.Level, m.Class, m.Role, GuildRankOf(SelectedAttendanceRaid.Record.Server, m.Name)))
                .ToList();
        RebuildRaidViews(SelectedAttendanceRaid?.Record, RosterRows);
        RebuildIdleFights();
    }

    [RelayCommand]
    private void RefreshAttendance()
    {
        _guilds.Clear(); // a new guild dump may have been written
        int added = _raidRoster.ScanAll(EqFolderPath);
        RebuildAttendance();
        if (string.IsNullOrWhiteSpace(EqFolderPath))
        {
            AttendanceStatus = "Set your EverQuest folder first (Settings tab). The raid dump files are saved there.";
        }
        else if (added > 0)
        {
            AttendanceStatus = $"Read {added} new raid roster dump{(added == 1 ? string.Empty : "s")}.";
        }
    }

    /// <summary>Copies the selected raid as text for Discord: the date, the head count and each group's members.</summary>
    [RelayCommand]
    private void CopyAttendance()
    {
        if (SelectedAttendanceRaid is not { } raid)
        {
            StatusMessage = "Select a raid first.";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Raid {raid.When} ({raid.Server}): {raid.Members} present");
        foreach (IGrouping<int, RosterDisplayRow> group in RosterRows.GroupBy(r => r.Group))
        {
            sb.Append(group.Key == 0 ? "No group" : $"Group {group.Key}").Append(": ")
              .AppendLine(string.Join(", ", group.Select(r => r.Class.Length > 0 ? $"{r.Name} ({r.Class})" : r.Name)));
        }

        CopyText(sb.ToString().TrimEnd(), "raid roster", raid.When);
    }

    /// <summary>Copies the attendance totals as tab-separated lines that paste straight into a spreadsheet or Discord.</summary>
    [RelayCommand]
    private void CopyAttendanceTotals()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Name\tClass\tRaids attended\tRaids\tPercent\tLast seen");
        foreach (AttendanceTotalRow t in AttendanceTotals)
        {
            sb.AppendLine($"{t.Name}\t{t.Class}\t{t.Present}\t{t.Raids}\t{t.Percent:0}%\t{t.LastSeen}");
        }

        CopyText(sb.ToString().TrimEnd(), "attendance totals", AttendanceRanges[Math.Clamp(AttendanceRangeIndex, 0, AttendanceRanges.Count - 1)]);
    }

    [RelayCommand]
    private void DeleteAttendance()
    {
        if (SelectedAttendanceRaid is not { } raid)
        {
            return;
        }

        _raidRoster.Remove(raid.Record);
        RebuildAttendance();
    }

    // ───────────────────────── items and scrolls across characters ─────────────────────────

    [ObservableProperty]
    private string _itemSearchText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<ItemHit> _itemHits = Array.Empty<ItemHit>();

    [ObservableProperty]
    private string _itemSearchStatus = "Type part of an item name to find it on every character and in the shared bank.";

    [ObservableProperty]
    private IReadOnlyList<ScrollDisplayRow> _scrollRows = Array.Empty<ScrollDisplayRow>();

    [ObservableProperty]
    private IReadOnlyList<ShoppingDisplayRow> _shoppingRows = Array.Empty<ShoppingDisplayRow>();

    [ObservableProperty]
    private string _scrollPlanStatus = string.Empty;

    partial void OnItemSearchTextChanged(string value) => RebuildItemSearch();

    public const string AllServers = "All servers";

    [ObservableProperty]
    private IReadOnlyList<string> _toolsServers = new[] { AllServers };

    [ObservableProperty]
    private string? _selectedToolsServer = AllServers;

    private bool _toolsServerPickedByUser;
    private bool _settingToolsServer;
    private string _lastPrimaryServer = string.Empty;

    partial void OnSelectedToolsServerChanged(string? value)
    {
        if (_settingToolsServer || value is null)
        {
            return;
        }

        _toolsServerPickedByUser = true;
        ApplyServerFilter();
    }

    /// <summary>Re-filters every tab that shows character, inventory, loot or raid data after the Server box changed.</summary>
    private void ApplyServerFilter()
    {
        RebuildSortedCharacters();
        RebuildAttendance();
        RebuildLoot();
        RebuildCharacterTools();
        _bossHistoryDirty = true; // Mob History shows the chosen server's fights
        RefilterEncounters();
        RebuildGuildTab();
        RebuildMobExperience(levelsToo: true); // Experience by mob lists the chosen server's characters
        RebuildCharacterLists();
    }

    /// <summary>
    /// True when a record belongs under the chosen server. Records saved before servers were recorded take their character's server;
    /// when even that is unknown they show under every server rather than vanish.
    /// </summary>
    private bool InServer(string server, string character, string? serverFilter)
    {
        if (serverFilter is null)
        {
            return true;
        }

        if (server.Length == 0 && !_serverByCharacter.TryGetValue(character, out server!))
        {
            return true;
        }

        return server.Length == 0 || server.Equals(serverFilter, StringComparison.OrdinalIgnoreCase);
    }

    private string? ToolsServerFilter =>
        string.IsNullOrEmpty(SelectedToolsServer) || SelectedToolsServer == AllServers ? null : SelectedToolsServer;

    /// <summary>Keeps the server list current and, until you pick one yourself, follows the server of the character that logged in last.</summary>
    private bool SyncToolsServers(IReadOnlyList<CharacterData> characters, IReadOnlyList<SharedBankData> banks)
    {
        bool selectionChanged = false;
        string[] servers = characters.Select(c => c.Server)
            .Concat(banks.Select(b => b.Server))
            .Concat(Logs.Select(l => l.ServerName))
            .Concat(_raidRoster.Records().Select(r => r.Server))
            .Concat(_pipeline.Loot.Entries.Select(e => e.Server))
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .Prepend(AllServers)
            .ToArray();

        _settingToolsServer = true;
        try
        {
            if (!servers.SequenceEqual(ToolsServers))
            {
                ToolsServers = servers;
            }

            string primaryServer = LastLoginServer() ?? string.Empty;
            string? wanted = SelectedToolsServer;
            if (!_toolsServerPickedByUser)
            {
                wanted = servers.FirstOrDefault(s => s.Equals(primaryServer, StringComparison.OrdinalIgnoreCase)) ?? AllServers;
            }
            else if (wanted is null || !servers.Contains(wanted, StringComparer.OrdinalIgnoreCase))
            {
                wanted = AllServers;
            }

            if (!string.Equals(SelectedToolsServer, wanted, StringComparison.Ordinal))
            {
                SelectedToolsServer = wanted;
                selectionChanged = true;
            }
        }
        finally
        {
            _settingToolsServer = false;
        }

        return selectionChanged;
    }

    private void RebuildItemSearch()
    {
        string text = ItemSearchText?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            ItemHits = Array.Empty<ItemHit>();
            ItemSearchStatus = "Type part of an item name to find it on every character and in the shared bank.";
            return;
        }

        string? serverFilter = ToolsServerFilter;
        ItemHits = CharacterPlanner.FindItems(_characterData.All(), _characterData.SharedBanks(), text, serverFilter);
        ItemSearchStatus = ItemHits.Count == 0
            ? $"No item matching \"{text}\" {(serverFilter is null ? "in the inventory files read so far" : "on " + serverFilter)}."
            : ItemTotalText(ItemHits);
    }

    private void RebuildCharacterTools()
    {
        IReadOnlyList<CharacterData> characters = _characterData.All();
        IReadOnlyList<SharedBankData> banks = _characterData.SharedBanks();
        if (SyncToolsServers(characters, banks))
        {
            // The Server box moved on its own (you played a character on another server): the other tabs follow it.
            RebuildSortedCharacters();
            RebuildAttendance();
            _lootDirty = true;
            _bossHistoryDirty = true;
            RefilterEncounters();
            RebuildCharacterLists();
        }

        RebuildItemSearch();

        string? serverFilter = ToolsServerFilter;
        var scrolls = new List<ScrollDisplayRow>();
        var shopping = new List<ShoppingDisplayRow>();
        foreach (string server in characters.Select(c => c.Server).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            if (serverFilter is not null && !server.Equals(serverFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            (IReadOnlyList<ScrollPlanRow> carried, IReadOnlyList<ShoppingRow> missing) = CharacterPlanner.Plan(characters, banks, server);
            scrolls.AddRange(carried.Select(s => new ScrollDisplayRow(server, s.Spell, s.HeldBy, s.NeededBy)));
            shopping.AddRange(missing.Select(s => new ShoppingDisplayRow(server, s.Level, s.Spell, s.NeededBy)));
        }

        ScrollRows = scrolls;
        ShoppingRows = shopping;
        ScrollPlanStatus = characters.Count(c => c.Has(OutputFileKind.MissingSpells)) == 0
            ? "No missing-spells files read yet. In the game, type /outputfile missingspells on each character."
            : $"{scrolls.Count} scroll{(scrolls.Count == 1 ? string.Empty : "s")} you carry that another character needs; " +
              $"{shopping.Count} missing spell{(shopping.Count == 1 ? string.Empty : "s")} nobody has a scroll for.";
    }

    /// <summary>Copies one in-game command so it can be pasted into the game's chat.</summary>
    [RelayCommand]
    private void CopyGameCommand(string? command) => CopyText(command ?? string.Empty, "game command", command ?? string.Empty);

    [RelayCommand]
    private void CopyAllGameCommands() =>
        CopyText(string.Join(Environment.NewLine, GameCommands), "game commands", "the three /outputfile commands");

    private static readonly string[] GameCommands =
    {
        "/outputfile inventory",
        "/outputfile spellbook",
        "/outputfile missingspells",
    };

    [RelayCommand]
    private void RefreshCharacterTools()
    {
        _characterData.ScanAll(EqFolderPath);
        RefreshCharacterInfo();
        RebuildCharacterTools();
    }
}
