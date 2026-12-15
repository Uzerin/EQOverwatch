using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace EQOverwatch.Core.RaidLink;

/// <summary>A linked character the server has seen in the last 10 minutes: its sealed name (only apps with the key can read it).</summary>
public sealed record RaidLinkMemberSeen(string Member, string SealedName);

/// <summary>A report waiting on the server: its number in the room and its sealed bytes.</summary>
public sealed record RaidLinkSealedReport(long Seq, byte[] Data);

/// <summary>What one exchange with the server returned: who is connected, the reports after the asked-for number, and the newest number.</summary>
public sealed record RaidLinkExchange(IReadOnlyList<RaidLinkMemberSeen> Members, IReadOnlyList<RaidLinkSealedReport> Reports, long Next);

/// <summary>One call to the Overwatch server's Raid Link room: checks the linked characters in, sends a report, and fetches new ones.</summary>
public interface IRaidLinkClient
{
    /// <summary>Null result: the server could not be reached or refused (the reason in <paramref name="problem"/>).</summary>
    Task<RaidLinkExchange?> ExchangeAsync(
        string room,
        string installId,
        string installKey,
        IReadOnlyList<(string Member, string SealedName)> members,
        IReadOnlyList<string> left,
        byte[]? report,
        long since,
        Action<string>? problem = null,
        CancellationToken cancellation = default);
}

public sealed class HttpRaidLinkClient : IRaidLinkClient
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpRaidLinkClient(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    public async Task<RaidLinkExchange?> ExchangeAsync(
        string room,
        string installId,
        string installKey,
        IReadOnlyList<(string Member, string SealedName)> members,
        IReadOnlyList<string> left,
        byte[]? report,
        long since,
        Action<string>? problem = null,
        CancellationToken cancellation = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = installId,
            ["members"] = members.Select(m => new Dictionary<string, string> { ["m"] = m.Member, ["n"] = m.SealedName }).ToList(),
            ["left"] = left,
            ["since"] = since,
        };
        if (report is { Length: > 0 })
        {
            body["report"] = Convert.ToBase64String(report);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "v1/raidlink/" + Uri.EscapeDataString(room)))
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Install-Key", installKey);
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                problem?.Invoke(Reason(text, response.StatusCode));
                return null;
            }

            return Parse(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            problem?.Invoke("the Overwatch server could not be reached");
            return null;
        }
    }

    /// <summary>The server's answer: <c>{"members":[{"m","n"}],"reports":[{"s","d"}],"next":12}</c>.</summary>
    public static RaidLinkExchange? Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        var members = new List<RaidLinkMemberSeen>();
        if (root.TryGetProperty("members", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement m in list.EnumerateArray())
            {
                if (m.TryGetProperty("m", out JsonElement id) && m.TryGetProperty("n", out JsonElement name)
                    && id.GetString() is { Length: > 0 } member && name.GetString() is { Length: > 0 } sealedName)
                {
                    members.Add(new RaidLinkMemberSeen(member, sealedName));
                }
            }
        }

        var reports = new List<RaidLinkSealedReport>();
        if (root.TryGetProperty("reports", out JsonElement sent) && sent.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement r in sent.EnumerateArray())
            {
                if (r.TryGetProperty("s", out JsonElement seq) && seq.TryGetInt64(out long number)
                    && r.TryGetProperty("d", out JsonElement data) && data.GetString() is { Length: > 0 } text)
                {
                    try
                    {
                        reports.Add(new RaidLinkSealedReport(number, Convert.FromBase64String(text)));
                    }
                    catch (FormatException)
                    {
                    }
                }
            }
        }

        long next = root.TryGetProperty("next", out JsonElement n) && n.TryGetInt64(out long value) ? value : 0;
        return new RaidLinkExchange(members, reports, next);
    }

    private static string Reason(string text, HttpStatusCode status)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out JsonElement error) && error.GetString() is { Length: > 0 } message)
            {
                return message;
            }
        }
        catch (JsonException)
        {
        }

        return "the Overwatch server answered " + ((int)status).ToString(CultureInfo.InvariantCulture);
    }
}
