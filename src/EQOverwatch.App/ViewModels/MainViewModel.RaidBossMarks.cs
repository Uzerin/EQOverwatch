using System.Globalization;
using System.IO;
using System.Net.Http;
using EQOverwatch.Core.Firsts;

namespace EQOverwatch.App.ViewModels;

// The shared raid boss list: installs that share drops or take part in the Server Class Ranking send the mobs they ticked as raid bosses
// (names only, one list for every server) and read how many installs ticked each one. The fight list's Marked by column shows that count,
// and a mob two installs ticked counts as a raid boss for your Server Class Ranking uploads even if you didn't tick it.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan BossMarksEvery = TimeSpan.FromMinutes(30);

    private IRaidBossMarksService? _bossMarksService;
    private IReadOnlyDictionary<string, RaidBossMark> _bossMarks = new Dictionary<string, RaidBossMark>(StringComparer.OrdinalIgnoreCase);
    private DateTime _nextBossMarks;
    private bool _bossMarksChanged = true;
    private bool _bossMarksBusy;
    private IReadOnlyList<Core.Services.SharedBossTimer> _sharedBossTimers = Array.Empty<Core.Services.SharedBossTimer>();
    private DateTime _nextTimersUpload;
    private DateTime _nextTimersDownload;

    /// <summary>The last raid boss list upload or download (for tests).</summary>
    public Task BossMarksTask { get; private set; } = Task.CompletedTask;

    public void ConfigureRaidBossMarks(IRaidBossMarksService service)
    {
        _bossMarksService = service;
        _nextBossMarks = DateTime.MinValue;
    }

    /// <summary>Your ticks are sent while you share drops or take part in the ranking.</summary>
    private bool SendsBossMarks => ShareMyDrops || ParticipateClassRanking;

    /// <summary>The counts are read while any drop sharing or the ranking is on.</summary>
    private bool ReadsBossMarks => UseSharedDrops || ShareMyDrops || ParticipateClassRanking;

    /// <summary>
    /// True when <paramref name="mob"/>'s kills go to the Server Class Ranking: you ticked it, or at least two installs did and you
    /// didn't untick it.
    /// </summary>
    public bool IsRankedBoss(string mob, string? zone = null)
    {
        if (IsRaidBoss(mob, zone))
        {
            return true;
        }

        if (_bossBlocks.Everywhere(mob))
        {
            return false;
        }

        IReadOnlyList<string> names = RaidBossNames.Of(mob); // a Fabled mob follows its normal version
        lock (_raidBosses)
        {
            if (names.Any(_raidBossesUnticked.Contains))
            {
                return false;
            }
        }

        return names.Any(n => RaidBossMarks.Count(_bossMarks, n, tickedHere: false) >= RaidBossMarks.SharedAt);
    }

    /// <summary>The Marked by column: how many installs ticked the mob, your tick as it is now included; blank when none or not sharing.</summary>
    private string MarkedByText(string mob, bool tickedHere)
    {
        if (!ReadsBossMarks)
        {
            return string.Empty;
        }

        int count = RaidBossMarks.Count(_bossMarks, mob.Trim(), tickedHere);
        return count > 0 ? count.ToString(CultureInfo.CurrentCulture) : string.Empty;
    }

    private void ShowMarkedBy()
    {
        foreach (EncounterRowViewModel row in Encounters)
        {
            row.MarkedBy = MarkedByText(row.TargetName, row.IsRaidBoss);
        }
    }

    /// <summary>Every tick: sends your ticks in a sync after they changed, and reads the counts now and then.</summary>
    private void RefreshBossMarks(DateTime nowUtc)
    {
        if (_bossMarksService is not { } service || _bossMarksBusy)
        {
            return;
        }

        RefreshBossBlocks(service, nowUtc);

        bool upload = SendsBossMarks && _bossMarksChanged && SharedUploadsOpen;
        bool download = ReadsBossMarks && nowUtc >= _nextBossMarks;
        bool timersUp = SendsBossMarks && SharedUploadsOpen && nowUtc >= _nextTimersUpload;
        bool timersDown = ReadsBossMarks && nowUtc >= _nextTimersDownload;
        if (!upload && !download && !timersUp && !timersDown)
        {
            return;
        }

        BossMarksTask = SyncBossMarksAsync(service, upload, download, nowUtc, timersUp, timersDown);
    }

    /// <summary>The gaps between casts of every raid boss spell in the loaded fights (whole seconds, no names).</summary>
    private List<BossTimerGaps> BuildBossTimerUpload()
    {
        List<Core.Models.EncounterSnapshot> fights = _pipeline.LiveDps.Snapshot.All.Concat(_pipeline.HistoricalDps.Snapshot.All)
            .Where(f => f.CastRows.Count > 1).ToList();
        var timers = new List<BossTimerGaps>();
        foreach (IGrouping<string, Core.Models.EncounterSnapshot> boss in fights.GroupBy(f => f.TargetName.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            if (boss.Key.Length == 0 || !IsRankedBoss(boss.Key))
            {
                continue;
            }

            foreach (Core.Services.SpellGaps spell in Core.Services.RaidTriggerSuggester.Gather(boss.Key, boss).Values)
            {
                List<int> gaps = spell.Gaps.Select(g => (int)Math.Round(g)).Where(g => g is >= 3 and <= 3600).Take(HttpRaidBossMarksService.MaxGaps).ToList();
                if (gaps.Count > 0)
                {
                    timers.Add(new BossTimerGaps(boss.Key, spell.Spell, spell.Casts, spell.Fights, gaps));
                }
            }
        }

        return timers;
    }

    private async Task SyncBossMarksAsync(IRaidBossMarksService service, bool upload, bool download, DateTime nowUtc,
        bool timersUp = false, bool timersDown = false)
    {
        _bossMarksBusy = true;
        try
        {
            if (upload)
            {
                EnsureAnonymousId();
                List<string> mine;
                lock (_raidBosses)
                {
                    mine = _raidBosses.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
                }

                await service.UploadAsync(AnonymousId, AnonymousKey, mine);
                _bossMarksChanged = false;
            }

            if (download)
            {
                _nextBossMarks = nowUtc + BossMarksEvery;
                _bossMarks = await service.DownloadAsync(AnonymousId.Length > 0 ? AnonymousId : "none");
                ShowMarkedBy();
                RaidBossesChanged(); // a mob two installs marked counts for the ranking now
            }

            if (timersUp)
            {
                _nextTimersUpload = Core.Settings.PacificDay.NextMidnightUtc(nowUtc); // once a Pacific day
                List<BossTimerGaps> timers = await Task.Run(BuildBossTimerUpload);
                if (timers.Count > 0)
                {
                    EnsureAnonymousId();
                    await service.UploadTimersAsync(AnonymousId, AnonymousKey, timers);
                }
            }

            if (timersDown)
            {
                _nextTimersDownload = nowUtc + TimeSpan.FromDays(1);
                _sharedBossTimers = await service.DownloadTimersAsync();
            }

            ReportSharing("Raid boss list", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            ReportSharing("Raid boss list", ex.Message, ex);
        }
        finally
        {
            _bossMarksBusy = false;
        }
    }

    /// <summary>Drop sharing and the ranking are both off now: your ticks are taken off the service.</summary>
    private void LeaveBossMarksWhenOff()
    {
        ShowMarkedBy();
        if (SendsBossMarks || _bossMarksService is not { } service || AnonymousId.Length == 0)
        {
            return;
        }

        _bossMarksChanged = true;
        BossMarksTask = LeaveBossMarksAsync(service);
    }

    private async Task LeaveBossMarksAsync(IRaidBossMarksService service)
    {
        try
        {
            await service.DeleteAsync(AnonymousId, AnonymousKey);
            await service.DeleteTimersAsync(AnonymousId, AnonymousKey);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ReportSharing("Raid boss list", ex.Message, ex);
        }
    }
}
