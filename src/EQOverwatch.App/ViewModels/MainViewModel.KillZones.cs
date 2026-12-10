using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.App.ViewModels;

/// <summary>
/// Kill zones: fights saved before 1.14.6 have no zone, so once (and again after a restart until it finishes) the logs are read in the
/// background for their "You have entered" lines and each fight gets the zone it was fought in. Mob hit points are worked out per zone.
/// </summary>
public sealed partial class MainViewModel
{
    private bool _killZonesScanned;
    private int _killZonesRunning;

    /// <summary>"Finding the zones of saved kills: 3 of 12 logs…" while the one-time scan runs, then empty.</summary>
    [ObservableProperty]
    private string _killZoneStatus = string.Empty;

    /// <summary>Every tick: starts the one-time scan once the logs are known.</summary>
    private void RefreshKillZones()
    {
        if (_killZonesScanned || Logs.Count == 0 || Interlocked.CompareExchange(ref _killZonesRunning, 1, 0) != 0)
        {
            return;
        }

        _ = FindKillZonesAsync();
    }

    private async Task FindKillZonesAsync()
    {
        object? job = null;
        try
        {
            List<BossFight> missing = _bossHistory.Fights().Where(f => f.Zone is null).ToList();
            // Each server's earliest fight with no zone: logs last written before it cannot help.
            Dictionary<string, DateTime> earliest = missing.Where(f => !string.IsNullOrEmpty(f.Server))
                .GroupBy(f => f.Server!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Min(f => f.Start), StringComparer.OrdinalIgnoreCase);
            bool anyServer = missing.Any(f => string.IsNullOrEmpty(f.Server));
            List<(string Path, string Character, string Server)> logs = Logs
                .Where(l => !string.IsNullOrWhiteSpace(l.FilePath) && File.Exists(l.FilePath))
                .Where(l => anyServer || (earliest.TryGetValue(l.ServerName, out DateTime first) && File.GetLastWriteTime(l.FilePath) >= first))
                .Select(l => (l.FilePath, l.CharacterName, l.ServerName))
                .DistinctBy(l => l.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (missing.Count == 0 || logs.Count == 0)
            {
                FinishKillZones();
                return;
            }

            HashSet<string> known = MobZonesKnown();
            job = StartReadJob("Finding the zones of saved kills", logs.Select(l => l.Path).ToList());
            var timelines = new Dictionary<(string Character, string Server), ZoneTimeline>();
            int done = 0;
            foreach ((string path, string character, string server) in logs)
            {
                ReadJobAt(done, path);
                KillZoneStatus = $"Finding the zones of saved kills: {done + 1} of {logs.Count} logs…";
                ZoneTimeline timeline = await HistoryThrottle.Run(() =>
                {
                    HistoryThrottle.Wait();
                    try
                    {
                        return FightZoneScanner.Read(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return new ZoneTimeline();
                    }
                });
                timelines[(character, server)] = timeline;
                done++;

                // A character's own fights can be placed as soon as its log is read
                _bossHistory.FillZones(f => f.Character is not null
                                            && f.Character.Equals(character, StringComparison.OrdinalIgnoreCase)
                                            && (string.IsNullOrEmpty(f.Server) || f.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
                    ? timeline.ZoneAt(f.Start)
                    : null);
            }

            // Fights read from every log combined need every log on their server
            IReadOnlyDictionary<(string Character, string Server), ZoneTimeline> all = timelines;
            await HistoryThrottle.Run(() => _bossHistory.FillZones(f =>
                f.Character is null ? FightZoneScanner.ZoneOf(f, all, (mob, zone) => known.Contains(MobZoneKey(mob, zone))) : null));
            FinishKillZones();
        }
        catch (Exception)
        {
            // tried again at the next start
            KillZoneStatus = string.Empty;
        }
        finally
        {
            EndReadJob(job);
            Interlocked.Exchange(ref _killZonesRunning, 0);
        }
    }

    private void FinishKillZones()
    {
        _killZonesScanned = true;
        KillZoneStatus = string.Empty;
        // Share the kills again with their zones, so everyone's hit points are worked out per zone too
        _mobStatsSharedThrough.Clear();
        _nextMobStatsUpload.Clear();
        lock (_regenGate)
        {
            _regenFights = null;
            _regenCache.Clear();
        }

        RequestSave();
    }

    /// <summary>"mob|zone" for every mob known in a zone: /con levels, kills that already have a zone, and everyone's shared levels.</summary>
    private HashSet<string> MobZonesKnown()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MobLevels l in _mobLevels.All().Where(l => !string.IsNullOrEmpty(l.Zone)))
        {
            known.Add(MobZoneKey(l.Mob, l.Zone!));
        }

        foreach (BossFight f in _bossHistory.Fights().Where(f => f.Zone is not null))
        {
            known.Add(MobZoneKey(f.Boss, f.Zone!));
        }

        if (SharedMobs() is { } shared)
        {
            foreach (SharedLevel l in shared.Levels)
            {
                known.Add(MobZoneKey(l.Mob, l.Zone));
            }
        }

        return known;
    }

    private static string MobZoneKey(string mob, string zone) => mob.Trim() + "|" + zone.Trim();
}
