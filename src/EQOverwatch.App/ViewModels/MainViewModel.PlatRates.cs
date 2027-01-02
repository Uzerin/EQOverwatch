using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.PlatRates;

namespace EQOverwatch.App.ViewModels;

/// <summary>A row of Progress, Plat Per Hour: your rate in a zone (outside raids) and the best rate other players shared for it.</summary>
public sealed record PlatZoneRow(string Zone, string PlatPerHour, string Hours, string Potential);

// Progress, Plat Per Hour: plat per hour by zone outside raids, from coin (a group split counts for the whole group) and loot later sold
// to merchants, plus the highest rate other players shared for each zone ("potential").
public partial class MainViewModel
{
    public const string AllPlatCharacters = "All characters";

    public static readonly TimeSpan PlatScanEvery = TimeSpan.FromMinutes(2);

    private readonly PlatRateStore _plat = new();
    private readonly PlatShareSchedule _platSchedule = new();
    private readonly Dictionary<string, IReadOnlyDictionary<string, double>> _sharedPlat = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _nextPlatScan = DateTime.MinValue;

    /// <summary>A shared data sync asked for everyone's plat rates.</summary>
    private bool _platReadDue;
    private bool _platBusy;
    private string _platShownKey = string.Empty;

    /// <summary>The plat per hour read from the logs (tests feed it lines).</summary>
    public PlatRateStore PlatRates => _plat;

    /// <summary>The last read of the logs for plat per hour, for tests.</summary>
    public Task PlatTask { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    private IReadOnlyList<PlatZoneRow> _platZoneRows = Array.Empty<PlatZoneRow>();

    [ObservableProperty]
    private IReadOnlyList<string> _platCharacters = new[] { AllPlatCharacters };

    [ObservableProperty]
    private string _selectedPlatCharacter = AllPlatCharacters;

    [ObservableProperty]
    private string _platStatus = string.Empty;

    partial void OnSelectedPlatCharacterChanged(string value) => ShowPlat(force: true);

    private void InitializePlat()
    {
        if (_dataDirectory is not null)
        {
            _plat.SetStoragePath(Path.Combine(_dataDirectory, "plat.json"));
        }
    }

    private long _platGrowth = long.MinValue;

    private void TickPlat(DateTime nowUtc)
    {
        if (!_platBusy && nowUtc >= _nextPlatScan)
        {
            _nextPlatScan = nowUtc + PlatScanEvery;
            if (LogsGrew(ref _platGrowth, Logs.Count))
            {
                var logs = Logs.Where(l => !string.IsNullOrEmpty(l.FilePath)).Select(l => (l.FilePath, l.CharacterName, l.ServerName)).ToList();
                PlatTask = ScanPlatAsync(logs);
            }
        }

        if (_resourceService is not null && !_platBusy && _plat.Version > 0)
        {
            // only while a character plays: at once on the first play of the day, then hourly reads and 6-hourly uploads
            var active = Logs.Where(l => l.ServerName.Length > 0 && _pipeline.Activity.IsActive(l.CharacterName, l.ServerName, nowUtc))
                .Select(l => l.ServerName.ToLowerInvariant()).Distinct().ToList();
            (bool read, IReadOnlyList<string> upload) = _platSchedule.Due(nowUtc, DateOnly.FromDateTime(DateTime.Now), active);
            if (_platReadDue)
            {
                read = true; // a shared data sync: everyone's rates come in now
                _platReadDue = false;
            }

            if (read || upload.Count > 0)
            {
                PlatShareTask = SharePlatAsync(read, upload);
            }
        }

        ShowPlat(force: false);
    }

    /// <summary>Reads what is new in every log for plat per hour (also called by tests).</summary>
    public async Task ScanPlatAsync(IReadOnlyList<(string Path, string Character, string Server)> logs)
    {
        _platBusy = true;
        try
        {
            await Task.Run(() => _plat.Scan(logs));
        }
        finally
        {
            _platBusy = false;
        }
    }

    /// <summary>The last share of plat per hour, for tests.</summary>
    public Task PlatShareTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Uploads each zone's best day for the servers played on (when sharing is on and something changed) and, when asked, reads
    /// everyone's best rates for every server with hunting.
    /// </summary>
    private async Task SharePlatAsync(bool read, IReadOnlyList<string> upload)
    {
        if (_resourceService is not { } service)
        {
            return;
        }

        foreach (string server in upload)
        {
            try
            {
                IReadOnlyList<PlatZoneRate> best = _plat.BestDays(server);
                if (ShareMyMobStats && best.Count > 0 && _platSchedule.Changed(server, best))
                {
                    EnsureAnonymousId();
                    if (AnonymousId.Length > 0 && AnonymousKey.Length > 0)
                    {
                        await service.UploadPlatAsync(server, AnonymousId, AnonymousKey, best);
                        _platSchedule.Uploaded(server, best);
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // tried again at the next upload
            }
        }

        foreach (string server in read && UseSharedMobStats ? _plat.Servers() : Array.Empty<string>())
        {
            try
            {
                if (await service.PlatAsync(server) is { } all)
                {
                    _sharedPlat[server] = all;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // tried again next time
            }
        }

        _platShownKey = string.Empty;
    }

    /// <summary>Everyone's best rate per zone (tests set it).</summary>
    public void SetSharedPlat(string server, IReadOnlyDictionary<string, double> rates)
    {
        _sharedPlat[server] = rates;
        ShowPlat(force: true);
    }

    /// <summary>The rows for a character (or all) on a server (or all), and the best shared rate per zone.</summary>
    public (IReadOnlyList<PlatZoneRate> Mine, IReadOnlyDictionary<string, double> Potential) PlatData(string? character, string? server, DateOnly? from)
    {
        IReadOnlyList<PlatZoneRate> mine = _plat.Rates(character, server, from);
        var potential = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach ((string s, IReadOnlyDictionary<string, double> rates) in _sharedPlat)
        {
            if (server is not null && !s.Equals(server, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach ((string zone, double rate) in rates)
            {
                potential[zone] = Math.Max(potential.GetValueOrDefault(zone), rate);
            }
        }

        return (mine, potential);
    }

    /// <summary>The phone view's Plat per hour list (all time): who ("" for all).</summary>
    private object PhonePlat(IReadOnlyDictionary<string, string> query)
    {
        string? server = ToolsServerFilter;
        string? who = query.GetValueOrDefault("who") is { Length: > 0 } w ? w : null;
        (IReadOnlyList<PlatZoneRate> mine, IReadOnlyDictionary<string, double> potential) = PlatData(who, server, null); // all time, as in the app
        CultureInfo culture = CultureInfo.CurrentCulture;
        var zones = mine.Select(r => new
        {
            zone = r.Zone,
            rate = PlatText(r.PlatPerHour),
            hours = r.Hours.ToString("0.0", culture),
            potential = potential.TryGetValue(r.Zone, out double p) ? PlatText(p) : string.Empty,
        }).ToList();
        var mineZones = mine.Select(r => r.Zone).ToHashSet(StringComparer.OrdinalIgnoreCase);
        zones.AddRange(potential.Where(kv => !mineZones.Contains(kv.Key)).OrderByDescending(kv => kv.Value)
            .Select(kv => new { zone = kv.Key, rate = string.Empty, hours = string.Empty, potential = PlatText(kv.Value) }));
        return new
        {
            characters = Logs.Where(l => !l.IsRetired && (server is null || l.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase)))
                .Select(l => l.CharacterName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList(),
            zones,
            note = "Outside raids. Group splits count for the whole group; loot counts at what merchants paid. Potential is the best rate other players shared.",
        };
    }

    public static string PlatText(double platPerHour) => platPerHour.ToString("N0", CultureInfo.CurrentCulture) + "p";

    private void ShowPlat(bool force)
    {
        string? server = ToolsServerFilter;
        string key = string.Join('|', _plat.Version, server, SelectedPlatCharacter, _sharedPlat.Count, Logs.Count);
        if (!force && key == _platShownKey)
        {
            return;
        }

        _platShownKey = key;
        var names = Logs.Where(l => !l.IsRetired && (server is null || l.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase)))
            .Select(l => l.CharacterName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        names.Insert(0, AllPlatCharacters);
        if (!names.SequenceEqual(PlatCharacters))
        {
            string keep = SelectedPlatCharacter;
            PlatCharacters = names;
            if (!names.Contains(keep))
            {
                SelectedPlatCharacter = AllPlatCharacters; // shows the table again
                return;
            }
        }

        string? character = SelectedPlatCharacter == AllPlatCharacters ? null : SelectedPlatCharacter;
        (IReadOnlyList<PlatZoneRate> mine, IReadOnlyDictionary<string, double> potential) = PlatData(character, server, null);
        CultureInfo culture = CultureInfo.CurrentCulture;
        var rows = mine.Select(r => new PlatZoneRow(r.Zone, PlatText(r.PlatPerHour), r.Hours.ToString("0.0", culture),
            potential.TryGetValue(r.Zone, out double p) ? PlatText(p) : string.Empty)).ToList();
        var mineZones = mine.Select(r => r.Zone).ToHashSet(StringComparer.OrdinalIgnoreCase);
        rows.AddRange(potential.Where(kv => !mineZones.Contains(kv.Key)).OrderByDescending(kv => kv.Value)
            .Select(kv => new PlatZoneRow(kv.Key, string.Empty, string.Empty, PlatText(kv.Value))));
        PlatZoneRows = rows;
        PlatStatus = mine.Count == 0 && rows.Count == 0
            ? "No hunting outside raids yet (each zone needs 30 minutes)."
            : "Outside raids only. Coin from a group split counts for the whole group; loot counts at what merchants paid for it, so loot you never sold adds nothing. Potential is the best rate other players shared for the zone.";
    }
}
