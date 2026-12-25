using System.IO;
using System.Net.Http;
using EQOverwatch.Core.Firsts;

namespace EQOverwatch.App.ViewModels;

// The service's list also names mobs that always are raid bosses (locked): they count without a tick and can't be unticked.
// Mobs wrongly marked as raid bosses: the service keeps a list, read once a day and kept in the settings. A blocked mob can't be ticked or
// added, its shared marks don't count, and its kills don't go to the ranking, Server First, Raid Link or the Discord kill posts.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan BossBlocksEvery = TimeSpan.FromDays(1);

    private RaidBossBlockList _bossBlocks = RaidBossBlockList.Empty;
    private DateTime _bossBlocksUtc;
    private bool _bossBlocksBusy;

    /// <summary>The mobs that are not raid bosses, and the ones that always are.</summary>
    public RaidBossBlockList RaidBossBlocks => _bossBlocks;

    /// <summary>The last block list download (for tests).</summary>
    public Task BossBlocksTask { get; private set; } = Task.CompletedTask;

    private void RefreshBossBlocks(IRaidBossMarksService service, DateTime nowUtc)
    {
        if (_bossBlocksBusy || nowUtc < _bossBlocksUtc + BossBlocksEvery)
        {
            return;
        }

        BossBlocksTask = DownloadBossBlocksAsync(service, nowUtc);
    }

    private async Task DownloadBossBlocksAsync(IRaidBossMarksService service, DateTime nowUtc)
    {
        _bossBlocksBusy = true;
        try
        {
            RaidBossBlockList list = await service.DownloadBlockedAsync();
            _bossBlocksUtc = nowUtc;
            SetRaidBossBlocks(list);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            _bossBlocksUtc = nowUtc - BossBlocksEvery + TimeSpan.FromHours(1); // try again in an hour
        }
        finally
        {
            _bossBlocksBusy = false;
        }
    }

    /// <summary>Uses a new block list now: blocked mobs come off your ticks and added bosses.</summary>
    public void SetRaidBossBlocks(RaidBossBlockList list)
    {
        bool newLocks = list.Locks.Except(_bossBlocks.Locks).Any();
        bool changed = newLocks || !list.Locks.SequenceEqual(_bossBlocks.Locks) || !list.Blocks.SequenceEqual(_bossBlocks.Blocks);
        _bossBlocks = list;
        var removed = new List<string>();
        lock (_raidBosses)
        {
            foreach (string mob in _raidBosses.Where(list.Everywhere).ToList())
            {
                _raidBosses.Remove(mob);
                removed.Add(mob);
            }

            foreach ((string mob, string zone) in _raidBossesAdded.Where(a => list.IsBlocked(a.Key, a.Value)).ToList())
            {
                _raidBossesAdded.Remove(mob);
                _raidBosses.Remove(mob);
                removed.Add(mob);
            }
        }

        if (changed)
        {
            _typesShown.Clear();
            foreach (EncounterRowViewModel row in Encounters)
            {
                ShowRaidBossTick(row);
                row.MarkedBy = MarkedByText(row.TargetName, row.IsRaidBoss);
            }
        }

        if (newLocks)
        {
            RaidBossesChanged(); // past fights of a new raid boss are read again in full
        }

        if (removed.Count > 0)
        {
            _bossMarksChanged = true;
        }

        if (RaidBossListRows.Count > 0)
        {
            RefreshRaidBossList(chooseExpansion: false);
        }

        RequestSave();
    }
}
