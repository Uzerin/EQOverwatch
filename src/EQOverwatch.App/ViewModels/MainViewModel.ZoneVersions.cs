using System.IO;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.App.ViewModels;

/// <summary>
/// Zones with an old and a newer version: once, the logs and archived logs are read for which version each visit was to, and what was
/// saved before the two were told apart is put under the right one. Nothing is deleted.
/// </summary>
public sealed partial class MainViewModel
{
    private int _zoneVersionsRunning;
    private DateTime _nextZoneVisitSave;

    private void RefreshZoneVersions(DateTime nowUtc)
    {
        if (nowUtc >= _nextZoneVisitSave)
        {
            _nextZoneVisitSave = nowUtc.AddMinutes(1);
            _ = Task.Run(ZoneVisits.Shared.Save); // visits seen live
        }

        if (_dataDirectory is null || ZoneVisits.Shared.Applied || Logs.Count == 0 || _dropsScanning || _reloadingAll
            || Interlocked.CompareExchange(ref _zoneVersionsRunning, 1, 0) != 0)
        {
            return;
        }

        _ = SplitZoneVersionsAsync();
    }

    private async Task SplitZoneVersionsAsync()
    {
        object? job = null;
        try
        {
            List<string> paths = ArchivedMonths(null).Concat(ExistingLogPaths()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            job = StartReadJob("Telling old and new versions of zones apart", paths);
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                ReadJobAt(i, path);
                await HistoryThrottle.Run(() =>
                {
                    HistoryThrottle.Wait();
                    ZoneVisits.Shared.Read(path);
                    return true;
                });
            }

            await HistoryThrottle.Run(() =>
            {
                ApplyZoneVersions();
                return true;
            });
            ZoneVisits.Shared.MarkApplied();
        }
        catch (Exception)
        {
            // tried again at the next start
        }
        finally
        {
            EndReadJob(job);
        }
    }

    /// <summary>Puts everything saved under the zone version it was in.</summary>
    public void ApplyZoneVersions()
    {
        _pipeline.Drops.SplitZones();
        _bossHistory.SplitZones();
        _leveling.SplitZones();
        _taskRewards.SplitZones();
        _plat.SplitZones();
        _vendors.SplitZones();
    }
}
