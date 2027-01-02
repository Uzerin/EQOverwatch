using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// Retired characters: kept with all their data, but hidden from the Characters list and the other tabs' character lists, with their
// triggers off. Their items, fights, loot, tells and server records stay. One that fights again is brought back.
public sealed partial class MainViewModel
{
    /// <summary>Lists retired characters too (not saved: the list opens without them).</summary>
    [ObservableProperty]
    private bool _showRetired;

    partial void OnShowRetiredChanged(bool value) => RebuildSortedCharacters();

    [RelayCommand]
    private void RetireLog(WatchedLogConfig? log)
    {
        if (log is null)
        {
            return;
        }

        SetRetired(log, !log.IsRetired);
        RefreshAfterRetiring();
        StatusMessage = log.IsRetired
            ? $"{log.CharacterName} is retired. Tick Show retired on the Characters tab to bring it back."
            : $"{log.CharacterName} is back.";
    }

    /// <summary>When a character was retired in this session: only a fight after that brings it back.</summary>
    private readonly Dictionary<WatchedLogConfig, DateTime> _retiredAt = new();

    private void SetRetired(WatchedLogConfig log, bool retired)
    {
        log.IsRetired = retired;
        log.IsTriggerEnabled = !retired; // retired: no triggers, timers or overlays; unretired: back on
        if (retired)
        {
            _retiredAt[log] = DateTime.UtcNow;
        }
        else
        {
            _retiredAt.Remove(log);
        }
    }

    /// <summary>A retired character that hits something or is hit is being played again, so it comes back at once.</summary>
    private void UnretireFighters()
    {
        List<WatchedLogConfig>? back = null;
        foreach (WatchedLogConfig log in Logs)
        {
            if (log.IsRetired && _pipeline.Activity.LastOwnFight(log.CharacterName, log.ServerName) is var fought && fought != default
                && fought > _retiredAt.GetValueOrDefault(log))
            {
                (back ??= new()).Add(log);
            }
        }

        if (back is null)
        {
            return;
        }

        foreach (WatchedLogConfig log in back)
        {
            SetRetired(log, false);
        }

        RefreshAfterRetiring();
        StatusMessage = $"{string.Join(", ", back.Select(l => l.CharacterName))} entered combat and {(back.Count == 1 ? "is" : "are")} no longer retired.";
    }

    /// <summary>The lists that name your characters follow at once.</summary>
    private void RefreshAfterRetiring()
    {
        RebuildSortedCharacters();
        RebuildCharacterLists();
        ShowSpellCharacters();
        RebuildExperience(DateTime.UtcNow);
        RebuildMobExperience(levelsToo: true);
        ShowPlat(force: true);
        RefreshEventCharacters();
        _dkp?.OwnCharactersChanged();
        RequestSave();
    }

    /// <summary>A retired character, by name and server. Without a server, only when every character of that name is retired.</summary>
    private bool IsRetired(string character, string? server)
    {
        bool found = false;
        foreach (WatchedLogConfig log in Logs)
        {
            if (log.CharacterName.Equals(character, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(server) || log.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase)))
            {
                if (!log.IsRetired)
                {
                    return false;
                }

                found = true;
            }
        }

        return found;
    }
}
