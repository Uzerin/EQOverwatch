using System.Net;
using System.Text;
using System.Text.Json;

namespace EQOverwatch.Core.ResourceHunter;

/// <summary>Shares the bonuses your logs found and reads today's bonuses from the EQ Overwatch server and a server's tracking website.</summary>
public interface IResourceHunterService
{
    /// <summary>Shares findings (zone, bonus and Pacific day only). False when the server asked to wait.</summary>
    Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<ResourceFinding> findings, CancellationToken cancellation = default);

    /// <summary>Today's bonuses other EQ Overwatch players found on the server.</summary>
    Task<IReadOnlyList<ResourceZoneBonus>> SharedAsync(string server, string day, CancellationToken cancellation = default);

    /// <summary>Today's bonuses from the server's tracking website (<see cref="ResourceHunterText.WebsiteFor"/>); empty when it has none.</summary>
    Task<IReadOnlyList<ResourceZoneBonus>> WebsiteAsync(string server, string day, CancellationToken cancellation = default);

    /// <summary>A past day's whole list from the server's tracking website; empty when it has none.</summary>
    Task<IReadOnlyList<ResourceZoneBonus>> WebsiteDayAsync(string server, string day, CancellationToken cancellation = default);

    /// <summary>Shares bonus sizes your leveling measured. False when the server asked to wait.</summary>
    Task<bool> UploadSizesAsync(string server, string id, string key, IReadOnlyList<ResourceSize> sizes, CancellationToken cancellation = default) =>
        Task.FromResult(true);

    /// <summary>Everyone's median bonus sizes: every zone on <paramref name="day"/>, or (with <paramref name="zone"/>) one zone on every day.</summary>
    Task<IReadOnlyList<ResourceSize>> SizesAsync(string server, string? day, string? zone, CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<ResourceSize>>(Array.Empty<ResourceSize>());

    /// <summary>Shares this install's Gate totals on the server (completed casts, collapses included, and collapses; no names).</summary>
    Task UploadGatesAsync(string server, string id, string key, int completed, int collapsed, CancellationToken cancellation = default) =>
        Task.CompletedTask;

    /// <summary>Everyone's Gate totals on the server, or null when unknown.</summary>
    Task<(int Completed, int Collapsed)?> GatesAsync(string server, CancellationToken cancellation = default) =>
        Task.FromResult<(int, int)?>(null);

    /// <summary>Shares this install's best plat per hour in each zone on the server (zone, rate and hours only; no names).</summary>
    Task UploadPlatAsync(string server, string id, string key, IReadOnlyList<PlatRates.PlatZoneRate> rates, CancellationToken cancellation = default) =>
        Task.CompletedTask;

    /// <summary>Takes this install's plat per hour off the server.</summary>
    Task DeletePlatAsync(string server, string id, string key, CancellationToken cancellation = default) => Task.CompletedTask;

    /// <summary>The highest plat per hour anyone shared for each zone on the server, or null when unknown.</summary>
    Task<IReadOnlyDictionary<string, double>?> PlatAsync(string server, CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyDictionary<string, double>?>(null);
}

/// <summary>
/// A bonus size: how much a zone's bonus added on a Pacific day, in percent, for experience, AA or coin (<see cref="Kind"/> "xp", "aa",
/// "coin"). <see cref="Reports"/> is how many players' measurements the median rests on (1 for your own).
/// </summary>
public sealed record ResourceSize(string Day, string Zone, string Kind, double Percent, int Reports = 1);

public sealed class HttpResourceHunterService : IResourceHunterService
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpResourceHunterService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    private Uri Address(string server, string? id = null) =>
        new(_base, $"v1/bonuses/{Uri.EscapeDataString(server.ToLowerInvariant())}" + (id is null ? string.Empty : "/" + Uri.EscapeDataString(id)));

    public static string Pack(IReadOnlyList<ResourceFinding> findings) =>
        JsonSerializer.Serialize(new
        {
            bonuses = findings.Select(f => new { d = f.Day, z = f.Zone, b = ResourceHunterText.Key(f.Bonus) }),
        });

    public async Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<ResourceFinding> findings, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, Address(server, id));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(Pack(findings), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The bonus service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        return true;
    }

    private Uri GatesAddress(string server, string? id = null) =>
        new(_base, $"v1/gates/{Uri.EscapeDataString(server.ToLowerInvariant())}" + (id is null ? string.Empty : "/" + Uri.EscapeDataString(id)));

    public async Task UploadGatesAsync(string server, string id, string key, int completed, int collapsed, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, GatesAddress(server, id));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(JsonSerializer.Serialize(new { g = completed, c = collapsed }), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Forbidden)
        {
            throw new HttpRequestException($"The gate service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
    }

    public async Task<(int Completed, int Collapsed)?> GatesAsync(string server, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(GatesAddress(server), cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
        JsonElement root = doc.RootElement;
        return root.TryGetProperty("g", out JsonElement g) && root.TryGetProperty("c", out JsonElement c) && g.TryGetInt32(out int gi) && c.TryGetInt32(out int ci)
            ? (gi, ci)
            : null;
    }

    private Uri PlatAddress(string server, string? id = null) =>
        new(_base, $"v1/plat/{Uri.EscapeDataString(server.ToLowerInvariant())}" + (id is null ? string.Empty : "/" + Uri.EscapeDataString(id)));

    /// <summary>The upload body: each zone's best rate (plat per hour, whole) and its hours (one decimal).</summary>
    public static string PackPlat(IReadOnlyList<PlatRates.PlatZoneRate> rates) =>
        JsonSerializer.Serialize(new
        {
            zones = rates.Select(r => new { z = r.Zone, r = (int)Math.Round(r.PlatPerHour), h = Math.Round(r.Hours, 1) }),
        });

    public async Task UploadPlatAsync(string server, string id, string key, IReadOnlyList<PlatRates.PlatZoneRate> rates, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, PlatAddress(server, id));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(PackPlat(rates), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Forbidden)
        {
            throw new HttpRequestException($"The plat service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
    }

    public async Task DeletePlatAsync(string server, string id, string key, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, PlatAddress(server, id));
        request.Headers.Add("X-Install-Key", key);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The plat service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
    }

    public async Task<IReadOnlyDictionary<string, double>?> PlatAsync(string server, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(PlatAddress(server), cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
        var best = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("zones", out JsonElement zones) && zones.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement z in zones.EnumerateArray())
            {
                if (z.TryGetProperty("z", out JsonElement name) && name.ValueKind == JsonValueKind.String
                    && z.TryGetProperty("r", out JsonElement rate) && rate.TryGetDouble(out double r) && r > 0)
                {
                    best[name.GetString()!] = r;
                }
            }
        }

        return best;
    }

    private Uri SizesAddress(string server, string? id = null) =>
        new(_base, $"v1/bonus-sizes/{Uri.EscapeDataString(server.ToLowerInvariant())}" + (id is null ? string.Empty : "/" + Uri.EscapeDataString(id)));

    public async Task<bool> UploadSizesAsync(string server, string id, string key, IReadOnlyList<ResourceSize> sizes, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, SizesAddress(server, id));
        request.Headers.Add("X-Install-Key", key);
        string body = JsonSerializer.Serialize(new { sizes = sizes.Select(x => new { d = x.Day, z = x.Zone, k = x.Kind, s = Math.Round(x.Percent, 1) }) });
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The bonus service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        return true;
    }

    public async Task<IReadOnlyList<ResourceSize>> SizesAsync(string server, string? day, string? zone, CancellationToken cancellation = default)
    {
        string query = zone is { Length: > 0 } ? "?zone=" + Uri.EscapeDataString(zone) : "?day=" + Uri.EscapeDataString(day ?? string.Empty);
        using HttpResponseMessage response = await _http.GetAsync(new Uri(SizesAddress(server) + query), cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The bonus service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        return ParseSizes(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false), day, zone);
    }

    /// <summary>Reads { day, sizes: [{ z, k, m, n }] } or { zone, sizes: [{ d, k, m, n }] }.</summary>
    public static IReadOnlyList<ResourceSize> ParseSizes(string json, string? day, string? zone)
    {
        var list = new List<ResourceSize>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("sizes", out JsonElement sizes) || sizes.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (JsonElement x in sizes.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
        {
            string? d = Text(x, "d") ?? day;
            string? z = Text(x, "z") ?? zone;
            string? k = Text(x, "k");
            if (string.IsNullOrEmpty(d) || string.IsNullOrEmpty(z) || k is not ("xp" or "aa" or "coin")
                || !x.TryGetProperty("m", out JsonElement m) || !m.TryGetDouble(out double median))
            {
                continue;
            }

            int n = x.TryGetProperty("n", out JsonElement count) && count.TryGetInt32(out int c) ? c : 1;
            list.Add(new ResourceSize(d, z, k, median, n));
        }

        return list;
    }

    public async Task<IReadOnlyList<ResourceZoneBonus>> SharedAsync(string server, string day, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(new Uri(Address(server) + "?day=" + Uri.EscapeDataString(day)), cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The bonus service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        return ParseShared(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false), day);
    }

    /// <summary>Reads { day, zones: [{ z, b, n }] } (n: how many players reported it).</summary>
    public static IReadOnlyList<ResourceZoneBonus> ParseShared(string json, string day)
    {
        var list = new List<ResourceZoneBonus>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("day", out JsonElement d) && d.GetString() != day)
        {
            return list;
        }

        if (doc.RootElement.TryGetProperty("zones", out JsonElement zones) && zones.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement z in zones.EnumerateArray())
            {
                if (z.TryGetProperty("z", out JsonElement zone) && zone.GetString() is { Length: > 0 } name
                    && z.TryGetProperty("b", out JsonElement b) && ResourceHunterText.FromKey(b.GetString()) is { } bonus)
                {
                    int n = z.TryGetProperty("n", out JsonElement count) && count.TryGetInt32(out int c) ? c : 1;
                    list.Add(new ResourceZoneBonus(name, bonus, ResourceBonusSource.Shared, n));
                }
            }
        }

        return list;
    }

    public async Task<IReadOnlyList<ResourceZoneBonus>> WebsiteAsync(string server, string day, CancellationToken cancellation = default)
    {
        if (ResourceHunterText.WebsiteFor(server) is not { } site)
        {
            return Array.Empty<ResourceZoneBonus>();
        }

        return await ReadWebsiteAsync(site, $"{site}/api/servers/{Uri.EscapeDataString(server.ToLowerInvariant())}/bonuses/today", day, cancellation).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ResourceZoneBonus>> WebsiteDayAsync(string server, string day, CancellationToken cancellation = default)
    {
        if (ResourceHunterText.WebsiteFor(server) is not { } site)
        {
            return Array.Empty<ResourceZoneBonus>();
        }

        string address = $"{site}/api/servers/{Uri.EscapeDataString(server.ToLowerInvariant())}/bonuses/history/date?date={Uri.EscapeDataString(day)}";
        return await ReadWebsiteAsync(site, address, day, cancellation).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ResourceZoneBonus>> ReadWebsiteAsync(string site, string address, string day, CancellationToken cancellation)
    {
        using HttpResponseMessage response = await _http.GetAsync(address, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{site} answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        return ParseWebsite(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false), day);
    }

    /// <summary>
    /// Reads the website's { ok, data: [{ name, bonus, state, bonusDate, minLevel, maxLevel }] }: every zone for <paramref name="day"/> with its
    /// level range; bonuses nobody confirmed yet come back as <see cref="ResourceBonus.Unknown"/>.
    /// </summary>
    public static IReadOnlyList<ResourceZoneBonus> ParseWebsite(string json, string day)
    {
        var list = new List<ResourceZoneBonus>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static int Number(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

        foreach (JsonElement z in data.EnumerateArray().Where(z => z.ValueKind == JsonValueKind.Object))
        {
            string? name = Text(z, "name");
            if (string.IsNullOrEmpty(name) || Text(z, "bonusDate") != day)
            {
                continue;
            }

            ResourceBonus bonus = string.Equals(Text(z, "state"), "UNCONFIRMED", StringComparison.OrdinalIgnoreCase)
                ? ResourceBonus.Unknown
                : ResourceHunterText.FromKey(Text(z, "bonus")) ?? ResourceBonus.Unknown;
            list.Add(new ResourceZoneBonus(name, bonus, ResourceBonusSource.Website, 0, Number(z, "minLevel"), Number(z, "maxLevel")));
        }

        return list;
    }
}
