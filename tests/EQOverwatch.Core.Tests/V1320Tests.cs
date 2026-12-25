using System.Net;
using System.Text.Json;
using EQOverwatch.Core.Loot;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.32.0: the loot buckets of random loot servers, and the Loot tab's new order.</summary>
public class V1320Tests
{
    [Fact]
    public void The_built_in_bucket_list_is_whole()
    {
        LootBucketList list = LootBucketList.BuiltIn;
        Assert.True(list.Version > 0);
        Assert.Equal(EQOverwatch.Core.Maps.ZoneDirectory.ExpansionNames.Append("Tutorial"), list.Expansions); // no other names
        Assert.Equal(new[] { "Rufus", "Sliver", "Venomfang" }, list.Buckets.Single(b => b.Expansion == "Tutorial").Mobs.Select(m => m.Name).Order());
        Assert.Contains(list.Buckets.Single(b => b.Expansion == "The Serpent's Spine" && b.Title == "Levels 77–81").Mobs, m => m.Name == "Spring Master Yergin");
        foreach (string expansion in list.Expansions.Take(5))
        {
            Assert.Equal("Tier 1", list.Buckets.First(b => b.Expansion == expansion && b.Raid).Title[..6]);
            Assert.Contains(list.Buckets, b => b.Expansion == expansion && !b.Raid && b.IsKnown);
            Assert.False(list.Buckets.Last(b => b.Expansion == expansion && b.Raid).IsKnown); // No Known Bucket comes last
        }

        Assert.All(list.Buckets, b => Assert.NotEmpty(b.Mobs));
        Assert.All(list.Buckets.Where(b => b.IsKnown), b => Assert.All(b.Mobs, m => Assert.Empty(m.Items)));
        Assert.All(list.Buckets, b => Assert.Empty(b.Items.Intersect(b.Common)));
        Assert.All(list.Buckets.GroupBy(b => (b.Expansion, b.Raid)), g => Assert.Equal(g.Sum(b => b.Mobs.Count),
            g.SelectMany(b => b.Mobs).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()));

        LootBucket none = list.Buckets.Single(b => b.Expansion == "The Planes of Power" && b.Raid && !b.IsKnown);
        Assert.Equal("No Known Bucket", none.Title);
        foreach (string moved in new[] { "Grummus", "Vhaksiz the Shade", "Salczek the Fleshgrinder", "Maareq the Prophet", "The Acolyte of Affliction" })
        {
            Assert.Empty(none.Mobs.Single(m => m.Name == moved).Items);
        }

        Assert.NotEmpty(none.Mobs.Single(m => m.Name == "High Priest Ultor Szanvon").Items);
    }

    [Fact]
    public void Bucket_names_say_tier_or_levels()
    {
        LootBucketList list = LootBucketList.Parse("""
            {"version":7,"buckets":[
              {"x":"Classic","k":"raid","n":"Tier 1a","m":[["Old Brindle","60",123456]],"i":["Bent Spoon"],"c":[]},
              {"x":"Classic","k":"rare","n":"51–55","m":[["a sprite","",0]],"i":[],"c":["Ruby"]},
              {"x":"Classic","k":"rare","n":"65","m":[["a stale sprite","65",0]],"i":[],"c":[]},
              {"x":"Classic","k":"rare","n":"","m":[["Hobb","12",500,["Tin Cup"],["Ruby"]]],"i":[],"c":[]}]}
            """);
        Assert.Equal(7, list.Version);
        Assert.Equal(new[] { "Tier 1a", "Levels 51–55", "Level 65", "No Known Bucket" }, list.Buckets.Select(b => b.Title));
        Assert.Equal(new[] { "Tin Cup" }, list.Buckets[3].Mobs[0].Items);
        Assert.Throws<JsonException>(() => LootBucketList.Parse("{}"));
        Assert.Throws<JsonException>(() => LootBucketList.Parse("[]"));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{}", "{}")]
    [InlineData(HttpStatusCode.NoContent, "", null)]
    [InlineData(HttpStatusCode.NotFound, "{}", null)]
    public async Task The_service_only_answers_with_a_newer_list(HttpStatusCode code, string body, string? expected)
    {
        var handler = new Answer(code, body);
        var service = new HttpLootBucketsService(new HttpClient(handler), "https://example.test");
        Assert.Equal(expected, await service.DownloadAsync(42));
        Assert.Equal("https://example.test/v1/lootbuckets?have=42", handler.Asked);
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(1, 3, 1)]
    [InlineData(2, 3, 3)] // Items & Scrolls
    [InlineData(3, 3, 4)] // Posted Loot
    [InlineData(2, 4, 2)] // Loot Buckets, already current
    public void The_saved_loot_tab_moves_with_the_new_order(int saved, int layout, int now) => Assert.Equal(now, AppSettings.MigrateLootTab(saved, layout));

    [Fact]
    public void The_highest_level_is_the_newest_expansions_cap() => Assert.Equal(130, TlpServers.MaxLevel);

    private sealed class Answer(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public string Asked { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }
}
