using System.Net;
using System.Text.Json;

namespace EQOverwatch.Core.Loot;

/// <summary>A mob in a loot bucket. <see cref="Items"/> and <see cref="Common"/> are filled only for mobs with no known bucket.</summary>
public sealed record LootBucketMob(string Name, string Level, long Hp, IReadOnlyList<string> Items, IReadOnlyList<string> Common);

/// <summary>
/// Mobs that share their loot on random loot servers. <see cref="Name"/> is a tier ("Tier 1a") for raid bosses, a level range ("51–55")
/// for rare mobs, or empty for the mobs with no known bucket. <see cref="Common"/> items are seen in many buckets.
/// </summary>
public sealed record LootBucket(string Expansion, bool Raid, string Name, IReadOnlyList<LootBucketMob> Mobs, IReadOnlyList<string> Items, IReadOnlyList<string> Common)
{
    public const string NoBucket = "No Known Bucket";

    public bool IsKnown => Name.Length > 0;

    /// <summary>"Tier 1a", "Levels 51–55", "Level 65" or "No Known Bucket".</summary>
    public string Title => !IsKnown ? NoBucket : Raid ? Name : (Name.Contains('–') ? "Levels " : "Level ") + Name;
}

/// <summary>The list of loot buckets: one comes with the app, and the service can have a newer one.</summary>
public sealed record LootBucketList(long Version, IReadOnlyList<LootBucket> Buckets)
{
    public static LootBucketList Empty { get; } = new(0, Array.Empty<LootBucket>());

    private static readonly Lazy<LootBucketList> LazyBuiltIn = new(LoadBuiltIn);

    public static LootBucketList BuiltIn => LazyBuiltIn.Value;

    /// <summary>The tutorial zone's own "expansion": it belongs to none, and isn't open in Classic.</summary>
    public const string Tutorial = "Tutorial";

    /// <summary>Every expansion in release order, with or without buckets, then the Tutorial.</summary>
    public IReadOnlyList<string> Expansions =>
        Maps.ZoneDirectory.ExpansionNames.Append(Tutorial).Concat(Buckets.Select(b => b.Expansion)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Reads the list's JSON; throws <see cref="JsonException"/> when it isn't one.</summary>
    public static LootBucketList Parse(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            var buckets = root.GetProperty("buckets").EnumerateArray().Select(b => new LootBucket(
                b.GetProperty("x").GetString() ?? string.Empty,
                b.GetProperty("k").GetString() == "raid",
                b.GetProperty("n").GetString() ?? string.Empty,
                b.GetProperty("m").EnumerateArray().Select(m => new LootBucketMob(
                    m[0].GetString() ?? string.Empty, m[1].GetString() ?? string.Empty, m[2].GetInt64(),
                    m.GetArrayLength() > 4 ? Names(m[3]) : Array.Empty<string>(),
                    m.GetArrayLength() > 4 ? Names(m[4]) : Array.Empty<string>())).ToList(),
                Names(b.GetProperty("i")), Names(b.GetProperty("c")))).ToList();
            return new LootBucketList(root.GetProperty("version").GetInt64(), buckets);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw new JsonException("Not a loot bucket list.", ex);
        }
    }

    private static IReadOnlyList<string> Names(JsonElement array) => array.EnumerateArray().Select(i => i.GetString() ?? string.Empty).ToList();

    private static LootBucketList LoadBuiltIn()
    {
        using Stream? stream = typeof(LootBucketList).Assembly.GetManifestResourceStream("EQOverwatch.Core.Loot.LootBuckets.json");
        if (stream is null)
        {
            return Empty;
        }

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}

public interface ILootBucketsService
{
    /// <summary>The service's list as JSON when it is newer than <paramref name="have"/>, or null.</summary>
    Task<string?> DownloadAsync(long have, CancellationToken cancellation = default);
}

public sealed class HttpLootBucketsService : ILootBucketsService
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpLootBucketsService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    public async Task<string?> DownloadAsync(long have, CancellationToken cancellation = default)
    {
        string version = have.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using HttpResponseMessage response = await _http.GetAsync(new Uri(_base, "v1/lootbuckets?have=" + version), cancellation).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null; // nothing newer
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
    }
}
