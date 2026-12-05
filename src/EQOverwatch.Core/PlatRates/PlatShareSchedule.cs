using System.Globalization;

namespace EQOverwatch.Core.PlatRates;

/// <summary>
/// When to share plat per hour, so an app left open while nobody plays sends nothing: on the first play of each day (and just after
/// midnight while still playing) it uploads and reads at once; while a character plays it reads every hour and uploads every 6 hours,
/// only for the servers played on since the last upload and only when a zone's best day changed.
/// </summary>
public sealed class PlatShareSchedule
{
    public static readonly TimeSpan ReadEvery = TimeSpan.FromHours(1);
    public static readonly TimeSpan UploadEvery = TimeSpan.FromHours(6);

    private readonly HashSet<string> _played = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _uploaded = new(StringComparer.OrdinalIgnoreCase);
    private DateOnly? _day;
    private DateTime _nextRead;
    private DateTime _nextUpload;

    /// <summary>What is due now, given the servers with an active character and the local date.</summary>
    public (bool Read, IReadOnlyList<string> Upload) Due(DateTime nowUtc, DateOnly today, IReadOnlyCollection<string> activeServers)
    {
        foreach (string server in activeServers)
        {
            _played.Add(server);
        }

        if (activeServers.Count == 0)
        {
            return (false, Array.Empty<string>());
        }

        bool newDay = _day != today;
        _day = today;
        bool read = newDay || nowUtc >= _nextRead;
        if (read)
        {
            _nextRead = nowUtc + ReadEvery;
        }

        if (!newDay && nowUtc < _nextUpload)
        {
            return (read, Array.Empty<string>());
        }

        _nextUpload = nowUtc + UploadEvery;
        var upload = _played.Order(StringComparer.OrdinalIgnoreCase).ToList();
        _played.Clear();
        return (read, upload);
    }

    /// <summary>Whether these rates differ from the last ones uploaded for the server.</summary>
    public bool Changed(string server, IReadOnlyList<PlatZoneRate> best) =>
        !_uploaded.TryGetValue(server, out string? last) || last != Signature(best);

    /// <summary>Remembers what was uploaded for the server.</summary>
    public void Uploaded(string server, IReadOnlyList<PlatZoneRate> best) => _uploaded[server] = Signature(best);

    // what the service receives: zone, whole plat per hour and hours to one decimal
    private static string Signature(IReadOnlyList<PlatZoneRate> best) => string.Join('\n', best
        .OrderBy(r => r.Zone, StringComparer.OrdinalIgnoreCase)
        .Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Zone}|{(long)Math.Round(r.PlatPerHour)}|{Math.Round(r.Hours, 1)}")));
}
