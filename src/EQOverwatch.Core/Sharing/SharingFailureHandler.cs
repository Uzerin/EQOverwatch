using System.Net;
using System.Text.Json;

namespace EQOverwatch.Core.Sharing;

/// <summary>
/// A server error or a failed connection on a sharing call, with what is needed to troubleshoot it: the request ("GET mobs/frostreaver",
/// no ids), the reply code (0: no reply) and the server's own error text. The message is what the app shows, as before.
/// </summary>
public sealed class SharingServerException : HttpRequestException
{
    public SharingServerException(string message, HttpStatusCode? status, string request, string? detail, Exception? inner = null)
        : base(message, inner, status)
    {
        Request = request;
        Detail = detail;
    }

    public string Request { get; }

    public string? Detail { get; }
}

/// <summary>
/// Sits in front of the sharing calls: a server error (5xx) or a failed connection becomes a <see cref="SharingServerException"/>, so the
/// error report says which call failed and why. Other answers go on to the caller unchanged.
/// </summary>
public sealed class SharingFailureHandler : DelegatingHandler
{
    public SharingFailureHandler(HttpMessageHandler inner)
        : base(inner)
    {
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string what = Describe(request);
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex is not SharingServerException)
        {
            throw new SharingServerException(ex.Message, ex.StatusCode, what, ex.InnerException?.Message ?? ex.Message, ex);
        }

        if ((int)response.StatusCode < 500)
        {
            return response;
        }

        string message = $"The sharing service answered {(int)response.StatusCode}.";
        string? detail = null;
        try
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String && error.GetString() is { Length: > 0 } text)
                {
                    message = text;
                }

                if (doc.RootElement.TryGetProperty("detail", out JsonElement d) && d.ValueKind == JsonValueKind.String)
                {
                    detail = d.GetString();
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        {
            // not the service's JSON (a Cloudflare page): the code says enough
        }

        HttpStatusCode status = response.StatusCode;
        response.Dispose();
        throw new SharingServerException(message, status, what, detail);
    }

    /// <summary>"GET mobs/frostreaver": the method and the two path parts after v1 (never ids, keys or the query).</summary>
    public static string Describe(HttpRequestMessage request)
    {
        string[] parts = (request.RequestUri?.AbsolutePath ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> keep = parts.SkipWhile(p => p == "v1").Select(Uri.UnescapeDataString)
            .Where(p => !(p.Length >= 16 && p.All(char.IsAsciiLetterOrDigit))).Take(2)
            .Select(p => p.Length > 30 ? p[..30] : p);
        return $"{request.Method.Method} {string.Join('/', keep)}".Trim();
    }
}
