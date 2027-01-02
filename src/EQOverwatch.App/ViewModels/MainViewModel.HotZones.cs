using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.GameNotes;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>One level on the Hot Zones tab.</summary>
public sealed record HotZoneView(int Level, string HotNow, bool IsHot, string Seen, string Confirmed, string Others);

// Leveling → Hot Zones: which zone is hot at each level on the picked server, from group chat, finished hot zone tasks and shared sightings.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan HotZoneScanEvery = TimeSpan.FromMinutes(1);

    private readonly HotZoneStore _hotZones = new();
    private IReadOnlyList<HotZoneSighting> _sharedHotZones = Array.Empty<HotZoneSighting>();
    private DateTime _nextHotZoneScan = DateTime.MinValue;
    private DateTime _nextHotZoneDownload = DateTime.MinValue;
    private long _hotZoneGrowth = long.MinValue;
    private bool _hotZonesBusy;

    public ObservableCollection<HotZoneView> HotZoneRows { get; } = new();

    /// <summary>"From the game update on December 1", or that no update is known.</summary>
    [ObservableProperty]
    private string _hotZonesNote = string.Empty;

    /// <summary>The last scan and sync (for tests).</summary>
    public Task HotZonesTask { get; private set; } = Task.CompletedTask;

    public HotZoneStore HotZoneStore => _hotZones;

    /// <summary>For tests: a download of everyone's hot zones.</summary>
    public void SetSharedHotZones(IReadOnlyList<HotZoneSighting> sightings)
    {
        _sharedHotZones = sightings;
        ShowHotZones();
    }

    private void ConfigureHotZones(string levelingPath)
    {
        if (Path.GetDirectoryName(levelingPath) is { Length: > 0 } folder)
        {
            _hotZones.SetStoragePath(Path.Combine(folder, "hotzones.json"));
        }
    }

    /// <summary>Every tick: once a minute, reads new log lines (sharing goes with the leveling sync).</summary>
    private void RefreshHotZones(DateTime nowUtc)
    {
        if (_hotZonesBusy || nowUtc < _nextHotZoneScan || Logs.Count == 0 || (_dataDirectory is not null && _levelingService is null)) // not loaded yet
        {
            return;
        }

        _nextHotZoneScan = nowUtc + HotZoneScanEvery;
        var logs = Logs.Where(l => !string.IsNullOrEmpty(l.FilePath) && !string.IsNullOrEmpty(l.ServerName))
            .Select(l => (l.FilePath!, l.CharacterName ?? string.Empty, l.ServerName!)).Distinct().ToList();
        if (LogsGrew(ref _hotZoneGrowth, logs.Count))
        {
            HotZonesTask = ScanHotZonesAsync(logs);
        }
    }

    private async Task ScanHotZonesAsync(List<(string Path, string Character, string Server)> logs)
    {
        _hotZonesBusy = true;
        try
        {
            if (await Task.Run(() => _hotZones.Scan(logs, _clock())) > 0)
            {
                ShowHotZones();
            }
        }
        finally
        {
            _hotZonesBusy = false;
        }
    }

    /// <summary>Shares new sightings (with shared leveling) and downloads everyone's hourly.</summary>
    private async Task SyncHotZonesAsync(ILevelingService service, DateTime nowUtc)
    {
        if (ShareMyLeveling && SharedUploadsOpen && AnonymousId.Length > 0 && AnonymousKey.Length > 0)
        {
            foreach (string server in _hotZones.Servers().Where(Core.Drops.DropServers.CanShare))
            {
                List<HotZoneSighting> unshared = _hotZones.Unshared(server).Take(200).ToList();
                if (unshared.Count > 0 && await service.UploadHotZonesAsync(server, AnonymousId, AnonymousKey, unshared))
                {
                    _hotZones.MarkShared(unshared);
                }
            }
        }

        if (UseSharedLeveling && nowUtc >= _nextHotZoneDownload)
        {
            _nextHotZoneDownload = nowUtc + LevelingDownloadEvery;
            _sharedHotZones = await service.DownloadHotZonesAsync();
            ShowHotZones();
        }
    }

    /// <summary>Fills the tab for the Leveling server (UI thread).</summary>
    private void ShowHotZones()
    {
        lock (_levelingShow)
        {
            ShowHotZonesNow();
        }
    }

    private void ShowHotZonesNow()
    {
        if (SelectedLevelingServer is not { } server)
        {
            HotZoneRows.Clear();
            HotZonesNote = string.Empty;
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        DateTime? update = _gameNotes?.Notes.Where(n => n.Kind == GameNoteKind.Patch).Select(n => (DateTime?)n.PostedUtc).Max();
        IEnumerable<HotZoneSighting> seen = _hotZones.Sightings(server);
        if (UseSharedLeveling)
        {
            seen = seen.Concat(_sharedHotZones.Where(s => s.Server.Equals(server, StringComparison.OrdinalIgnoreCase)));
        }

        DateOnly today = TlpServers.Today(DateTime.UtcNow);
        TlpServer? tlp = TlpServers.Find(server);
        IReadOnlySet<int>? open = tlp?.OpenExpansions(today);
        var rows = new List<HotZoneView>();
        string Day(long unix) => unix == 0 ? string.Empty : DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("MMM d", culture);
        foreach (HotZoneNow now in HotZones.Now(seen, update))
        {
            string text = now.Zone is null ? "Not seen yet" : now.IsOld ? $"Not seen since the update (was {now.Zone})" : now.Zone;
            if (now.Zone is null && open is not null && !open.Contains(now.Level.Expansion))
            {
                DateOnly? day = tlp!.Unlocks.FirstOrDefault(u => u.Expansions.Contains(now.Level.Expansion))?.Date;
                text = $"Opens with {ZoneDirectory.ExpansionName(now.Level.Expansion)}" + (day is { } d && d > today ? $" ({d.ToString("MMM d, yyyy", culture)})" : string.Empty);
            }

            bool hot = now.Zone is not null && !now.IsOld;
            rows.Add(new HotZoneView(now.Level.Level, text, hot, Day(now.Seen), Day(now.Confirmed),
                string.Join(", ", now.Level.Zones.Select(z => z.Name).Where(z => !hot || z != now.Zone))));
        }

        if (!rows.SequenceEqual(HotZoneRows))
        {
            HotZoneRows.Clear();
            rows.ForEach(HotZoneRows.Add);
        }

        HotZonesNote = update is { } u
            ? $"Hot zones change with a game update; the last one was {u.ToLocalTime().ToString("MMMM d", culture)}. Franklin Teek in the Plane of Knowledge gives the tasks."
            : "Hot zones change with a game update. Franklin Teek in the Plane of Knowledge gives the tasks.";
    }
}
