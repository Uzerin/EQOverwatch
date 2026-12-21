using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EQOverwatch.Core.Firsts;

/// <summary>How many installs marked a mob as a raid boss (<see cref="Installs"/>), and whether this install is one of them.</summary>
public sealed record RaidBossMark(
    [property: JsonPropertyName("m")] string Mob,
    [property: JsonPropertyName("n")] int Installs,
    [property: JsonPropertyName("me")] int Me);

/// <summary>
/// The shared raid boss list: each sharing install sends the mobs it ticked as raid bosses (names only) and reads how many installs
/// ticked each one, on every server (all servers have the same raid bosses).
/// </summary>
public static class RaidBossMarks
{
    /// <summary>A mob ticked by this many installs is a raid boss for everyone's Server Class Ranking uploads.</summary>
    public const int SharedAt = 2;

    /// <summary>How many installs have <paramref name="mob"/> ticked, counting this install's tick as it is now (not as last sent).</summary>
    public static int Count(IReadOnlyDictionary<string, RaidBossMark> marks, string mob, bool tickedHere)
    {
        int others = marks.TryGetValue(mob, out RaidBossMark? mark) ? mark.Installs - (mark.Me == 1 ? 1 : 0) : 0;
        return Math.Max(0, others) + (tickedHere ? 1 : 0);
    }
}

public interface IRaidBossMarksService
{
    /// <summary>Replaces this install's ticked mobs on the service.</summary>
    Task UploadAsync(string id, string key, IReadOnlyCollection<string> mobs, CancellationToken cancellation = default);

    /// <summary>Every mob with its count of installs; <paramref name="id"/> marks this install's own ticks.</summary>
    Task<IReadOnlyDictionary<string, RaidBossMark>> DownloadAsync(string id, CancellationToken cancellation = default);

    /// <summary>Takes this install's ticks off the service.</summary>
    Task DeleteAsync(string id, string key, CancellationToken cancellation = default);

    /// <summary>The mobs that are not raid bosses.</summary>
    Task<RaidBossBlockList> DownloadBlockedAsync(CancellationToken cancellation = default) => Task.FromResult(RaidBossBlockList.Empty);

    /// <summary>Sends the gaps between raid boss casts seen here (rows not sent stay on the service).</summary>
    Task UploadTimersAsync(string id, string key, IReadOnlyCollection<BossTimerGaps> timers, CancellationToken cancellation = default) => Task.CompletedTask;

    /// <summary>Every raid boss spell that comes back at a steady interval in everyone's fights.</summary>
    Task<IReadOnlyList<Services.SharedBossTimer>> DownloadTimersAsync(CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<Services.SharedBossTimer>>(Array.Empty<Services.SharedBossTimer>());

    /// <summary>Takes this install's gaps off the service.</summary>
    Task DeleteTimersAsync(string id, string key, CancellationToken cancellation = default) => Task.CompletedTask;
}

/// <summary>One raid boss spell's gaps in whole seconds between casts (at most 200), with its casts and fights, as sent.</summary>
public sealed record BossTimerGaps(
    [property: JsonPropertyName("m")] string Mob,
    [property: JsonPropertyName("s")] string Spell,
    [property: JsonPropertyName("c")] int Casts,
    [property: JsonPropertyName("f")] int Fights,
    [property: JsonPropertyName("g")] IReadOnlyList<int> Gaps);

public sealed class HttpRaidBossMarksService : IRaidBossMarksService
{
    public const string Format = "EQOverwatchMarks";

    /// <summary>The most mobs one install sends.</summary>
    public const int MaxMobs = 2000;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpRaidBossMarksService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    public static string Pack(IReadOnlyCollection<string> mobs) =>
        JsonSerializer.Serialize(new { format = Format, version = 1, mobs = mobs.Where(m => m.Length is > 0 and <= 64).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxMobs) });

    public async Task UploadAsync(string id, string key, IReadOnlyCollection<string> mobs, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_base, "v1/marks/" + Uri.EscapeDataString(id)));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(Pack(mobs), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        ThrowIfFailed(response);
    }

    public async Task<IReadOnlyDictionary<string, RaidBossMark>> DownloadAsync(string id, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(new Uri(_base, "v1/marks?me=" + Uri.EscapeDataString(id)), cancellation).ConfigureAwait(false);
        ThrowIfFailed(response);
        return Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task DeleteAsync(string id, string key, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_base, "v1/marks/" + Uri.EscapeDataString(id)));
        request.Headers.Add("X-Install-Key", key);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            ThrowIfFailed(response);
        }
    }

    public async Task<RaidBossBlockList> DownloadBlockedAsync(CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(new Uri(_base, "v1/marks/blocked"), cancellation).ConfigureAwait(false);
        ThrowIfFailed(response);
        return RaidBossBlockList.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public const string TimersFormat = "EQOverwatchTimers";

    /// <summary>The most boss spells one install sends, and the most gaps per spell.</summary>
    public const int MaxTimers = 3000;
    public const int MaxGaps = 200;

    public static string PackTimers(IReadOnlyCollection<BossTimerGaps> timers) =>
        JsonSerializer.Serialize(new
        {
            format = TimersFormat,
            version = 1,
            timers = timers.Where(t => t.Mob.Length is > 0 and <= 64 && t.Spell.Length is > 0 and <= 64 && t.Gaps.Count > 0)
                .Take(MaxTimers).Select(t => t with { Gaps = t.Gaps.Take(MaxGaps).ToList() }),
        });

    public async Task UploadTimersAsync(string id, string key, IReadOnlyCollection<BossTimerGaps> timers, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_base, "v1/timers/" + Uri.EscapeDataString(id)));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(PackTimers(timers), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        ThrowIfFailed(response);
    }

    public async Task<IReadOnlyList<Services.SharedBossTimer>> DownloadTimersAsync(CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(new Uri(_base, "v1/timers"), cancellation).ConfigureAwait(false);
        ThrowIfFailed(response);
        return ParseTimers(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task DeleteTimersAsync(string id, string key, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_base, "v1/timers/" + Uri.EscapeDataString(id)));
        request.Headers.Add("X-Install-Key", key);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            ThrowIfFailed(response);
        }
    }

    /// <summary>Reads { timers: [{ m, s, r, c, f, n }] }.</summary>
    public static IReadOnlyList<Services.SharedBossTimer> ParseTimers(string json)
    {
        TimersAnswer? answer = JsonSerializer.Deserialize<TimersAnswer>(json, Json);
        return (answer?.Timers ?? new List<TimerRow>())
            .Where(t => !string.IsNullOrEmpty(t.M) && !string.IsNullOrEmpty(t.S) && t.R > 0)
            .Select(t => new Services.SharedBossTimer(t.M!, t.S!, t.R, t.C, t.F, Math.Max(1, t.N)))
            .ToList();
    }

    /// <summary>Reads { mobs: [{ m, n, me }] } into a lookup by mob name (any case).</summary>
    public static IReadOnlyDictionary<string, RaidBossMark> Parse(string json)
    {
        var marks = new Dictionary<string, RaidBossMark>(StringComparer.OrdinalIgnoreCase);
        Answer? answer = JsonSerializer.Deserialize<Answer>(json, Json);
        foreach (RaidBossMark mark in answer?.Mobs ?? new List<RaidBossMark>())
        {
            if (!string.IsNullOrEmpty(mark.Mob) && mark.Installs > 0)
            {
                marks[mark.Mob] = mark;
            }
        }

        return marks;
    }

    private static void ThrowIfFailed(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The raid boss list answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
    }

    private sealed record TimerRow(
        [property: JsonPropertyName("m")] string? M, [property: JsonPropertyName("s")] string? S, [property: JsonPropertyName("r")] int R,
        [property: JsonPropertyName("c")] int C, [property: JsonPropertyName("f")] int F, [property: JsonPropertyName("n")] int N);

    private sealed record TimersAnswer([property: JsonPropertyName("timers")] List<TimerRow>? Timers);

    private sealed record Answer([property: JsonPropertyName("mobs")] List<RaidBossMark>? Mobs);
}
