using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Loot;
using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.32.0: the Loot Buckets tab, and the level list on Leveling > Zones.</summary>
public partial class MainViewModelTests
{
    private const string TestBuckets = """
        {"version":3026010101,"buckets":[
          {"x":"Classic","k":"raid","n":"Tier 1","m":[["Old Brindle","60",123456],["Captain Brindle","58",0]],"i":["Bent Spoon","Tin Cup"],"c":["Ruby"]},
          {"x":"Classic","k":"raid","n":"","m":[["Hobb","55",500,["Wooden Shoe"],[]],["Nobb","54",0,[],[]]],"i":[],"c":[]},
          {"x":"Classic","k":"rare","n":"51–55","m":[["a sprite","52",9000]],"i":["Tin Plate"],"c":[]},
          {"x":"Later","k":"raid","n":"Tier 1","m":[["Fenn","70",2500000]],"i":["Tin Hat"],"c":[]}]}
        """;

    private sealed class FakeBuckets : ILootBucketsService
    {
        public string? Json { get; set; }

        public List<long> Asked { get; } = new();

        public Task<string?> DownloadAsync(long have, CancellationToken cancellation = default)
        {
            Asked.Add(have);
            return Task.FromResult(Json);
        }
    }

    [Fact]
    public void Loot_buckets_show_mobs_items_and_no_known_bucket()
    {
        using Harness h = new();
        h.Vm.SetLootBuckets(LootBucketList.Parse(TestBuckets));
        h.Vm.SelectedLootBucketExpansion = "Classic";
        Assert.Equal(new[] { ("Tier 1", 2, 3), ("No Known Bucket", 2, 1) }, h.Vm.LootBucketRows.Select(r => (r.Name, r.Mobs, r.Items)));
        Assert.Equal(new[] { ("Old Brindle", "60"), ("Captain Brindle", "58") }, h.Vm.LootBucketMobs.Select(m => (m.Name, m.Level)));
        Assert.Equal(new[] { ("Bent Spoon", ""), ("Tin Cup", ""), ("Ruby", "Common") }, h.Vm.LootBucketItems.Select(i => (i.Item, i.Kind)));

        h.Vm.SelectedLootBucketMob = h.Vm.LootBucketMobs[1]; // the items stay the whole bucket's
        Assert.Equal(3, h.Vm.LootBucketItems.Count);

        h.Vm.SelectedLootBucket = h.Vm.LootBucketRows[1];
        Assert.Equal(new[] { "Wooden Shoe" }, h.Vm.LootBucketItems.Select(i => i.Item));
        h.Vm.SelectedLootBucketMob = h.Vm.LootBucketMobs[1];
        Assert.Empty(h.Vm.LootBucketItems);
        Assert.Equal("No items seen from Nobb yet", h.Vm.LootBucketItemsTitle);

        h.Vm.IsRareLootBuckets = true;
        Assert.Equal("Levels 51–55", Assert.Single(h.Vm.LootBucketRows).Name);
    }

    [Fact]
    public void An_expansion_without_buckets_says_no_data_yet()
    {
        using Harness h = new();
        h.Vm.SetLootBuckets(LootBucketList.Parse(TestBuckets));
        Assert.Contains("Underfoot", h.Vm.LootBucketExpansions);
        Assert.Contains("Tutorial", h.Vm.LootBucketExpansions);
        h.Vm.SelectedLootBucketExpansion = "Underfoot";
        Assert.Equal((false, "No data yet"), (h.Vm.HasLootBuckets, h.Vm.LootBucketTitle));
        h.Vm.SelectedLootBucketExpansion = "Classic";
        Assert.True(h.Vm.HasLootBuckets);
    }

    [Fact]
    public void Loot_bucket_search_looks_everywhere()
    {
        using Harness h = new();
        h.Vm.SetLootBuckets(LootBucketList.Parse(TestBuckets));
        h.Vm.LootBucketSearch = "tin";
        Assert.True(h.Vm.IsLootBucketSearch);
        Assert.Equal(new[] { ("Classic", "Raid Bosses"), ("Classic", "Rare Mobs"), ("Later", "Raid Bosses") }, h.Vm.LootBucketRows.Select(r => (r.Expansion, r.Kind)));
        Assert.Equal("Tin Cup", h.Vm.LootBucketItems[0].Item);

        h.Vm.LootBucketSearch = "shoe"; // only one of the mobs without a bucket has it
        Assert.Equal("Hobb", h.Vm.SelectedLootBucketMob?.Name);
        Assert.Equal("Wooden Shoe", Assert.Single(h.Vm.LootBucketItems).Item);

        h.Vm.LootBucketSearch = "zzz";
        Assert.Empty(h.Vm.LootBucketRows);
        Assert.Empty(h.Vm.LootBucketItems);
        Assert.Equal("Nothing found", h.Vm.LootBucketTitle);
    }

    [Fact]
    public async Task A_newer_bucket_list_is_downloaded_once_a_day_and_kept()
    {
        using Harness h = new();
        string file = Path.Combine(Directory.CreateTempSubdirectory().FullName, "lootbuckets.json");
        var service = new FakeBuckets { Json = TestBuckets };
        h.Vm.ConfigureLootBuckets(service, file);
        h.Vm.Refresh();
        await h.Vm.LootBucketsTask;
        h.Vm.Refresh();
        Assert.Equal(new[] { LootBucketList.BuiltIn.Version }, service.Asked);
        Assert.Equal("Later", h.Vm.LootBucketExpansions[^1]);

        using Harness next = new();
        var quiet = new FakeBuckets();
        next.Vm.ConfigureLootBuckets(quiet, file);
        Assert.Equal("Later", next.Vm.LootBucketExpansions[^1]);

        File.WriteAllText(file, "not a list");
        using Harness broken = new();
        broken.Vm.ConfigureLootBuckets(quiet, file);
        broken.Vm.Refresh();
        Assert.Equal(LootBucketList.BuiltIn.Expansions, broken.Vm.LootBucketExpansions);
    }

    [Fact]
    public void The_level_ranges_end_at_the_servers_cap_and_keep_the_picked_one()
    {
        using Harness h = BoxedHarness();
        h.Pipeline.Activity.OnLogLine("Kaelith", "frostreaver", Welcome, DateTime.UtcNow.AddMinutes(-10));
        h.Vm.Refresh();
        int cap = TlpServers.Find("frostreaver")!.LevelCap(TlpServers.Today(DateTime.UtcNow))!.Value;
        Assert.Equal("1–5", h.Vm.LevelingBands[0]);
        Assert.Equal((cap + 4) / 5, h.Vm.LevelingBands.Count);
        Assert.Equal((60, "56–60"), (h.Vm.LevelingLevel, h.Vm.SelectedLevelingBand)); // the character's range
        h.Vm.SelectedLevelingBand = "21–25";
        Assert.Equal((21, "21–25"), (h.Vm.LevelingLevel, h.Vm.SelectedLevelingBand));
        h.Vm.SelectedLevelingBand = null; // the drop-down lets go of its pick while its list changes
        Assert.Equal(21, h.Vm.LevelingLevel);
        h.Vm.SelectedLevelingBand = "56–60";
        Assert.Equal(60, h.Vm.LevelingLevel); // in the character's own range: its level

        h.Vm.SelectedLevelingServer = "vox"; // a live server: no cap
        Assert.Equal(TlpServers.MaxLevel / 5, h.Vm.LevelingBands.Count);
        h.Vm.SelectedLevelingBand = "116–120";
        h.Vm.SelectedLevelingServer = "frostreaver";
        Assert.Equal((cap, (cap + 4) / 5), (h.Vm.LevelingLevel, h.Vm.LevelingBands.Count));
        h.Vm.SelectedLevelingServer = "vox";
        Assert.Equal("116–120", h.Vm.SelectedLevelingBand);
    }
}
