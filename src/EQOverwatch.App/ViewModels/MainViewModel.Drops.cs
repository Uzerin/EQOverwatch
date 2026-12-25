using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.App.Presentation;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.App.ViewModels;

/// <summary>One row of the drop table: a mob (or item) heading, or an item (or mob) under it.</summary>
public sealed record DropRowView(string Name, string Zone, string Kills, string Drops, string Rate, double RateBar, bool IsHeading, string? StatsItem,
    string Buy = "", string Sell = "", string? BuyTip = null, string AverageCoin = "", string? CoinTip = null)
{
    /// <summary>The rate on normal servers, shown next to a special loot server's own rate; "–" when no normal server has seen it.</summary>
    public string NormalRate { get; init; } = string.Empty;

    public double NormalRateSort { get; init; }

    /// <summary>Known from other servers, not seen on this one yet (shown in grey).</summary>
    public bool IsUnseen { get; init; }
}

/// <summary>An imported drops file in the sharing view.</summary>
public sealed record DropSourceView(string Tag, string Server, string Text);

// The Drop table tab: which mobs drop which items and how often, per server, from the logs and from imported drops files.
public sealed partial class MainViewModel
{
    public const string AllDropZones = "All zones";
    private static readonly TimeSpan DropsFlushEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DropsRebuildEvery = TimeSpan.FromSeconds(3);

    private long _dropsVersionShown = -1;
    private DateTime _lastDropsFlush;
    private DateTime _lastDropsRebuild;
    private bool _dropsScanning;
    private bool _rebuildingDrops;
    private IReadOnlyList<DropMobRow> _dropTable = Array.Empty<DropMobRow>();

    public ObservableCollection<string> DropServers { get; } = new();

    /// <summary>Every server with drops, one by one, for exporting a drops file.</summary>
    public ObservableCollection<string> DropExportServers { get; } = new();

    public ObservableCollection<string> DropZones { get; } = new() { AllDropZones };

    public ObservableCollection<DropSourceView> DropImports { get; } = new();

    [ObservableProperty]
    private string? _selectedDropServer;

    [ObservableProperty]
    private string _selectedDropZone = AllDropZones;

    [ObservableProperty]
    private string _dropSearch = string.Empty;

    /// <summary>The server shown has special loot: its own rate is shown next to the normal one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DropRateHeader))]
    private bool _showNormalRate;

    public string DropRateHeader => ShowNormalRate ? "Rate Here" : "Rate";

    /// <summary>0 By mob, 1 By item, 2 Sharing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDropTableView), nameof(IsDropSharingView), nameof(DropFirstColumn), nameof(DropSecondColumn))]
    private int _dropView;

    /// <summary>The list on the left: mobs (By Mob) or items (By Item), alphabetical.</summary>
    [ObservableProperty]
    private IReadOnlyList<DropRowView> _dropRows = Array.Empty<DropRowView>();

    /// <summary>The mob or item picked on the left.</summary>
    [ObservableProperty]
    private DropRowView? _selectedDropRow;

    /// <summary>The table on the right: the picked mob's items, or the mobs that drop the picked item, highest drop rate first.</summary>
    [ObservableProperty]
    private IReadOnlyList<DropRowView> _dropDetailRows = Array.Empty<DropRowView>();

    /// <summary>Makes the right-hand rows of a mob or item when it is picked (making all of them on every rebuild took too long).</summary>
    private Dictionary<DropRowView, Func<IReadOnlyList<DropRowView>>> _dropDetails = new();

    [ObservableProperty]
    private string _dropStatus = "Fills in from your logs: kills, and items looted from corpses. Each kill or drop counts once, however many of your logs saw it.";

    [ObservableProperty]
    private string _dropShareStatus = string.Empty;

    [ObservableProperty]
    private string _dropTag = string.Empty;

    [ObservableProperty]
    private string _dropExportServer = string.Empty;

    public bool IsDropTableView => DropView != 2;

    public bool IsDropSharingView => DropView == 2;

    public bool IsDropsByMob
    {
        get => DropView == 0;
        set
        {
            if (value)
            {
                DropView = 0;
            }
        }
    }

    public bool IsDropsByItem
    {
        get => DropView == 1;
        set
        {
            if (value)
            {
                DropView = 1;
            }
        }
    }

    public bool IsDropsSharing
    {
        get => DropView == 2;
        set
        {
            if (value)
            {
                DropView = 2;
            }
        }
    }

    public string DropFirstColumn => DropView == 1 ? "Item" : "Mob";

    /// <summary>The heading over the right-hand table: "Drops from orc pawn (Crushbone)" or "Mobs that drop Torch".</summary>
    public string DropDetailTitle => SelectedDropRow is not { } row ? string.Empty
        : DropView == 1 ? $"Mobs that drop {row.Name}" : $"Drops from {row.Name}" + (row.Zone.Length > 0 ? $" ({row.Zone})" : string.Empty);

    partial void OnSelectedDropRowChanged(DropRowView? value)
    {
        DropDetailRows = value is not null && _dropDetails.TryGetValue(value, out Func<IReadOnlyList<DropRowView>>? rows) ? rows() : Array.Empty<DropRowView>();
        OnPropertyChanged(nameof(DropDetailTitle));
    }

    public string DropSecondColumn => "Zone";

    partial void OnDropViewChanged(int value)
    {
        OnPropertyChanged(nameof(IsDropsByMob));
        OnPropertyChanged(nameof(IsDropsByItem));
        OnPropertyChanged(nameof(IsDropsSharing));
        if (value == 2)
        {
            RefreshDropImports();
        }
        else
        {
            RebuildDropRows();
        }
    }

    partial void OnSelectedDropServerChanged(string? value) => RebuildDrops(tableToo: true);

    partial void OnSelectedDropZoneChanged(string value) => RebuildDropRows();


    partial void OnDropSearchChanged(string value) => RebuildDropRows();

    partial void OnDropTagChanged(string value)
    {
        if (value != _pipeline.Drops.Tag)
        {
            DropShareStatus = _pipeline.Drops.SetTag(value)
                ? $"Your drops files will carry the name {value.Trim()}."
                : "A tag is 1 to 24 letters, digits, spaces, - or _.";
        }
    }

    /// <summary>Loads the saved table and reads the history of any watched log not read before.</summary>
    private void InitializeDrops()
    {
        if (_dataDirectory is not null)
        {
            _pipeline.Drops.SetStoragePath(Path.Combine(_dataDirectory, "drops.json"));
        }

        DropTag = _pipeline.Drops.Tag;
        if (_dataDirectory is not null)
        {
            List<(string, string, string)> unread = WatchedLogsForDrops().Where(l => !_pipeline.Drops.IsScanned(l.Character, l.Server)).ToList();
            List<(string, string, string)> archives = UnreadArchives();
            if (unread.Count + archives.Count > 0)
            {
                _ = ScanDropsAsync(unread, archives);
            }
        }

        RebuildDrops(tableToo: true);
        _ = RereadLootOnceAsync();
    }

    /// <summary>
    /// Once (1.0.87): reads the last 7 days of loot from the logs again, so loot filed under the wrong server or kept twice is put right.
    /// </summary>
    private async Task RereadLootOnceAsync()
    {
        if (_dataDirectory is null)
        {
            return;
        }

        string marker = Path.Combine(_dataDirectory, "loot.reread-1.0.87");
        IReadOnlyList<string> paths = ExistingLogPaths();
        if (File.Exists(marker) || paths.Count == 0)
        {
            return;
        }

        try
        {
            int changed = await Task.Run(() => _pipeline.Loot.Repair(paths, DateTime.Now.AddDays(-7)));
            File.WriteAllText(marker, changed.ToString(CultureInfo.InvariantCulture));
            _lootDirty = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // tried again next start
        }
    }

    private List<(string Path, string Character, string Server)> WatchedLogsForDrops()
    {
        var logs = new List<(string, string, string)>();
        foreach (WatchedLogConfig log in Logs)
        {
            if (LogFileName.TryParse(log.FilePath, out string character, out string server))
            {
                logs.Add((log.FilePath, character, server));
            }
        }

        return logs;
    }

    /// <summary>Reads every watched log from the start again.</summary>
    [RelayCommand]
    private Task ScanDrops() => ScanDropsAsync(WatchedLogsForDrops(), UnreadArchives());

    /// <summary>Archived logs (the Archive folder next to the watched logs) not read for drops yet: each is read once.</summary>
    private List<(string Path, string Character, string Server)> UnreadArchives()
    {
        IEnumerable<string> folders = Logs.Select(l => Path.GetDirectoryName(l.FilePath)).OfType<string>();
        return ArchiveLogs.Find(folders).Where(a => !_pipeline.Drops.IsScannedKey(DropStore.ArchiveKey(a.Path))).ToList();
    }

    private async Task ScanDropsAsync(List<(string Path, string Character, string Server)> logs,
        List<(string Path, string Character, string Server)>? archives = null, DateTime? since = null)
    {
        archives ??= new List<(string, string, string)>();
        if (_dropsScanning || logs.Count + archives.Count == 0)
        {
            return;
        }

        _dropsScanning = true;
        object? job = null;
        if (!_reloadingAll)
        {
            job = StartReadJob("Reading logs for drops", logs.Select(l => l.Path).Concat(archives.Select(a => a.Path)).ToList());
        }

        try
        {
            int done = 0, total = logs.Count + archives.Count;
            foreach ((string path, string character, string server) in logs)
            {
                ReadJobAt(done, path);
                DropStatus = $"Reading the log history of {character} for drops ({done + 1} of {total})…";
                await HistoryThrottle.Run(() => _pipeline.Drops.ScanLog(path, character, server, DropStore.LogKeyFor(character, server), since));
                LoadStep(path);
                done++;
            }

            foreach ((string path, string character, string server) in archives)
            {
                ReadJobAt(done, path);
                DropStatus = $"Reading archived log {Path.GetFileName(path)} for drops ({done + 1} of {total})…";
                await HistoryThrottle.Run(() => _pipeline.Drops.ScanLog(path, character, server, DropStore.ArchiveKey(path), since));
                LoadStep(path);
                done++;
            }

            DropStatus = $"Read the drops in {done} log{(done == 1 ? string.Empty : "s")}" +
                         (archives.Count > 0 ? $" ({archives.Count} archived)" : string.Empty) +
                         ". Each kill or drop counts once, however many logs saw it.";
        }
        finally
        {
            _dropsScanning = false;
            EndReadJob(job);
        }

        if (!HoldTables)
        {
            RebuildDrops(tableToo: true); // during the history load the table catches up once it is complete
        }
    }

    private void RefreshDrops(DateTime nowUtc)
    {
        _pipeline.Drops.ResolveExpired(nowUtc);
        if (nowUtc - _lastDropsFlush >= DropsFlushEvery)
        {
            _lastDropsFlush = nowUtc;
            _ = Task.Run(_pipeline.Drops.Flush);
        }

        RefreshSharedDrops(nowUtc);
        RefreshDuplicateLogs(nowUtc);
        CheckForNewCharacters(nowUtc);
        PruneOldFights(nowUtc);
        RefreshFightHistory(nowUtc);
        UpdateHistoryLoad(nowUtc);
        if (!HoldTables && _pipeline.Drops.Version != _dropsVersionShown && nowUtc - _lastDropsRebuild >= DropsRebuildEvery)
        {
            RebuildDrops(tableToo: true);
        }
    }

    /// <summary>Rebuilds the server list, the table and its rows. A selection change made here never starts another rebuild.</summary>
    private void RebuildDrops(bool tableToo)
    {
        if (_rebuildingDrops)
        {
            return;
        }

        _rebuildingDrops = true;
        try
        {
            DropStore store = _pipeline.Drops;
            _dropsVersionShown = store.Version;
            _lastDropsRebuild = DateTime.UtcNow;

            List<string> all = store.Servers().ToList();
            List<string> servers = DropServerList(all);
            string? keep = SelectedDropServer is { } kept ? DropServerKey(kept) : null;
            ObservableSync.SyncValues(DropServers, servers);
            ObservableSync.SyncValues(DropExportServers, all);
            string? primaryServer = LastLoginServer() is { } played ? DropServerKey(played) : null;
            string? server = keep is not null && servers.Contains(keep, StringComparer.OrdinalIgnoreCase) ? servers.First(s => s.Equals(keep, StringComparison.OrdinalIgnoreCase))
                : servers.FirstOrDefault(s => string.Equals(s, primaryServer, StringComparison.OrdinalIgnoreCase)) ?? servers.FirstOrDefault();
            if (server != SelectedDropServer)
            {
                SelectedDropServer = server; // the guard stops this from rebuilding again
            }

            if (string.IsNullOrEmpty(DropExportServer) || !all.Contains(DropExportServer, StringComparer.OrdinalIgnoreCase))
            {
                DropExportServer = all.FirstOrDefault(s => string.Equals(s, LastPlayedLog()?.ServerName, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault() ?? string.Empty;
            }

            if (tableToo)
            {
                IReadOnlyList<string> pool = server is null || SelectedDropScope != DropScope.Everyone ? Array.Empty<string>() : PoolFor(server);
                _dropTable = server is null ? Array.Empty<DropMobRow>() : DropTableFor(server);
                ShowNormalRate = server is not null && HasOwnRates(server) && SelectedDropScope == DropScope.Everyone && PoolNormalLootDrops;
                DropPoolText = PoolText(server, pool);
                List<string> zones = new[] { AllDropZones }
                    .Concat(_dropTable.Select(r => r.Zone).Where(z => z.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(z => z, StringComparer.OrdinalIgnoreCase))
                    .ToList();
                string keepZone = SelectedDropZone;
                ObservableSync.SyncValues(DropZones, zones);
                string zone = zones.Contains(keepZone) ? keepZone : AllDropZones;
                if (zone != SelectedDropZone)
                {
                    SelectedDropZone = zone;
                }
            }

            RebuildDropRowsNow();
        }
        finally
        {
            _rebuildingDrops = false;
        }
    }

    private void RebuildDropRows()
    {
        if (_rebuildingDrops)
        {
            return;
        }

        _rebuildingDrops = true;
        try
        {
            RebuildDropRowsNow();
        }
        finally
        {
            _rebuildingDrops = false;
        }
    }

    private void RebuildDropRowsNow()
    {
        string search = DropSearch.Trim();
        bool Matches(string text) => search.Length == 0 || text.Contains(search, StringComparison.OrdinalIgnoreCase);
        IEnumerable<DropMobRow> mobs = _dropTable.Where(r => SelectedDropZone == AllDropZones || string.Equals(r.Zone, SelectedDropZone, StringComparison.OrdinalIgnoreCase));
        var rows = new List<DropRowView>();
        var details = new Dictionary<DropRowView, Func<IReadOnlyList<DropRowView>>>();
        Func<string, DropRowView, DropRowView> priced = ItemPricer(SelectedDropServer);
        if (DropView == 1)
        {
            // By item: each item on the left; the mobs that dropped it on the right.
            var byItem = mobs.SelectMany(m => m.Items.Select(i => (Item: i.Item, Mob: m, i.Drops, i.NormalRate)))
                .GroupBy(x => x.Item, StringComparer.OrdinalIgnoreCase)
                .Where(g => Matches(g.Key) || g.Any(x => Matches(x.Mob.Mob)))
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, (string Item, DropMobRow Mob, int Drops, double? NormalRate)> item in byItem)
            {
                var row = priced(item.Key, new DropRowView(item.Key, string.Empty, string.Empty, Count(item.Sum(x => x.Drops)), string.Empty, 0, true, item.Key)
                {
                    IsUnseen = ShowNormalRate && item.All(x => x.Drops == 0),
                });
                rows.Add(row);
                details[row] = () => item.OrderByDescending(x => ShownRate(x.Drops, x.Mob.Kills, x.NormalRate)).ThenByDescending(x => x.NormalRate ?? 0).ThenBy(x => x.Mob.Mob, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new DropRowView(x.Mob.Mob, x.Mob.Zone, Count(x.Mob.Kills), Count(x.Drops), Rate(x.Drops, x.Mob.Kills, x.NormalRate), Bar(x.Drops, x.Mob.Kills, x.NormalRate), false, null)
                    {
                        NormalRate = ShowNormalRate ? Percent(x.NormalRate) : string.Empty, NormalRateSort = x.NormalRate ?? 0, IsUnseen = ShowNormalRate && x.Drops == 0,
                    })
                    .ToList();
            }
        }
        else
        {
            // By mob: each mob on the left; the items it dropped on the right.
            foreach (DropMobRow mob in mobs.Where(m => Matches(m.Mob) || m.Items.Any(i => Matches(i.Item)))
                         .OrderBy(m => m.Mob, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Zone, StringComparer.OrdinalIgnoreCase))
            {
                var row = new DropRowView(mob.Mob, mob.Zone, Count(mob.Kills), string.Empty, string.Empty, 0, true, null)
                {
                    IsUnseen = ShowNormalRate && mob.Kills == 0,
                    AverageCoin = mob.Coin is { Kills: > 0 } c ? $"{EQOverwatch.Core.Vendors.VendorPriceStore.PriceText(c.Average)} ({Count(c.Kills)})" : "—",
                    CoinTip = mob.Coin is { Kills: > 0 } t
                        ? $"Average {EQOverwatch.Core.Vendors.VendorPriceStore.PriceText(t.Average)} over {Count(t.Kills)} kill{(t.Kills == 1 ? string.Empty : "s")} whose coin was not split"
                          + Environment.NewLine + $"Lowest {EQOverwatch.Core.Vendors.VendorPriceStore.PriceText(t.Lowest)} · highest {EQOverwatch.Core.Vendors.VendorPriceStore.PriceText(t.Highest)}"
                        : "No coin seen from this mob without a group split yet.",
                };
                rows.Add(row);
                details[row] = () => mob.Items.OrderByDescending(i => i.Drops).ThenByDescending(i => i.NormalRate ?? 0).ThenBy(i => i.Item, StringComparer.OrdinalIgnoreCase)
                    .Select(i => priced(i.Item, new DropRowView(i.Item, string.Empty, string.Empty, Count(i.Drops), Rate(i.Drops, mob.Kills, i.NormalRate), Bar(i.Drops, mob.Kills, i.NormalRate), false, i.Item)
                    {
                        NormalRate = ShowNormalRate ? Percent(i.NormalRate) : string.Empty, NormalRateSort = i.NormalRate ?? 0, IsUnseen = ShowNormalRate && i.Drops == 0,
                    }))
                    .ToList();
            }
        }

        // Keep the picked mob or item when it is still listed; otherwise pick the first, so the right-hand table is never empty.
        DropRowView? keep = SelectedDropRow is { } picked
            ? rows.FirstOrDefault(r => r.Name.Equals(picked.Name, StringComparison.OrdinalIgnoreCase) && r.Zone.Equals(picked.Zone, StringComparison.OrdinalIgnoreCase))
            : null;
        if (DropView == 1 && search.Length > 0)
        {
            keep = rows.FirstOrDefault(r => r.Name.Equals(search, StringComparison.OrdinalIgnoreCase)) ?? keep;
        }

        _dropDetails = details;
        DropRows = rows;
        SelectedDropRow = null;
        SelectedDropRow = keep ?? rows.FirstOrDefault();

        static string Count(int n) => n.ToString("N0", CultureInfo.CurrentCulture);

        // A special loot server shows its own counts; the shared table's rate is exact (doubled drops are halves), not the rounded count's.
        double ShownRate(int drops, int kills, double? normal) =>
            !ShowNormalRate && normal is { } n ? n : drops == 0 || kills == 0 ? 0 : (double)drops / kills;

        static string Percent(double? rate) => rate is { } r ? (100.0 * r).ToString("0.0", CultureInfo.CurrentCulture) + "%" : "–";

        string Rate(int drops, int kills, double? normal) => ShownRate(drops, kills, normal) is > 0 and double rate ? Percent(rate) : "–";

        double Bar(int drops, int kills, double? normal) => ShownRate(drops, kills, normal) is > 0 and double rate ? Math.Clamp(60.0 * rate, 2, 60) : 0;
    }

    /// <summary>Opens the item's Allakhazam search page in the browser.</summary>
    [RelayCommand]
    private void OpenItemStats(string? item)
    {
        if (!string.IsNullOrWhiteSpace(item))
        {
            _openUrl?.Invoke("https://everquest.allakhazam.com/search.html?q=" + Uri.EscapeDataString(item));
        }
    }

    [RelayCommand]
    private void ExportDrops()
    {
        string server = DropExportServer;
        if (server.Length == 0)
        {
            DropShareStatus = "There are no drops to export yet.";
            return;
        }

        string suggested = $"drops-{server}-{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.eqodrops";
        if (_dialogs.PickDropsExportPath(suggested) is not { } path)
        {
            return;
        }

        try
        {
            int drops = _pipeline.Drops.Export(server, path);
            DropShareStatus = $"Saved {Path.GetFileName(path)}: {drops:N0} drops on {EQOverwatch.Core.Tlp.ServerNames.Display(server)}, as {_pipeline.Drops.Tag}. Others add it with Import drops file.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DropShareStatus = $"Couldn't save the drops file: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ImportDrops()
    {
        if (_dialogs.PickDropsImportFile() is not { } path)
        {
            return;
        }

        try
        {
            DropImportResult result = _pipeline.Drops.Import(path);
            DropShareStatus = (result.Replaced ? $"Updated {result.Tag}'s drops on {EQOverwatch.Core.Tlp.ServerNames.Display(result.Server)}: " : $"Imported {result.Tag}'s drops on {EQOverwatch.Core.Tlp.ServerNames.Display(result.Server)}: ")
                + $"{result.Drops:N0} drops and {result.Kills:N0} kills. A fight you both logged counts once.";
            _ = Task.Run(_pipeline.Drops.Flush);
            RefreshDropImports();
            RebuildDrops(tableToo: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DropShareStatus = $"Couldn't import that file: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RemoveDropImport(DropSourceView? source)
    {
        if (source is null)
        {
            return;
        }

        _pipeline.Drops.RemoveSource(source.Tag, source.Server);
        DropShareStatus = $"Took {source.Tag}'s drops on {EQOverwatch.Core.Tlp.ServerNames.Display(source.Server)} out of your table.";
        _ = Task.Run(_pipeline.Drops.Flush);
        RefreshDropImports();
        RebuildDrops(tableToo: true);
    }

    [RelayCommand]
    private void NewDropTag() => DropTag = DropStore.NewTag();

    private void RefreshDropImports()
    {
        List<DropSourceView> sources = _pipeline.Drops.Sources()
            .Select(s => new DropSourceView(s.Tag, s.Server,
                $"{s.Tag} on {EQOverwatch.Core.Tlp.ServerNames.Display(s.Server)}: {s.Drops:N0} drops, {s.Kills:N0} kills, imported {s.ImportedUtc.ToLocalTime().ToString("MMM d", CultureInfo.CurrentCulture)}"))
            .ToList();
        ObservableSync.SyncValues(DropImports, sources);
    }
}
