using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Discord;
using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>One row of the Raid Bosses window.</summary>
public sealed record RaidBossListRow(string Name, string Zone, string Expansion, string AddedBy, int Kills, bool CanRemove, bool Blocked = false);

/// <summary>An expansion in the Raid Bosses window's picker (0: all; -1: unknown).</summary>
public sealed record RaidBossExpansionChoice(int Expansion, string Text)
{
    public override string ToString() => Text;
}

// The Raid Bosses window: every raid boss the app knows (built in, added by hand, ticked, or marked by other players), by expansion,
// and adding one by zone and name. An added boss counts like a ticked one.
public sealed partial class MainViewModel
{
    private readonly Dictionary<string, string> _raidBossesAdded = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<RaidBossEntry> _raidBossCatalog = Array.Empty<RaidBossEntry>();
    private bool _raidBossListFilling;

    public ObservableCollection<RaidBossListRow> RaidBossListRows { get; } = new();
    public ObservableCollection<RaidBossExpansionChoice> RaidBossExpansionChoices { get; } = new();
    public ObservableCollection<string> RaidBossZoneChoices { get; } = new();

    [ObservableProperty]
    private RaidBossExpansionChoice? _selectedRaidBossExpansion;

    [ObservableProperty]
    private string _raidBossSearch = string.Empty;

    [ObservableProperty]
    private string? _raidBossAddZone;

    [ObservableProperty]
    private string _raidBossAddName = string.Empty;

    [ObservableProperty]
    private string _raidBossListStatus = string.Empty;

    /// <summary>Raised by the Raid Bosses... button; the main window opens (or brings forward) the Raid Bosses window.</summary>
    public event Action? ShowRaidBossesRequested;

    [RelayCommand]
    private void OpenRaidBosses()
    {
        RefreshRaidBossList(chooseExpansion: SelectedRaidBossExpansion is null);
        ShowRaidBossesRequested?.Invoke();
    }

    partial void OnSelectedRaidBossExpansionChanged(RaidBossExpansionChoice? value)
    {
        if (!_raidBossListFilling)
        {
            ShowRaidBossRows();
            FillRaidBossZones();
        }
    }

    partial void OnRaidBossSearchChanged(string value) => ShowRaidBossRows();

    partial void OnRaidBossAddNameChanged(string value) => AddRaidBossCommand.NotifyCanExecuteChanged();

    partial void OnRaidBossAddZoneChanged(string? value) => AddRaidBossCommand.NotifyCanExecuteChanged();

    private bool CanAddRaidBoss() => !string.IsNullOrWhiteSpace(RaidBossAddName) && !string.IsNullOrWhiteSpace(RaidBossAddZone);

    /// <summary>Adds the typed boss in the picked zone: it counts as a raid boss from now on, like a ticked one.</summary>
    [RelayCommand(CanExecute = nameof(CanAddRaidBoss))]
    private void AddRaidBoss()
    {
        string name = RaidBossAnnouncementParser.CleanName(RaidBossAddName.Trim());
        string zone = (RaidBossAddZone ?? string.Empty).Trim();
        if (name.Length == 0 || zone.Length == 0)
        {
            return;
        }

        if (_bossBlocks.IsBlocked(name, zone))
        {
            RaidBossAddName = string.Empty;
            RaidBossListStatus = $"{name} is not a raid boss.";
            return;
        }

        if (AlwaysRaidBoss(name, zone))
        {
            RaidBossAddName = string.Empty;
            RaidBossListStatus = ConquerorBosses.Contains(name) ? $"{name} is already built in." : $"{name} is always a raid boss.";
            return;
        }

        _raidBossesAdded[name] = zone;
        SetRaidBoss(name, true);
        RaidBossAddName = string.Empty;
        RefreshRaidBossList(chooseExpansion: false);
        RaidBossListStatus = $"Added {name} ({zone}).";
    }

    /// <summary>Takes a boss you added or ticked off the list (built-in bosses always stay).</summary>
    [RelayCommand]
    private void RemoveRaidBoss(RaidBossListRow? row)
    {
        if (row is null || !row.CanRemove)
        {
            return;
        }

        _raidBossesAdded.Remove(row.Name);
        SetRaidBoss(row.Name, false);
        RefreshRaidBossList(chooseExpansion: false);
        RaidBossListStatus = $"Removed {row.Name}.";
    }

    /// <summary>Builds the list again from the boss lists, your fights and the shared marks.</summary>
    private void RefreshRaidBossList(bool chooseExpansion)
    {
        List<string> ticked, unticked;
        lock (_raidBosses)
        {
            ticked = _raidBosses.ToList();
            unticked = _raidBossesUnticked.ToList();
        }

        var marks = _bossMarks.ToDictionary(m => m.Key, m => RaidBossMarks.Count(_bossMarks, m.Key, tickedHere: false), StringComparer.OrdinalIgnoreCase);
        (Dictionary<string, string> zones, Dictionary<string, int> kills, Dictionary<string, IReadOnlyDictionary<string, int>> killsByZone) =
            RaidBossFightFacts(_bossHistory.Fights());
        foreach ((string mob, (string zone, _)) in _bossZones)
        {
            zones.TryAdd(mob, zone);
        }

        _raidBossCatalog = RaidBossCatalog.Build(ticked, _raidBossesAdded, unticked, ReadsBossMarks ? marks : new Dictionary<string, int>(),
            RaidBossMarks.SharedAt, zones, kills, LevelingZones(), killsByZone,
            _bossBlocks.Locks.GroupBy(l => l.Mob, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Any(l => l.Zone.Length == 0) ? string.Empty : g.First().Zone, StringComparer.OrdinalIgnoreCase))
            .Where(e => !_bossBlocks.IsBlocked(e.Name, e.Zone)).ToList();

        int? keep = SelectedRaidBossExpansion?.Expansion;
        _raidBossListFilling = true;
        RaidBossExpansionChoices.Clear();
        RaidBossExpansionChoices.Add(new RaidBossExpansionChoice(0, $"All expansions ({_raidBossCatalog.Count})"));
        foreach (IGrouping<int, RaidBossEntry> group in _raidBossCatalog.GroupBy(e => e.Expansion).OrderBy(g => g.Key == 0 ? int.MaxValue : g.Key))
        {
            int key = group.Key == 0 ? -1 : group.Key;
            RaidBossExpansionChoices.Add(new RaidBossExpansionChoice(key, $"{(group.Key == 0 ? "Unknown" : ZoneDirectory.ExpansionName(group.Key))} ({group.Count()})"));
        }

        int wanted = chooseExpansion ? NewestOpenExpansion() : keep ?? 0;
        SelectedRaidBossExpansion = RaidBossExpansionChoices.FirstOrDefault(c => c.Expansion == wanted) ?? RaidBossExpansionChoices[0];
        _raidBossListFilling = false;
        ShowRaidBossRows();
        FillRaidBossZones();
    }

    /// <summary>The newest expansion open on your TLP servers today (0 when none is known).</summary>
    private int NewestOpenExpansion()
    {
        int today = 0;
        foreach (TlpServer server in Logs.Select(l => TlpServers.Find(l.ServerName)).OfType<TlpServer>().Distinct())
        {
            IReadOnlySet<int> open = server.OpenExpansions(TlpServers.Today(DateTime.UtcNow));
            if (open.Count > 0)
            {
                today = Math.Max(today, open.Max());
            }
        }

        return today;
    }

    /// <summary>
    /// Each boss's most-fought zone, how many times you killed it (a kill in several characters' logs counts once), and those kills
    /// by zone (an empty zone when the fight's zone is unknown).
    /// </summary>
    public static (Dictionary<string, string> Zones, Dictionary<string, int> Kills, Dictionary<string, IReadOnlyDictionary<string, int>> KillsByZone)
        RaidBossFightFacts(IEnumerable<BossFight> fights)
    {
        var zones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kills = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var killsByZone = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, BossFight> boss in fights.Where(f => f.Boss.Trim().Length > 0).GroupBy(f => f.Boss.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            string? zone = boss.Where(f => !string.IsNullOrWhiteSpace(f.Zone)).GroupBy(f => f.Zone!.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(z => z.Count()).ThenByDescending(z => z.Max(f => f.Start)).Select(z => z.Key).FirstOrDefault();
            if (zone is not null)
            {
                zones[boss.Key] = zone;
            }

            var killed = boss.Where(f => f.Killed)
                .GroupBy(f => f.Start.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture))
                .Select(k => (k.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.Zone))?.Zone ?? string.Empty).Trim())
                .ToList();
            if (killed.Count > 0)
            {
                kills[boss.Key] = killed.Count;
                killsByZone[boss.Key] = killed.GroupBy(z => z, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(z => z.Key, z => z.Count(), StringComparer.OrdinalIgnoreCase);
            }
        }

        return (zones, kills, killsByZone);
    }

    private void ShowRaidBossRows()
    {
        int expansion = SelectedRaidBossExpansion?.Expansion ?? 0;
        string search = RaidBossSearch.Trim();
        RaidBossListRows.Clear();
        foreach (RaidBossEntry e in _raidBossCatalog)
        {
            bool inExpansion = expansion == 0 || (expansion == -1 ? e.Expansion == 0 : e.Expansion == expansion);
            bool matches = search.Length == 0 || e.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                           || e.Zone.Contains(search, StringComparison.OrdinalIgnoreCase);
            if (inExpansion && matches)
            {
                RaidBossListRows.Add(new RaidBossListRow(e.Name, e.Zone, e.Expansion > 0 ? ZoneDirectory.ExpansionName(e.Expansion) : "Unknown",
                    RaidBossCatalog.SourceText(e), e.Kills, e.Source is RaidBossSource.Added or RaidBossSource.Ticked));
            }
        }

        int bosses = RaidBossListRows.Count;
        if (expansion == 0)
        {
            // Mobs the service says aren't raid bosses, greyed at the end: they can't be ticked or added.
            foreach (RaidBossBlock b in _bossBlocks.Blocks.Where(b => search.Length == 0 || b.Mob.Contains(search, StringComparison.OrdinalIgnoreCase)
                                                                      || b.Zone.Contains(search, StringComparison.OrdinalIgnoreCase)))
            {
                RaidBossListRows.Add(new RaidBossListRow(b.Mob, b.Zone.Length > 0 ? b.Zone : "All zones", string.Empty, "Not a raid boss", 0, false, true));
            }
        }

        RaidBossListStatus = bosses == 1 ? "1 raid boss." : $"{bosses} raid bosses.";
    }

    /// <summary>The zones to add a boss in: the picked expansion's zones (every zone for All), A to Z.</summary>
    private void FillRaidBossZones()
    {
        int expansion = SelectedRaidBossExpansion?.Expansion ?? 0;
        string? keep = RaidBossAddZone;
        ZoneDirectory zones = LevelingZones();
        List<string> names = zones.All
            .Where(z => expansion <= 0 || z.Expansion == expansion)
            .Select(z => z.Name.Trim()).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? n[4..] : n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        RaidBossZoneChoices.Clear();
        foreach (string name in names)
        {
            RaidBossZoneChoices.Add(name);
        }

        RaidBossAddZone = keep is not null && names.Contains(keep, StringComparer.OrdinalIgnoreCase) ? keep : null;
    }

    private bool _announcedBossesCleaned;

    /// <summary>
    /// Once (1.22.1): server kill messages no longer tick raid bosses, and the mobs they ticked before (chests, events) are taken off:
    /// every ticked mob that isn't built in, wasn't added by hand and that none of your fights was against.
    /// </summary>
    private void CleanAnnouncedRaidBosses()
    {
        if (_announcedBossesCleaned || !_startupLoadDone || _restoring || _reloadingAll || IsImporting || _pipeline.IsImporting)
        {
            return;
        }

        _announcedBossesCleaned = true;
        var fought = new HashSet<string>(_bossHistory.Fights().Select(f => f.Boss.Trim()), StringComparer.OrdinalIgnoreCase);
        fought.UnionWith(Encounters.Select(e => e.TargetName.Trim()));
        int removed;
        lock (_raidBosses)
        {
            removed = _raidBosses.RemoveWhere(m => !ConquerorBosses.Contains(m) && !_raidBossesAdded.ContainsKey(m) && !fought.Contains(m));
        }

        if (removed > 0)
        {
            _bossMarksChanged = true;
        }

        RequestSave();
    }

    private void RestoreRaidBossesAdded(Dictionary<string, string>? saved)
    {
        _raidBossesAdded.Clear();
        foreach ((string mob, string zone) in saved ?? new Dictionary<string, string>())
        {
            if (mob.Trim().Length > 0)
            {
                _raidBossesAdded[mob.Trim()] = zone.Trim();
            }
        }
    }

    private Dictionary<string, string> SavedRaidBossesAdded() => new(_raidBossesAdded, StringComparer.OrdinalIgnoreCase);
}
