using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Sharing;

/// <summary>
/// A sharing error waiting to be reported: what failed (Drops, Leveling …), the reply code when there was one, the message with names and
/// paths taken out, the version and edition that were running when it happened, when it first happened (Unix seconds) and how often.
/// </summary>
public sealed record SharingError(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("status")] int Status,
    [property: JsonPropertyName("msg")] string Message,
    [property: JsonPropertyName("v")] string Version,
    [property: JsonPropertyName("e")] string Edition,
    [property: JsonPropertyName("t")] long Time,
    [property: JsonPropertyName("n")] int Count,
    [property: JsonPropertyName("req")] string? Request = null,
    [property: JsonPropertyName("d")] string? Detail = null);

/// <summary>Sends sharing errors to the service.</summary>
public interface ISharingErrorService
{
    /// <summary>True when the service took them.</summary>
    Task<bool> SendAsync(string id, IReadOnlyList<SharingError> errors, CancellationToken cancellation = default);
}

/// <summary>The sharing service's v1/errors endpoint.</summary>
public sealed class HttpSharingErrorService : ISharingErrorService
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpSharingErrorService(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http;
        _base = new Uri(address);
    }

    public async Task<bool> SendAsync(string id, IReadOnlyList<SharingError> errors, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await _http.PostAsJsonAsync(new Uri(_base, "v1/errors"), new { id, reports = errors }, cancellation)
            .ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }
}

/// <summary>
/// Keeps sharing errors until they are reported (sharingerrors.json), and writes each one to sharing.log (last 30 days) in the app's
/// folder. The same error again (same kind, code, message and version) adds to its count. It has its own random id, not the sharing one.
/// </summary>
public sealed class SharingErrorStore
{
    public const int MaxPending = 50;
    private static readonly TimeSpan KeepLog = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly object _gate = new();
    private readonly List<SharingError> _pending = new();
    private string? _path;
    private string? _logPath;

    /// <summary>This store's id for the service (random, made once).</summary>
    public string Id { get; private set; } = NewId();

    public void SetStoragePath(string folder)
    {
        lock (_gate)
        {
            _path = Path.Combine(folder, "sharingerrors.json");
            _logPath = Path.Combine(folder, "sharing.log");
            try
            {
                if (File.Exists(_path) && JsonSerializer.Deserialize<FileData>(File.ReadAllText(_path)) is { } data)
                {
                    if (data.Id is { Length: >= 16 })
                    {
                        Id = data.Id;
                    }

                    _pending.Clear();
                    _pending.AddRange((data.Pending ?? new List<SharingError>()).Take(MaxPending));
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // a damaged file starts over
            }

            TrimLog(DateTime.UtcNow);
        }
    }

    /// <summary>The errors not reported yet.</summary>
    public IReadOnlyList<SharingError> Pending()
    {
        lock (_gate)
        {
            return _pending.ToList();
        }
    }

    /// <summary>Notes an error (the message is cleaned first); returns the cleaned message.</summary>
    public string Add(string kind, string message, IEnumerable<string> names, string version, string edition, DateTime utc,
        int status = -1, string? request = null, string? detail = null)
    {
        string clean = Clean(message, names);
        string? cleanDetail = string.IsNullOrWhiteSpace(detail) ? null : Clean(detail, names);
        if (cleanDetail is { Length: > 200 })
        {
            cleanDetail = cleanDetail[..200];
        }
        if (status < 0)
        {
            status = StatusOf(message);
        }
        long t = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        lock (_gate)
        {
            int i = _pending.FindIndex(e => e.Kind == kind && e.Status == status && e.Message == clean && e.Version == version
                && e.Request == request && e.Detail == cleanDetail);
            if (i >= 0)
            {
                _pending[i] = _pending[i] with { Count = Math.Min(1000, _pending[i].Count + 1) };
            }
            else if (_pending.Count < MaxPending)
            {
                _pending.Add(new SharingError(kind, status, clean, version, edition, t, 1, request, cleanDetail));
            }

            Save();
            AppendLog(utc, $"{kind}: {clean}" + (status > 0 ? $" ({status.ToString(CultureInfo.InvariantCulture)})" : string.Empty)
                + (request is null ? string.Empty : $" [{request}]") + (cleanDetail is null ? string.Empty : $" — {cleanDetail}") + $" · v{version.TrimStart('v')}");
        }

        return clean;
    }

    /// <summary>Forgets errors the service took.</summary>
    public void Sent(IReadOnlyList<SharingError> sent)
    {
        lock (_gate)
        {
            foreach (SharingError e in sent)
            {
                int i = _pending.FindIndex(p => p.Kind == e.Kind && p.Status == e.Status && p.Message == e.Message && p.Version == e.Version
                    && p.Request == e.Request && p.Detail == e.Detail);
                if (i < 0)
                {
                    continue;
                }

                int left = _pending[i].Count - e.Count; // errors added while it was being sent stay
                if (left > 0)
                {
                    _pending[i] = _pending[i] with { Count = left };
                }
                else
                {
                    _pending.RemoveAt(i);
                }
            }

            Save();
        }
    }

    private static readonly Regex WindowsPath = new(@"[A-Za-z]:\\[^\s""'<>|]*", RegexOptions.Compiled);
    private static readonly Regex SharePath = new(@"\\\\[^\s""'<>|]+", RegexOptions.Compiled);
    private static readonly Regex Token = new(@"\b[A-Za-z0-9_-]{24,}\b", RegexOptions.Compiled);
    private static readonly Regex Status = new(@"\b([45]\d\d)\b", RegexOptions.Compiled);

    /// <summary>The message without file paths, long ids or keys, or any of <paramref name="names"/> (your characters), and at most 300 characters.</summary>
    public static string Clean(string message, IEnumerable<string> names)
    {
        string s = (message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        s = WindowsPath.Replace(s, "<path>");
        s = SharePath.Replace(s, "<path>");
        s = Token.Replace(s, "<id>");
        foreach (string name in names.Where(n => n.Length >= 3).OrderByDescending(n => n.Length))
        {
            s = Regex.Replace(s, @"\b" + Regex.Escape(name) + @"\b", "<name>", RegexOptions.IgnoreCase);
        }

        return s.Length > 300 ? s[..300] : s;
    }

    /// <summary>The HTTP reply code in a message ("… 500 (Internal Server Error)"), or 0.</summary>
    public static int StatusOf(string message) =>
        Status.Match(message ?? string.Empty) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(new FileData { Id = Id, Pending = _pending }, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; saved next time
        }
    }

    private void AppendLog(DateTime utc, string line)
    {
        if (_logPath is null)
        {
            return;
        }

        try
        {
            File.AppendAllText(_logPath, utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z  " + line + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void TrimLog(DateTime nowUtc)
    {
        if (_logPath is null || !File.Exists(_logPath))
        {
            return;
        }

        try
        {
            string cutoff = (nowUtc - KeepLog).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string[] lines = File.ReadAllLines(_logPath);
            string[] keep = lines.Where(l => l.Length >= 19 && string.CompareOrdinal(l[..19], cutoff) >= 0).ToArray();
            if (keep.Length != lines.Length)
            {
                File.WriteAllLines(_logPath, keep, Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string NewId() => Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant();

    private sealed class FileData
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("pending")]
        public List<SharingError>? Pending { get; set; }
    }
}
