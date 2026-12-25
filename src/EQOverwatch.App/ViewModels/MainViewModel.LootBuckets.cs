using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Loot;

namespace EQOverwatch.App.ViewModels;

/// <summary>A row of the bucket list; Expansion and Kind show only while searching, when the rows come from everywhere.</summary>
public sealed record LootBucketRow(LootBucket Bucket, string Name, int Mobs, int Items)
{
    public string Expansion => Bucket.Expansion;

    public string Kind => Bucket.Raid ? "Raid Bosses" : "Rare Mobs";
}

public sealed record LootBucketMobRow(string Name, string Level, long HpSort, string Hp, bool IsMatch, LootBucketMob Mob);

public sealed record LootBucketItemRow(string Item, string Kind, bool IsMatch);

// Loot > Loot Buckets: the raid bosses and rare mobs that share loot on random loot servers. The list comes with the app; once a day the
// service is asked for a newer one, which is kept next to the settings.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan LootBucketsEvery = TimeSpan.FromDays(1);

    private LootBucketList _lootBuckets = LootBucketList.Empty;
    private ILootBucketsService? _lootBucketsService;
    private string _lootBucketsFile = string.Empty;
    private DateTime _nextLootBuckets;
    private bool _lootBucketsBusy;
    private bool _lootBucketsShowing;

    public ObservableCollection<string> LootBucketExpansions { get; } = new();
    public ObservableCollection<LootBucketRow> LootBucketRows { get; } = new();
    public ObservableCollection<LootBucketMobRow> LootBucketMobs { get; } = new();
    public ObservableCollection<LootBucketItemRow> LootBucketItems { get; } = new();

    [ObservableProperty]
    private string? _selectedLootBucketExpansion;

    /// <summary>Raid bosses are shown; otherwise rare mobs.</summary>
    [ObservableProperty]
    private bool _isRaidLootBuckets = true;

    [ObservableProperty]
    private string _lootBucketSearch = string.Empty;

    [ObservableProperty]
    private bool _isLootBucketSearch;

    /// <summary>The picked expansion has no buckets of this kind, or the search found nothing: "No data yet" shows instead of empty tables.</summary>
    [ObservableProperty]
    private bool _hasLootBuckets = true;

    [ObservableProperty]
    private LootBucketRow? _selectedLootBucket;

    [ObservableProperty]
    private LootBucketMobRow? _selectedLootBucketMob;

    [ObservableProperty]
    private string _lootBucketTitle = string.Empty;

    [ObservableProperty]
    private string _lootBucketItemsTitle = "Items";

    public bool IsRareLootBuckets
    {
        get => !IsRaidLootBuckets;
        set => IsRaidLootBuckets = !value;
    }

    /// <summary>The last download (for tests).</summary>
    public Task LootBucketsTask { get; private set; } = Task.CompletedTask;

    public void ConfigureLootBuckets(ILootBucketsService service, string file)
    {
        _lootBucketsService = service;
        _lootBucketsFile = file;
        _nextLootBuckets = DateTime.MinValue;
        try
        {
            if (File.Exists(file) && LootBucketList.Parse(File.ReadAllText(file)) is { } kept && kept.Version > LootBucketList.BuiltIn.Version)
            {
                SetLootBuckets(kept);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // the app's own list
        }
    }

    /// <summary>Every tick: fills the tab the first time, and asks the service for a newer list once a day.</summary>
    private void RefreshLootBuckets(DateTime nowUtc)
    {
        if (_lootBuckets.Version == 0)
        {
            SetLootBuckets(LootBucketList.BuiltIn);
        }

        if (_lootBucketsService is { } service && !_lootBucketsBusy && nowUtc >= _nextLootBuckets)
        {
            LootBucketsTask = DownloadLootBucketsAsync(service, nowUtc);
        }
    }

    private async Task DownloadLootBucketsAsync(ILootBucketsService service, DateTime nowUtc)
    {
        _lootBucketsBusy = true;
        try
        {
            _nextLootBuckets = nowUtc + LootBucketsEvery;
            if (await service.DownloadAsync(_lootBuckets.Version) is { } json && LootBucketList.Parse(json) is { } list && list.Version > _lootBuckets.Version)
            {
                SetLootBuckets(list);
                if (_lootBucketsFile.Length > 0)
                {
                    await File.WriteAllTextAsync(_lootBucketsFile, json);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            _nextLootBuckets = nowUtc + TimeSpan.FromHours(1); // try again in an hour
        }
        finally
        {
            _lootBucketsBusy = false;
        }
    }

    /// <summary>Shows a new list, keeping the expansion that was picked.</summary>
    public void SetLootBuckets(LootBucketList list)
    {
        _lootBuckets = list;
        string? keep = SelectedLootBucketExpansion;
        IReadOnlyList<string> expansions = list.Expansions;
        _lootBucketsShowing = true;
        try
        {
            LootBucketExpansions.Clear();
            foreach (string expansion in expansions)
            {
                LootBucketExpansions.Add(expansion);
            }

            SelectedLootBucketExpansion = keep is not null && expansions.Contains(keep) ? keep : FirstLootBucketExpansion(expansions);
        }
        finally
        {
            _lootBucketsShowing = false;
        }

        ShowLootBuckets();
    }

    /// <summary>The newest expansion open on the server picked at the top, or the first one.</summary>
    private string? FirstLootBucketExpansion(IReadOnlyList<string> expansions)
    {
        IReadOnlySet<int>? open = EQOverwatch.Core.Tlp.TlpServers.Find(SelectedToolsServer)?.OpenExpansions(EQOverwatch.Core.Tlp.TlpServers.Today(DateTime.UtcNow));
        string newest = Core.Maps.ZoneDirectory.ExpansionNames[open is { Count: > 0 } ? Math.Clamp(open.Max(), 1, Core.Maps.ZoneDirectory.ExpansionNames.Count) - 1 : 0];
        return expansions.FirstOrDefault(e => e == newest) ?? expansions.FirstOrDefault();
    }

    partial void OnSelectedLootBucketExpansionChanged(string? value) => ShowLootBuckets();

    partial void OnIsRaidLootBucketsChanged(bool value)
    {
        OnPropertyChanged(nameof(IsRareLootBuckets));
        ShowLootBuckets();
    }

    partial void OnLootBucketSearchChanged(string value) => ShowLootBuckets();

    partial void OnSelectedLootBucketChanged(LootBucketRow? value) => ShowLootBucketMobs();

    partial void OnSelectedLootBucketMobChanged(LootBucketMobRow? value)
    {
        if (SelectedLootBucket is { Bucket.IsKnown: false })
        {
            ShowLootBucketItems(); // these mobs share nothing: only the picked one's items
        }
    }

    private string LootBucketQuery => LootBucketSearch.Trim() is { Length: >= 2 } text ? text : string.Empty;

    private bool MatchesLootBucketSearch(string name) => LootBucketQuery.Length > 0 && name.Contains(LootBucketQuery, StringComparison.OrdinalIgnoreCase);

    private bool HasLootBucketMatch(LootBucketMob mob) =>
        MatchesLootBucketSearch(mob.Name) || mob.Items.Any(MatchesLootBucketSearch) || mob.Common.Any(MatchesLootBucketSearch);

    /// <summary>The buckets of the picked expansion, or while searching every bucket with the mob or item.</summary>
    private void ShowLootBuckets()
    {
        if (_lootBucketsShowing)
        {
            return;
        }

        LootBucket? keep = SelectedLootBucket?.Bucket;
        IsLootBucketSearch = LootBucketQuery.Length > 0;
        IEnumerable<LootBucket> buckets = IsLootBucketSearch
            ? _lootBuckets.Buckets.Where(b => b.Mobs.Any(HasLootBucketMatch) || b.Items.Any(MatchesLootBucketSearch) || b.Common.Any(MatchesLootBucketSearch))
            : _lootBuckets.Buckets.Where(b => b.Raid == IsRaidLootBuckets && b.Expansion == SelectedLootBucketExpansion);
        LootBucketRows.Clear();
        foreach (LootBucket b in buckets)
        {
            int items = b.IsKnown ? b.Items.Count + b.Common.Count
                : b.Mobs.SelectMany(m => m.Items.Concat(m.Common)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            LootBucketRows.Add(new LootBucketRow(b, b.Title, b.Mobs.Count, items));
        }

        HasLootBuckets = LootBucketRows.Count > 0;
        SelectedLootBucket = LootBucketRows.FirstOrDefault(r => ReferenceEquals(r.Bucket, keep)) ?? LootBucketRows.FirstOrDefault();
        ShowLootBucketMobs(); // the same bucket again can still have other matches
    }

    /// <summary>The picked bucket's mobs, the ones searched for first.</summary>
    private void ShowLootBucketMobs()
    {
        LootBucketMobs.Clear();
        LootBucket? bucket = SelectedLootBucket?.Bucket;
        LootBucketTitle = bucket is null ? (IsLootBucketSearch ? "Nothing found" : "No data yet") : IsLootBucketSearch ? $"{bucket.Expansion}, {bucket.Title}" : bucket.Title;
        foreach (LootBucketMobRow row in (bucket?.Mobs ?? Array.Empty<LootBucketMob>())
                     .Select(m => (Mob: m, Hp: m.Hp > 0 ? m.Hp : (long)(RegenFor(m.Name)?.HitPoints ?? 0))) // a mob the service just added has no HP yet: this app's estimate
                     .Select(p => new LootBucketMobRow(p.Mob.Name, p.Mob.Level, p.Hp, p.Hp > 0 ? MobRegen.Compact(p.Hp) : string.Empty, HasLootBucketMatch(p.Mob), p.Mob))
                     .OrderByDescending(r => r.IsMatch))
        {
            LootBucketMobs.Add(row);
        }

        SelectedLootBucketMob = bucket is { IsKnown: false } ? LootBucketMobs.FirstOrDefault() : null;
        ShowLootBucketItems();
    }

    /// <summary>The bucket's items (or the picked mob's, with no known bucket): the ones searched for first, common ones last.</summary>
    private void ShowLootBucketItems()
    {
        LootBucketItems.Clear();
        LootBucket? bucket = SelectedLootBucket?.Bucket;
        LootBucketMob? own = bucket is { IsKnown: false } ? SelectedLootBucketMob?.Mob : null;
        IReadOnlyList<string> items = own?.Items ?? bucket?.Items ?? Array.Empty<string>();
        IReadOnlyList<string> common = own?.Common ?? bucket?.Common ?? Array.Empty<string>();
        int count = items.Count + common.Count;
        LootBucketItemsTitle = own is not null ? count == 0 ? $"No items seen from {own.Name} yet" : $"Items of {own.Name}"
            : bucket is not null && count == 0 ? "No items seen yet" : string.Create(CultureInfo.CurrentCulture, $"Items ({count:N0})");
        foreach (LootBucketItemRow row in items.Select(i => new LootBucketItemRow(i, string.Empty, MatchesLootBucketSearch(i)))
                     .Concat(common.Select(i => new LootBucketItemRow(i, "Common", MatchesLootBucketSearch(i)))).OrderByDescending(r => r.IsMatch))
        {
            LootBucketItems.Add(row);
        }
    }
}
