using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EQOverwatch.Core.Characters;

/// <summary>
/// Phone item search: the phone page on the shared drops service searches everyone's shared drops, and (when switched on) the
/// items on your own characters, which only the holder of your private phone link can read.
/// </summary>
public static class PhoneItems
{
    public const string Format = "EQOverwatchItems";

    /// <summary>"https://…/items#s=frostreaver&amp;k=…": the server and key go after "#", so the page request does not send them.</summary>
    public static string Link(string? server, string? phoneKey, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        string root = address.EndsWith('/') ? address : address + "/";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(server))
        {
            parts.Add("s=" + Uri.EscapeDataString(server.Trim().ToLowerInvariant()));
        }

        if (!string.IsNullOrEmpty(phoneKey))
        {
            parts.Add("k=" + Uri.EscapeDataString(phoneKey));
        }

        return root + "items" + (parts.Count > 0 ? "#" + string.Join("&", parts) : string.Empty);
    }

    /// <summary>A new random phone key (32 URL-safe characters).</summary>
    public static string NewKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');

    /// <summary>The JSON the phone page reads: { format, version, rows: [[server, character, where, item, count]] }.</summary>
    public static string Json(IEnumerable<(string Server, ItemHit Hit)> items)
    {
        var rows = items.Select(i => new object[] { i.Server.ToLowerInvariant(), i.Hit.Character, i.Hit.Where, i.Hit.Item, i.Hit.Count }).ToList();
        return JsonSerializer.Serialize(new { format = Format, version = 1, rows });
    }

    public static byte[] Gzip(string json)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            gzip.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    /// <summary>A short fingerprint of the list, so an unchanged list is not uploaded again.</summary>
    public static string Fingerprint(string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)), 0, 12).ToLowerInvariant();
}

/// <summary>The phone page's store of your items (the drops worker's /v1/phone endpoints).</summary>
public interface IPhoneItemsService
{
    /// <summary>Replaces this install's item list. False when the service says it was uploaded a moment ago.</summary>
    Task<bool> UploadAsync(string id, string key, string phoneKey, byte[] gzip, CancellationToken cancellation = default);

    /// <summary>Takes this install's item list down.</summary>
    Task DeleteAsync(string id, string key, CancellationToken cancellation = default);
}

public sealed class HttpPhoneItemsService : IPhoneItemsService
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpPhoneItemsService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(address.EndsWith('/') ? address : address + "/");
    }

    private Uri Address(string id) => new(_base, "v1/phone/" + Uri.EscapeDataString(id));

    public async Task<bool> UploadAsync(string id, string key, string phoneKey, byte[] gzip, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, Address(id));
        request.Headers.Add("X-Install-Key", key);
        request.Headers.Add("X-Phone-Key", phoneKey);
        request.Content = new ByteArrayContent(gzip);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/gzip");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        return true;
    }

    public async Task DeleteAsync(string id, string key, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Address(id));
        request.Headers.Add("X-Install-Key", key);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            await ThrowIfFailed(response, cancellation).ConfigureAwait(false);
        }
    }

    private static async Task ThrowIfFailed(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string message = string.Create(CultureInfo.InvariantCulture, $"The phone item service answered {(int)response.StatusCode}.");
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
