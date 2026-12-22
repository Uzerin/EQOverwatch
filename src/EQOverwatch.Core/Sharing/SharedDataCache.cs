using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EQOverwatch.Core.Sharing;

/// <summary>
/// When shared data may be downloaded: only while a sync is open (the app opened after a character was played, every hour while
/// playing, or Check now). Outside it the app shows what it downloaded last.
/// </summary>
public sealed class SharedSyncGate
{
    private long _openUntilTicks;

    public SharedSyncGate(Func<DateTime>? clock = null) => Clock = clock ?? (() => DateTime.UtcNow);

    public Func<DateTime> Clock { get; }

    /// <summary>Lets downloads reach the service for <paramref name="length"/>.</summary>
    public void Open(TimeSpan length) => Interlocked.Exchange(ref _openUntilTicks, (Clock() + length).Ticks);

    public void Close() => Interlocked.Exchange(ref _openUntilTicks, 0);

    public bool IsOpen => Clock().Ticks < Interlocked.Read(ref _openUntilTicks);
}

/// <summary>
/// Keeps the last answer to each shared data download (Server First, the class ranking, leveling, mob stats, plat, Gates, the raid boss
/// marks and the player counts) on disk. While the <see cref="SharedSyncGate"/> is closed a download is answered from that copy without
/// reaching the service; one never downloaded before still goes out. Uploads and everything else pass straight through.
/// </summary>
public sealed class SharedDataCacheHandler : DelegatingHandler
{
    private static readonly string[] Exact = { "v1/stats", "v1/sharing", "v1/community", "v1/merged", "v1/ranking", "v1/marks" };
    private static readonly string[] Prefixes = { "v1/leveling/", "v1/firsts/", "v1/mobs/", "v1/ranking/", "v1/gates/", "v1/plat/", "v1/hotzones/" };

    private readonly SharedSyncGate _gate;
    private readonly string _folder;

    public SharedDataCacheHandler(SharedSyncGate gate, string folder, HttpMessageHandler inner)
        : base(inner)
    {
        _gate = gate;
        _folder = folder;
    }

    /// <summary>True for the shared data downloads kept on disk.</summary>
    public static bool IsShared(Uri uri)
    {
        string path = uri.AbsolutePath.TrimStart('/');
        return Exact.Any(e => path.Equals(e, StringComparison.OrdinalIgnoreCase))
               || Prefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri is not { } uri || !IsShared(uri))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        string file = Path.Combine(_folder, Key(uri) + ".json");
        if (!_gate.IsOpen && Read(file) is { } kept)
        {
            return kept;
        }

        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException) when (Read(file) is not null)
        {
            return Read(file)!; // offline: the last copy
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            return response;
        }

        byte[] body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var saved = new Saved(
            response.Headers.Where(h => h.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase)).ToDictionary(h => h.Key, h => h.Value.ToArray()),
            response.Content.Headers.ToDictionary(h => h.Key, h => h.Value.ToArray()),
            Convert.ToBase64String(body));
        try
        {
            Directory.CreateDirectory(_folder);
            string temp = file + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(saved), cancellationToken).ConfigureAwait(false);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not kept this time
        }

        HttpResponseMessage fresh = Build(saved, body);
        fresh.RequestMessage = request;
        response.Dispose();
        return fresh;
    }

    private static string Key(Uri uri) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.PathAndQuery.ToLowerInvariant())))[..32];

    private static HttpResponseMessage? Read(string file)
    {
        try
        {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) is not { } saved)
            {
                return null;
            }

            return Build(saved, Convert.FromBase64String(saved.Body));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            return null;
        }
    }

    private static HttpResponseMessage Build(Saved saved, byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        foreach (KeyValuePair<string, string[]> h in saved.Headers ?? new())
        {
            response.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        foreach (KeyValuePair<string, string[]> h in saved.ContentHeaders ?? new())
        {
            if (!h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                response.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
        }

        return response;
    }

    private sealed record Saved(Dictionary<string, string[]>? Headers, Dictionary<string, string[]>? ContentHeaders, string Body);
}

/// <summary>When the app syncs shared data (pure, for tests).</summary>
public static class SharedSyncRules
{
    /// <summary>Shared data syncs at most this often while a character plays.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>
    /// On open, shared data downloads the very first time, after a session in which a character was played, or when a log grew while the
    /// app was closed.
    /// </summary>
    public static bool DownloadOnOpen(bool firstOpen, bool playedLastSession, bool logsGrew) => firstOpen || playedLastSession || logsGrew;

    /// <summary>While open: a sync every hour, only when a character was played since the last one.</summary>
    public static bool SyncDue(DateTime nowUtc, DateTime lastSyncUtc, bool playedSinceLastSync) => playedSinceLastSync && nowUtc - lastSyncUtc >= Every;

    /// <summary>On close: an upload when a character was played since the last upload (with the app or without it), or the last one failed.</summary>
    public static bool UploadOnClose(bool playedSinceLastUpload, bool playedBeforeOpen, bool uploadPending) => playedSinceLastUpload || playedBeforeOpen || uploadPending;

    /// <summary>True when a log grew, shrank (started again) or is new since the sizes kept at the last close.</summary>
    public static bool LogsChanged(IReadOnlyDictionary<string, long> atClose, IReadOnlyDictionary<string, long> now) =>
        now.Any(log => !atClose.TryGetValue(log.Key, out long before) || before != log.Value);
}
