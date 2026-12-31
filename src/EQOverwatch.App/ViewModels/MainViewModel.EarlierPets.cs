using System.Collections.Concurrent;
using System.IO;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// A pet identified now also counts under its owner in earlier fights, where it had a row of its own: those fights are read from the logs
// again (or, when the log is gone, corrected from their saved figures). All known pets are checked once after the start.
public sealed partial class MainViewModel
{
    private sealed record IdentifiedPet(string Pet, string Owner, string Server, DateTime From, DateTime To);

    private readonly ConcurrentQueue<IdentifiedPet> _identifiedPets = new();
    private bool _allPetsDue = true;
    private bool _earlierPetsBusy;

    /// <summary>The last correction of earlier fights (for tests).</summary>
    public Task EarlierPetsTask { get; private set; } = Task.CompletedTask;

    /// <summary>A /pet leader line named a pet (on a pipeline thread).</summary>
    private void OnPetLearned(string pet, string owner, string server, DateTime? at)
    {
        DateTime when = at ?? _clock();
        _identifiedPets.Enqueue(new IdentifiedPet(pet, owner, server, when, when));
    }

    /// <summary>Every tick: corrects earlier fights once a pet was identified, not while the logs are being read or a fight with it goes on.</summary>
    private void RefreshEarlierPets()
    {
        if (_earlierPetsBusy || (!_allPetsDue && _identifiedPets.IsEmpty) || !_startupLoadDone || _restoring || _reloadingAll || IsImporting
            || _pipeline.IsImporting || _bossRecheckBusy || !_pipeline.Roster.MergePetDamage)
        {
            return;
        }

        IReadOnlyList<EncounterSnapshot> active = _pipeline.LiveDps.Snapshot.Active;
        if (_identifiedPets.Any(i => active.Any(f => f.Participants.Any(p => p.Name.Equals(i.Pet, StringComparison.OrdinalIgnoreCase)))))
        {
            return; // its earlier hits in this fight move once the fight is over
        }

        var pets = new List<IdentifiedPet>();
        while (_identifiedPets.TryDequeue(out IdentifiedPet? learned))
        {
            pets.Add(learned);
        }

        if (_allPetsDue)
        {
            _allPetsDue = false;
            pets.AddRange(_pipeline.Roster.ToSettings().Pets.Select(p =>
            {
                DateTime day = p.LastSeen?.Date ?? DateTime.MinValue.AddDays(1); // saved pets only know the day they were last seen
                return new IdentifiedPet(p.Pet, p.Owner, p.Server, day, p.LastSeen is null ? day : day.AddDays(1));
            }));
        }

        pets.RemoveAll(p => !PetMerge.IsPetName(p.Pet));
        if (pets.Count > 0)
        {
            EarlierPetsTask = CorrectEarlierFightsAsync(pets);
        }
    }

    private async Task CorrectEarlierFightsAsync(IReadOnlyList<IdentifiedPet> pets)
    {
        _earlierPetsBusy = true;
        int corrected = 0;
        try
        {
            IReadOnlyList<EncounterSnapshot> history = _pipeline.HistoricalDps.CompletedNow();
            IReadOnlyList<EncounterSnapshot> live = _pipeline.LiveDps.CompletedNow();
            List<(EncounterSnapshot Fight, bool Live, List<IdentifiedPet> Pets)> found = await Task.Run(() =>
                FightsWithPets(history, pets).Select(f => (f.Fight, false, f.Pets))
                    .Concat(FightsWithPets(live, pets).Select(f => (f.Fight, true, f.Pets)))
                    .OrderByDescending(f => f.Fight.StartTime).ToList());
            if (found.Count == 0)
            {
                return;
            }

            List<LogFileState> spans = await Task.Run(() => TrackedLogPaths().Select(p => LogRecheck.Read(p, WhoOf(p))).ToList());
            var historyDone = new List<(EncounterSnapshot Old, EncounterSnapshot Fuller)>();
            var liveDone = new List<(EncounterSnapshot Old, EncounterSnapshot Fuller)>();
            void Apply()
            {
                corrected += _pipeline.HistoricalDps.ReplaceMany(historyDone) + _pipeline.LiveDps.ReplaceMany(liveDone);
                historyDone.Clear();
                liveDone.Clear();
            }

            foreach ((EncounterSnapshot fight, bool inLive, List<IdentifiedPet> owned) in found)
            {
                while (HistoryThrottle.Busy?.Invoke() == true && !_isShutDown)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }

                if (_isShutDown || !_pipeline.Roster.MergePetDamage)
                {
                    break;
                }

                (inLive ? liveDone : historyDone).Add((fight, await WithPetsMovedAsync(fight, owned, spans)));
                if (historyDone.Count + liveDone.Count >= BossRecheckBatch)
                {
                    Apply();
                }
            }

            Apply();
        }
        finally
        {
            _earlierPetsBusy = false;
        }

        if (corrected > 0 && !_isShutDown)
        {
            _savedFightCache = null; // the same fights with other figures: saved again
            SaveFightCacheSoon();
        }
    }

    private static IEnumerable<(EncounterSnapshot Fight, List<IdentifiedPet> Pets)> FightsWithPets(
        IReadOnlyList<EncounterSnapshot> fights, IReadOnlyList<IdentifiedPet> pets)
    {
        ILookup<string, IdentifiedPet> byName = pets.ToLookup(p => p.Pet, StringComparer.OrdinalIgnoreCase);
        foreach (EncounterSnapshot fight in fights)
        {
            List<IdentifiedPet>? owned = null;
            foreach (ParticipantSnapshot row in fight.Participants)
            {
                IdentifiedPet? pet = byName[row.Name].FirstOrDefault(p =>
                    p.Server.Equals(fight.Server, StringComparison.OrdinalIgnoreCase) && PetMerge.Belongs(fight, p.Pet, p.Owner, p.From, p.To));
                if (pet is not null)
                {
                    (owned ??= new List<IdentifiedPet>()).Add(pet);
                }
            }

            if (owned is not null)
            {
                yield return (fight, owned);
            }
        }
    }

    /// <summary>The fight read from its logs again, with the pets under their owners; from its saved figures when the logs don't have all of it.</summary>
    private async Task<EncounterSnapshot> WithPetsMovedAsync(EncounterSnapshot fight, IReadOnlyList<IdentifiedPet> pets, IReadOnlyList<LogFileState> spans)
    {
        EncounterSnapshot? full = null;
        try
        {
            (_, full) = await FindInLogsAsync(fight, spans);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // the saved figures do
        }

        FightDetailStore? details = _dataDirectory is { } data ? new FightDetailStore(data) : null;
        if (full is null || full.TotalDamage < fight.TotalDamage)
        {
            full = (fight.DetailsSaved ? details?.Load(fight) : null) ?? fight; // part of it is no longer in the logs
        }

        foreach (IdentifiedPet pet in pets)
        {
            full = PetMerge.Move(full, pet.Pet, pet.Owner); // nothing to do when the logs already gave it to the owner
        }

        full = full with
        {
            Zone = fight.Zone.Length > 0 ? fight.Zone : full.Zone,
            Killed = fight.Killed || full.Killed,
            RaidLinkReported = fight.RaidLinkReported,
            RaidLinkExpected = fight.RaidLinkExpected,
            RaidLinkTip = fight.RaidLinkTip,
        };
        if (!full.IsSummary)
        {
            details?.Rewrite(full); // its detail on disk, if any, still had the pet on its own
        }

        return fight.IsSummary ? FightCache.Summarize(full) with { DetailsSaved = fight.DetailsSaved } : full;
    }
}
