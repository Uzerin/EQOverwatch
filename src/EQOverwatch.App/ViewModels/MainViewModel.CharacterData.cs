using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Discovery;
using EQOverwatch.Core.Models;

namespace EQOverwatch.App.ViewModels;

/// <summary>The Characters tab's Inventory / Spellbook / Missing spells buttons and the data window they open.</summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan StaleCharacterData = TimeSpan.FromDays(7);

    private readonly CharacterDataStore _characterData;
    private readonly Services.ICharacterDataPresenter? _characterDataPresenter;

    /// <summary>The last explanation shown when a character has no <c>/outputfile</c> data yet.</summary>
    [ObservableProperty]
    private string _characterDataStatus = string.Empty;

    /// <summary>
    /// The Characters tab's Inventory / Profile button: the character's window on its Inventory tab, with every other tab (spellbook,
    /// missing spells, key ring, focus effects, skills, tradeskills, faction) beside it. It opens even before any /outputfile file exists.
    /// </summary>
    [RelayCommand]
    private void OpenProfile(WatchedLogConfig? log)
    {
        if (log is null)
        {
            return;
        }

        _characterData.ScanAll(EqFolderPath);
        RefreshCharacterInfo();
        CharacterDataStatus = string.Empty;
        _characterDataPresenter?.Show(CreateCharacterWindow(log, CharacterDataViewModel.InventoryTab));
    }

    /// <summary>A character's window, with its focus effects, skills, tradeskills and faction, and a Forget button.</summary>
    internal CharacterDataViewModel CreateCharacterWindow(WatchedLogConfig log, int tab)
    {
        string name = log.CharacterName, server = log.ServerName;
        var vm = new CharacterDataViewModel(
            _characterData, () => EqFolderPath, name, server, () => _pipeline.Roster.GetClass(name, server), tab,
            CreateFocusViewModel(name, server), ProgressSourceFor(name, server), () => ForgetCharacterData(log))
        {
            ClassHistory = new ClassHistoryViewModel(_pipeline.Roster, name, server, () => FightClassLabels(name, server),
                () => NoteRankedClasses(name, server), () => ResendFixedClasses(name, server)),
        };
        _openProfiles.RemoveAll(r => !r.TryGetTarget(out _));
        _openProfiles.Add(new WeakReference<CharacterDataViewModel>(vm));
        return vm;
    }

    /// <summary>The character's class label on each fight in the Encounter DPS list that they are in (for the Class History note).</summary>
    internal IReadOnlyList<string> FightClassLabels(string name, string server) =>
        Encounters
            .Select(e => e.Snapshot)
            .OfType<EncounterSnapshot>()
            .Where(f => (server.Length == 0 || f.Server.Length == 0 || f.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
                        && f.Participants.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .Select(f => ClassLabelAt(name, server, f.StartTime))
            .ToList();

    [RelayCommand]
    private void OpenInventory(WatchedLogConfig? log) => OpenCharacterData(log, OutputFileKind.Inventory);

    [RelayCommand]
    private void OpenSpellbook(WatchedLogConfig? log) => OpenCharacterData(log, OutputFileKind.Spellbook);

    [RelayCommand]
    private void OpenMissingSpells(WatchedLogConfig? log) => OpenCharacterData(log, OutputFileKind.MissingSpells);

    /// <summary>Forgets what is saved for a character (inventory, spellbook, missing spells); it returns if the files are read again.</summary>
    [RelayCommand]
    private void ForgetCharacterData(WatchedLogConfig? log)
    {
        if (log is null)
        {
            return;
        }

        if (_characterData.Find(log.CharacterName, log.ServerName) is null)
        {
            CharacterDataStatus = $"Nothing is saved for {log.CharacterName}.";
            return;
        }

        if (!_dialogs.Confirm(
                "Forget saved data",
                $"Forget the inventory, spellbook and missing spells saved for {log.CharacterName}? " +
                "They come back if their /outputfile files are still in your EverQuest folder and are read again."))
        {
            return;
        }

        _characterData.Forget(log.CharacterName, log.ServerName);
        RefreshCharacterInfo();
        CharacterDataStatus = $"Forgot the saved data for {log.CharacterName}.";
    }

    private void OpenCharacterData(WatchedLogConfig? log, OutputFileKind kind)
    {
        if (log is null)
        {
            return;
        }

        // Always look at the game folder first: the files may have been written since the last time. Every character is read, because
        // the Missing spells tab also lists the scrolls the other characters carry.
        _characterData.ScanAll(EqFolderPath);
        CharacterData? data = _characterData.Find(log.CharacterName, log.ServerName);
        RefreshCharacterInfo();

        if (data is null || !data.Has(kind))
        {
            string message = NoCharacterDataMessage(log.CharacterName, kind, EqDirectoryScanner.Normalize(EqFolderPath));
            CharacterDataStatus = message;
            _characterDataPresenter?.ShowMessage($"No data for {log.CharacterName}", message);
            return;
        }

        CharacterDataStatus = string.Empty;
        int tab = kind switch
        {
            OutputFileKind.Inventory => CharacterDataViewModel.InventoryTab,
            OutputFileKind.Spellbook => CharacterDataViewModel.SpellbookTab,
            _ => CharacterDataViewModel.MissingSpellsTab,
        };

        _characterDataPresenter?.Show(CreateCharacterWindow(log, tab));
    }

    /// <summary>What to tell someone who clicks a data button before EverQuest has written the file.</summary>
    public static string NoCharacterDataMessage(string character, OutputFileKind kind, string eqFolder)
    {
        if (string.IsNullOrWhiteSpace(eqFolder))
        {
            return "Set your EverQuest folder first (Settings tab). EverQuest saves the /outputfile files there, and EQ Overwatch reads them from it.";
        }

        (string what, string command) = kind switch
        {
            OutputFileKind.Inventory => ("inventory", "/outputfile inventory"),
            OutputFileKind.Spellbook => ("spellbook", "/outputfile spellbook"),
            _ => ("missing spells", "/outputfile missingspells"),
        };

        return $"No {what} data for {character} yet.\n\nIn EverQuest, log in as {character} and type:\n\n    {command}\n\n" +
               $"Then click the button again. EverQuest saves the file in {eqFolder}.";
    }

    /// <summary>"Updated Oct 28 18:12", or "No data yet": the Characters grid's "Data from" column.</summary>
    private string DescribeCharacterData(WatchedLogConfig log)
    {
        CharacterData? data = _characterData.Find(log.CharacterName, log.ServerName);
        if (data?.NewestUtc is not { } newest)
        {
            return "No data yet";
        }

        // A week-old export is probably out of date: the character has likely changed gear or learned spells since.
        string stale = _clock().ToUniversalTime() - newest > StaleCharacterData ? " · old" : string.Empty;
        return CharacterDataViewModel.Describe(newest) + stale;
    }
}
