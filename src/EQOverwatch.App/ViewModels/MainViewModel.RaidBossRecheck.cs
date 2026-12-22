using System.Globalization;
using System.IO;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.App.ViewModels;

// When a mob becomes a raid boss (you tick or add it, it is a Conqueror achievement mob, or two installs
// marked it), its past fights are checked: fights kept as summaries are read from the logs again and kept in full, and its kills go to
// the Server Class Ranking at the next sync (kills sent before are skipped). Each mob is checked once a session; old kills are never
// posted to Discord.
public sealed partial class MainViewModel
{
    private readonly HashSet<string> _bossesRechecked = new(StringComparer.OrdinalIgnoreCase);
    private bool _bossRecheckDue = true;
    private bool _bossRecheckBusy;
    private int _bossRecheckDone;
    private int _bossRecheckTotal;
    private string _bossRecheckName = string.Empty;

    /// <summary>The last recheck of a new raid boss's past fights (for tests).</summary>
    public Task BossRecheckTask { get; private set; } = Task.CompletedTask;

    /// <summary>Kills waiting for the next ranking upload (for tests).</summary>
    public int RankingPendingCount => _rankingPending.Count;

    /// <summary>The kills waiting for the next ranking upload (for tests).</summary>
    public IReadOnlyList<Core.Firsts.RankingKill> RankingPendingKills => _rankingPending.Select(p => p.Kill).ToList();

    /// <summary>A mob may have become a raid boss: its past fights are checked on the next tick.</summary>
    private void RaidBossesChanged() => _bossRecheckDue = true;

    /// <summary>Every tick: checks the past fights of mobs that became raid bosses (not while the logs are being read).</summary>
    private void RefreshBossRecheck()
    {
        if (!_bossRecheckDue || _bossRecheckBusy || !_startupLoadDone || _restoring || _reloadingAll || IsImporting || _pipeline.IsImporting)
        {
            return;
        }

        _bossRecheckDue = false;
        IReadOnlyList<EncounterSnapshot> history = _pipeline.HistoricalDps.CompletedNow();
        IReadOnlyList<EncounterSnapshot> live = _pipeline.LiveDps.CompletedNow();
        List<EncounterSnapshot> all = history.Concat(live).ToList();
        var bosses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var looked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (EncounterSnapshot fight in all)
        {
            string mob = fight.TargetName.Trim();
            if (mob.Length > 0 && !_bossesRechecked.Contains(mob) && looked.Add(mob + "|" + fight.Zone) && (IsRaidBoss(mob, fight.Zone) || IsRankedBoss(mob, fight.Zone)))
            {
                bosses.Add(mob);
            }
        }

        if (bosses.Count == 0)
        {
            return;
        }

        _bossesRechecked.UnionWith(bosses);
        QueueClassRanking(all.Where(f => bosses.Contains(f.TargetName.Trim())).ToList()); // sent at the next sync; sent kills are skipped

        // Each summary is put back in the list that holds it (the live and the history list number their fights separately).
        var summaries = new List<(EncounterSnapshot Fight, bool Live)>();
        summaries.AddRange(history.Where(f => f.IsSummary && !f.DetailsSaved && bosses.Contains(f.TargetName.Trim())).Select(f => (f, false)));
        summaries.AddRange(live.Where(f => f.IsSummary && !f.DetailsSaved && bosses.Contains(f.TargetName.Trim())).Select(f => (f, true)));
        if (summaries.Count > 0)
        {
            BossRecheckTask = RestoreBossFightsAsync(summaries.OrderByDescending(s => s.Fight.StartTime).ToList(),
                bosses.Count == 1 ? bosses.First() : string.Empty);
        }
    }

    /// <summary>How many restored fights are put back at once: the fight list is rebuilt once per batch, not once per fight.</summary>
    internal const int BossRecheckBatch = 100;

    /// <summary>Reads the raid boss fights kept as summaries from the logs again, one at a time, waiting while you fight.</summary>
    private async Task RestoreBossFightsAsync(List<(EncounterSnapshot Fight, bool Live)> summaries, string name)
    {
        _bossRecheckBusy = true;
        _bossRecheckDone = 0;
        _bossRecheckTotal = summaries.Count;
        _bossRecheckName = name;
        int restored = 0;
        var history = new List<(EncounterSnapshot Old, EncounterSnapshot Fuller)>();
        var live = new List<(EncounterSnapshot Old, EncounterSnapshot Fuller)>();
        void Apply()
        {
            restored += _pipeline.HistoricalDps.ReplaceMany(history) + _pipeline.LiveDps.ReplaceMany(live);
            history.Clear();
            live.Clear();
        }

        try
        {
            List<LogFileState> spans = await Task.Run(() => TrackedLogPaths().Select(p => LogRecheck.Read(p, WhoOf(p))).ToList());
            foreach ((EncounterSnapshot fight, bool inLive) in summaries)
            {
                while (HistoryThrottle.Busy?.Invoke() == true && !_isShutDown)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }

                if (_isShutDown)
                {
                    return;
                }

                try
                {
                    if (await FindFullFightAsync(fight, spans) is (FightRestore.Restored, { } full))
                    {
                        (inLive ? live : history).Add((fight, full));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    // the summary stays: it has what the ranking needs
                }

                _bossRecheckDone++;
                if (history.Count + live.Count >= BossRecheckBatch)
                {
                    Apply();
                }
            }

            Apply();
        }
        finally
        {
            _bossRecheckBusy = false;
            _bossRecheckTotal = 0;
        }

        if (restored > 0 && !_isShutDown)
        {
            SaveFightCacheSoon();
        }
    }

    /// <summary>The history bar while a recheck runs: "Raid boss recheck: 3 of 12 past fights of Lord Nagafen".</summary>
    private bool ShowBossRecheck()
    {
        if (!_bossRecheckBusy || _bossRecheckTotal == 0)
        {
            return false;
        }

        IsHistoryLoading = true;
        HistoryLoadPercent = 100.0 * _bossRecheckDone / _bossRecheckTotal;
        IsHistoryLoadPaused = HistoryThrottle.Busy?.Invoke() == true;
        string count = $"{_bossRecheckDone.ToString(CultureInfo.CurrentCulture)} of {_bossRecheckTotal.ToString(CultureInfo.CurrentCulture)} past fights"
                       + (_bossRecheckName.Length > 0 ? " of " + _bossRecheckName : string.Empty);
        HistoryLoadText = "Raid boss recheck: " + count + (IsHistoryLoadPaused ? " · paused while you fight" : string.Empty);
        HistoryLoadTip = "A mob became a raid boss: its past fights kept as summaries are read from your logs again and kept in full. "
                         + "Its kills go to the Server Class Ranking at the next sync.";
        return true;
    }
}
