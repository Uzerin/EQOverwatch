using System.Net.Http;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Sharing.Import;

/// <summary>A share key another app's user pasted in chat: "{NAG:quick-share/OVtf9VzRSjykb1xx}" or "{EQLPT:abc123}".</summary>
public sealed record ForeignShareKey(ForeignApp App, string Id, string Token);

/// <summary>
/// Finds NAG and EQLogParser share keys in a chat line and downloads what they point to from that app's own share server. Nothing is
/// downloaded until the user accepts the offer. (GINA's share server is gone, so its "{GINA:…}" keys cannot be fetched.)
/// </summary>
public static partial class ForeignShareKeys
{
    /// <summary>The most a download may be.</summary>
    public const int MaxBytes = 20 * 1024 * 1024;

    // {NAG:quick-share/OVtf9VzRSjykb1xx} or {NAG:OVtf9VzRSjykb1xx}; {NAG:package/…} and {NAG:p2p/…} are not quick shares.
    [GeneratedRegex(@"\{NAG:(?!package/)(?!p2p/)(?:quick-share/)?(?<id>[A-Za-z0-9_-]{6,64})\}", RegexOptions.CultureInvariant)]
    private static partial Regex NagRegex();

    [GeneratedRegex(@"\{EQLPT:(?<id>[A-Za-z0-9_-]{4,128})\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex EqlpRegex();

    /// <summary>True when the line may hold a key (cheap, no allocation).</summary>
    public static bool MayContain(ReadOnlySpan<char> line) =>
        line.IndexOf("{NAG:", StringComparison.Ordinal) >= 0 || line.IndexOf("{EQLPT:", StringComparison.OrdinalIgnoreCase) >= 0;

    public static IEnumerable<ForeignShareKey> Find(string line)
    {
        foreach (Match m in NagRegex().Matches(line))
        {
            yield return new ForeignShareKey(ForeignApp.Nag, m.Groups["id"].Value, m.Value);
        }

        foreach (Match m in EqlpRegex().Matches(line))
        {
            yield return new ForeignShareKey(ForeignApp.EqLogParser, m.Groups["id"].Value, m.Value);
        }
    }

    /// <summary>The address the key's triggers are downloaded from.</summary>
    public static Uri Address(ForeignShareKey key) => key.App switch
    {
        ForeignApp.Nag => new Uri("http://api.eqnag.com/quick-shares/" + Uri.EscapeDataString(key.Id)),
        ForeignApp.EqLogParser => new Uri("http://share.kizant.net:8080/download/" + Uri.EscapeDataString(key.Id)),
        _ => throw new NotSupportedException("GINA share keys cannot be downloaded."),
    };

    /// <summary>Downloads and reads the triggers a key points to.</summary>
    public static async Task<ForeignTriggerSet> DownloadAsync(HttpClient http, ForeignShareKey key, CancellationToken cancel = default)
    {
        using HttpResponseMessage response = await http.GetAsync(Address(key), HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxBytes)
        {
            throw new InvalidDataException("The shared triggers are too large.");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                throw new InvalidDataException("The shared triggers are too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        byte[] bytes = buffer.ToArray();
        return key.App == ForeignApp.Nag
            ? NagTriggerReader.ReadQuickShare(System.Text.Encoding.UTF8.GetString(bytes), key.Token)
            : EqlpTriggerReader.ReadExport(bytes, key.Token);
    }
}
