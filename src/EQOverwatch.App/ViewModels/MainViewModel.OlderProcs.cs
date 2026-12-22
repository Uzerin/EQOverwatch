using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;

namespace EQOverwatch.App.ViewModels;

// Fights saved before the app looked for procs (1.28.0): the Procs tab reads their few minutes from the logs when one is opened, and only
// the procs are added to the saved fight.
public sealed partial class MainViewModel
{
    /// <summary>Fights whose procs could not be read this session, with why (they are not tried again until the app restarts).</summary>
    private readonly Dictionary<string, FightRestore> _procsFailed = new(StringComparer.Ordinal);

    /// <summary>How many fights' procs are put in the fight list at once (the list is rebuilt once per batch).</summary>
    private const int ProcsBatch = 100;

    private bool _procsReading;

    /// <summary>The Procs tab's line while older fights are read, or when their logs are gone (empty: nothing to say).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProcsNote))]
    [NotifyPropertyChangedFor(nameof(NoProcs))]
    private string _procsNote = string.Empty;

    public bool HasProcsNote => ProcsNote.Length > 0;

    /// <summary>The read of older fights' procs that runs now (tests wait for it).</summary>
    public Task ProcsReadTask { get; private set; } = Task.CompletedTask;

    /// <summary>The rows the Procs tab shows: the picked fights, or the selected one.</summary>
    private List<EncounterRowViewModel> ProcFightRows()
    {
        List<EncounterRowViewModel> picked = _pickedEncounters.Where(r => r.Snapshot is not null && Encounters.Contains(r)).ToList();
        return picked.Count > 1 ? picked : SelectedEncounter is { Snapshot: not null } row ? new List<EncounterRowViewModel> { row } : new List<EncounterRowViewModel>();
    }

    /// <summary>True for a finished fight nobody looked for procs in. One being opened in full gets them from that read.</summary>
    private bool NeedsProcs(EncounterSnapshot fight) =>
        !fight.IsActive && !fight.ProcsRead && fight.Procs.Count == 0 && !_opening.Contains(OpenedKey(fight));

    /// <summary>The fights on show changed: reads the procs of those saved without them.</summary>
    private void ReadOlderProcsIfNeeded()
    {
        if (!_procsReading && !_isShutDown && ProcFightRows().Any(r => NeedsProcs(r.Snapshot!) && !_procsFailed.ContainsKey(OpenedKey(r.Snapshot!))))
        {
            _procsReading = true;
            ProcsReadTask = ReadOlderProcsAsync();
        }

        ShowProcsNote();
    }

    /// <summary>One fight after another, always from what is on show now, so picking other fights drops the rest.</summary>
    private async Task ReadOlderProcsAsync()
    {
        var found = new Dictionary<string, (EncounterRowViewModel Row, ValueList<ProcSnapshot> Procs)>(StringComparer.Ordinal);
        try
        {
            List<LogFileState> spans = await Task.Run(() => TrackedLogPaths().Select(p => LogRecheck.Read(p, WhoOf(p))).ToList());
            while (!_isShutDown)
            {
                EncounterRowViewModel? next = ProcFightRows().FirstOrDefault(r =>
                    NeedsProcs(r.Snapshot!) && OpenedKey(r.Snapshot!) is var k && !_procsFailed.ContainsKey(k) && !found.ContainsKey(k));
                if (next?.Snapshot is not { } fight)
                {
                    if (found.Count == 0)
                    {
                        return;
                    }

                    AddProcs(found);
                    continue; // the selection may have changed meanwhile
                }

                string key = OpenedKey(fight);
                try
                {
                    (FightRestore result, EncounterSnapshot? full) = await FindInLogsAsync(fight, spans);
                    if (full is null)
                    {
                        _procsFailed[key] = result;
                    }
                    else
                    {
                        found[key] = (next, full.Procs);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    _procsFailed[key] = FightRestore.NotFound;
                }

                if (found.Count >= ProcsBatch)
                {
                    AddProcs(found);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the logs can't be listed now: tried again the next time a fight is opened
        }
        finally
        {
            _procsReading = false;
            ShowProcsNote();
        }
    }

    /// <summary>Puts the procs read into their fights (nothing else about the fights changes) and shows them.</summary>
    private void AddProcs(Dictionary<string, (EncounterRowViewModel Row, ValueList<ProcSnapshot> Procs)> found)
    {
        long shown = HistoryVersionShown();
        ShowReplacedFights(shown); // the rows hold the fights as they are now (one may have been opened in full meanwhile)
        var history = new List<(EncounterSnapshot Old, EncounterSnapshot Fuller)>();
        var live = new List<(EncounterSnapshot Old, EncounterSnapshot Fuller)>();
        foreach ((string key, (EncounterRowViewModel row, ValueList<ProcSnapshot> procs)) in found)
        {
            if (row.Snapshot is { ProcsRead: false } fight && OpenedKey(fight) == key)
            {
                (row.IsImported ? history : live).Add((fight, fight with { Procs = procs, ProcsRead = true }));
            }
        }

        _pipeline.HistoricalDps.ReplaceMany(history);
        _pipeline.LiveDps.ReplaceMany(live);
        ShowReplacedFights(shown);
        foreach ((string key, (EncounterRowViewModel row, _)) in found)
        {
            if (row.Snapshot is { ProcsRead: false } left && OpenedKey(left) == key)
            {
                _procsFailed[key] = FightRestore.NotInList; // it left the list meanwhile: not read over and over
            }
        }

        found.Clear();
        RefreshParticipants();
    }

    private void ShowProcsNote()
    {
        List<EncounterSnapshot> fights = ProcFightRows().Select(r => r.Snapshot!).ToList();
        List<EncounterSnapshot> without = fights.Where(NeedsProcs).ToList();
        int gone = without.Count(f => _procsFailed.ContainsKey(OpenedKey(f)));
        if (_procsReading && without.Count > gone)
        {
            ProcsNote = fights.Count == 1 ? "Reading this fight's procs from your logs…" : "Reading these fights' procs from your logs…";
        }
        else if (gone == 0)
        {
            ProcsNote = string.Empty;
        }
        else if (fights.Count == 1)
        {
            ProcsNote = _procsFailed[OpenedKey(without[0])] == FightRestore.LogMissing
                ? "This fight's log is no longer there, so its procs can't be read."
                : "This fight could not be found in your logs again, so its procs can't be read.";
        }
        else
        {
            ProcsNote = string.Create(CultureInfo.CurrentCulture, $"{gone} of these {fights.Count} fights could not be found in your logs, so their procs are missing.");
        }
    }
}
