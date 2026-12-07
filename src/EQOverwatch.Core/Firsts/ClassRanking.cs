using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;

namespace EQOverwatch.Core.Firsts;

/// <summary>
/// One of your own characters on one raid boss kill, sent to the Server Class Ranking (only when you chose to take part): name, class,
/// boss, zone, the boss's expansion, the start (Unix seconds, UTC), the length, its damage and the damage the raid did to the boss.
/// </summary>
public sealed record RankingKill(
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("c")] string Class,
    [property: JsonPropertyName("m")] string Mob,
    [property: JsonPropertyName("z")] string Zone,
    [property: JsonPropertyName("x")] int Expansion,
    [property: JsonPropertyName("s")] long Start,
    [property: JsonPropertyName("l")] double Seconds,
    [property: JsonPropertyName("d")] long Damage,
    [property: JsonPropertyName("w")] long Seen);

/// <summary>A player's best single kill in the ranking: the boss, its SDPS, and whether another install logged the same fight.</summary>
public sealed record RankingBestFight(
    [property: JsonPropertyName("m")] string Mob,
    [property: JsonPropertyName("d")] double Sdps,
    [property: JsonPropertyName("v")] int Verified);

/// <summary>
/// A player in the ranking: the score (null with fewer than 3 bosses), the overall SDPS (all damage over all fight time), the bosses
/// counted, the best fight, and the rank by score and by best fight (0 when not ranked that way).
/// </summary>
public sealed record RankingPlayer(
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("s")] double? Score,
    [property: JsonPropertyName("o")] double OverallSdps,
    [property: JsonPropertyName("k")] int Bosses,
    [property: JsonPropertyName("b")] RankingBestFight? Best,
    [property: JsonPropertyName("v")] int Verified,
    [property: JsonPropertyName("me")] int Me,
    [property: JsonPropertyName("rs")] int ScoreRank,
    [property: JsonPropertyName("rf")] int FightRank)
{
    /// <summary>The player's server (only in the All servers ranking).</summary>
    [JsonPropertyName("sv")]
    public string? Server { get; init; }
}

/// <summary>One server in a class's All servers summary: its scored players of the class and their average score.</summary>
public sealed record RankingServerSummary(
    [property: JsonPropertyName("sv")] string Server,
    [property: JsonPropertyName("p")] int Players,
    [property: JsonPropertyName("a")] double AverageScore);

/// <summary>One class in the ranking: how many players it has and the rows sent (the 10 best each way and your own characters).</summary>
public sealed record RankingClass(
    [property: JsonPropertyName("c")] string Class,
    [property: JsonPropertyName("players")] int Players,
    [property: JsonPropertyName("rows")] IReadOnlyList<RankingPlayer> Rows)
{
    /// <summary>Each server with 5 or more scored players of the class (only in the All servers ranking).</summary>
    [JsonPropertyName("servers")]
    public IReadOnlyList<RankingServerSummary>? Servers { get; init; }
}

/// <summary>A server's ranking for one expansion, and the expansions that have one.</summary>
public sealed record RankingBoard(
    [property: JsonPropertyName("x")] int Expansion,
    [property: JsonPropertyName("expansions")] IReadOnlyList<int> Expansions,
    [property: JsonPropertyName("classes")] IReadOnlyList<RankingClass> Classes,
    [property: JsonPropertyName("updated")] long Updated)
{
    public static RankingBoard Empty { get; } = new(0, Array.Empty<int>(), Array.Empty<RankingClass>(), 0);
}

/// <summary>Which kills go to the Server Class Ranking.</summary>
public static class ClassRankingRules
{
    /// <summary>The service's name for the ranking of every server together.</summary>
    public const string AllServers = "all";

    /// <summary>Fights shorter than this don't count (the service checks it too).</summary>
    public const double MinSeconds = 120;

    /// <summary>
    /// The kills of <paramref name="names"/> (your own characters) in a finished raid boss fight, when the boss's
    /// <paramref name="expansion"/> is the server's newest (<paramref name="newest"/>). Pets and characters without a known class are
    /// left out. <paramref name="fight"/> must carry classes.
    /// </summary>
    public static IReadOnlyList<RankingKill> Build(EncounterSnapshot fight, IEnumerable<string> names, string zone, int? expansion, int? newest)
    {
        if (fight.IsActive || !fight.Killed || expansion is not { } x || newest is not { } n || x != n || fight.DurationSeconds < MinSeconds)
        {
            return Array.Empty<RankingKill>();
        }

        var mine = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        long start = new DateTimeOffset(DateTime.SpecifyKind(fight.StartTime, DateTimeKind.Local)).ToUnixTimeSeconds();
        double seconds = Math.Round(fight.DurationSeconds, 1);
        return fight.Participants
            .Where(p => mine.Contains(p.Name) && p.TotalDamage > 0 && p.Class.Length > 0 && !p.Class.Equals("Pet", StringComparison.OrdinalIgnoreCase)
                        && PlayerNameHeuristic.CouldBePlayer(p.Name))
            .Select(p => new RankingKill(p.Name, p.Class, fight.TargetName, zone, x, start, seconds, p.TotalDamage, Math.Max(fight.TotalDamage, p.TotalDamage)))
            .ToList();
    }
}

/// <summary>The Server Class Ranking service (the drops worker's /v1/ranking endpoints).</summary>
public interface IClassRankingService
{
    /// <summary>Sends your own characters' kills. False when the service says too many were sent today.</summary>
    Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<RankingKill> kills, CancellationToken cancellation = default);

    /// <summary>
    /// The ranking on <paramref name="server"/> (<see cref="ClassRankingRules.AllServers"/>: every server together) for
    /// <paramref name="expansion"/> (0: the newest); <paramref name="id"/> marks yours.
    /// </summary>
    Task<RankingBoard> DownloadAsync(string server, int expansion, string id, CancellationToken cancellation = default);

    /// <summary>Takes this install's characters out of the ranking on <paramref name="server"/>.</summary>
    Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default);
}

public sealed class HttpClassRankingService : IClassRankingService
{
    public const string Format = "EQOverwatchRanking";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpClassRankingService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    private Uri Address(string server, string? id = null) =>
        new(_base, $"v1/ranking/{Uri.EscapeDataString(server.ToLowerInvariant())}" + (id is null ? string.Empty : "/" + Uri.EscapeDataString(id)));

    public static string Pack(IReadOnlyList<RankingKill> kills) => JsonSerializer.Serialize(new { format = Format, version = 1, kills });

    public async Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<RankingKill> kills, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, Address(server, id));
        request.Headers.Add("X-Install-Key", key);
        request.Content = new StringContent(Pack(kills), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return true;
    }

    public async Task<RankingBoard> DownloadAsync(string server, int expansion, string id, CancellationToken cancellation = default)
    {
        var address = new Uri(Address(server) + "?x=" + expansion.ToString(CultureInfo.InvariantCulture) + "&me=" + Uri.EscapeDataString(id));
        using HttpResponseMessage response = await _http.GetAsync(address, cancellation).ConfigureAwait(false);
        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
    }

    public async Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Address(server, id));
        request.Headers.Add("X-Install-Key", key);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the service's answer: { x, expansions, classes: [{ c, players, rows }], updated }.</summary>
    public static RankingBoard Parse(string json)
    {
        RankingBoard? board = JsonSerializer.Deserialize<RankingBoard>(json, Json);
        if (board is null)
        {
            return RankingBoard.Empty;
        }

        return board with
        {
            Expansions = board.Expansions ?? Array.Empty<int>(),
            Classes = (board.Classes ?? Array.Empty<RankingClass>()).Where(c => !string.IsNullOrEmpty(c.Class))
                .Select(c => c with
                {
                    Rows = (c.Rows ?? Array.Empty<RankingPlayer>()).Where(r => !string.IsNullOrEmpty(r.Name)).ToList(),
                    Servers = (c.Servers ?? Array.Empty<RankingServerSummary>()).Where(s => !string.IsNullOrEmpty(s.Server)).ToList(),
                }).ToList(),
        };
    }

    private static async Task ThrowIfFailed(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string message = $"The ranking service answered {(int)response.StatusCode}.";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("error", out JsonElement error) && error.GetString() is { Length: > 0 } text)
            {
                message = text;
            }
        }
        catch (JsonException)
        {
        }

        throw new HttpRequestException(message, null, response.StatusCode);
    }
}
