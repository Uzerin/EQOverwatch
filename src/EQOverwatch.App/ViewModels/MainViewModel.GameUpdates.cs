using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.GameNotes;

namespace EQOverwatch.App.ViewModels;

/// <summary>One note in the Game Updates list.</summary>
public sealed record GameNoteRow(GameNote Note, string Date, bool IsNew)
{
    public string Title => Note.Title;

    public string KindText => Note.Kind switch
    {
        GameNoteKind.Hotfix => "Hotfix",
        GameNoteKind.Patch => "Patch",
        _ => "Info",
    };
}

/// <summary>One line of the selected note: a heading, a list item (indented by level) or plain text; <see cref="IsMatch"/> when it has the search words.</summary>
public sealed record GameNoteLine(string Text, bool IsHeading, double Indent, bool IsBullet, bool IsMatch)
{
    public System.Windows.Thickness Margin => new(Indent, IsHeading ? 10 : 1, 0, 1);
}

// The Game Updates tab: every EverQuest patch and hotfix note, read from the EverQuest forums by the app itself and kept on disk.
public sealed partial class MainViewModel
{
    public const int GameUpdatesTab = 9;

    private GameNoteService? _gameNotes;
    private DateTime _gameNotesLastChecked;

    /// <summary>The newest note when the tab was last opened; newer notes get a dot.</summary>
    private DateTime? _gameNotesSeenUtc;

    /// <summary>The notes marked new while the tab is open (what was new when it was opened).</summary>
    private DateTime? _gameNotesNewSince;

    public ObservableCollection<GameNoteRow> GameNoteRows { get; } = new();

    public ObservableCollection<GameNoteLine> GameNoteLines { get; } = new();

    [ObservableProperty]
    private string _gameNotesSearch = string.Empty;

    /// <summary>0 = all, 1 = patches, 2 = hotfixes.</summary>
    [ObservableProperty]
    private int _gameNotesFilter;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenGameNoteCommand))]
    private GameNoteRow? _selectedGameNote;

    [ObservableProperty]
    private string _gameNotesStatus = "Game update notes have not been read yet.";

    [ObservableProperty]
    private string _gameNoteHeader = string.Empty;

    [ObservableProperty]
    private string _nextPatchText = string.Empty;

    /// <summary>True while a note newer than the last look at the tab is waiting (a dot on the tab).</summary>
    [ObservableProperty]
    private bool _hasNewGameNotes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckGameNotesNowCommand))]
    private bool _isCheckingGameNotes;

    /// <summary>Switches on the Game Updates tab with the service that reads and keeps the notes.</summary>
    public void ConfigureGameNotes(GameNoteService service)
    {
        _gameNotes = service;
        service.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(RebuildGameNotes); // notes coming in during a long read
        RebuildGameNotes();
    }

    partial void OnGameNotesSearchChanged(string value) => RebuildGameNotes();

    partial void OnGameNotesFilterChanged(int value) => RebuildGameNotes();

    partial void OnSelectedGameNoteChanged(GameNoteRow? value) => ShowGameNote(value);

    /// <summary>Reads the forum for new notes (called with the update check, every few hours, and by the Check now button).</summary>
    public async Task CheckGameNotesAsync(bool manual = false)
    {
        if (_gameNotes is null || IsCheckingGameNotes)
        {
            return;
        }

        IsCheckingGameNotes = true;
        bool first = !_gameNotes.IsComplete; // also a first read that stopped partway and carries on now
        var progress = new Progress<string>(text => GameNotesStatus = text);
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(first ? 30 : 5));
            int added = await _gameNotes.CheckAsync(progress, cancel.Token);
            _gameNotesLastChecked = DateTime.Now;
            if (first && _gameNotes.Notes.Count > 0)
            {
                // The first read brings in years of notes: none of them is "new" (even if the tab was opened while it ran).
                _gameNotesSeenUtc = _gameNotes.Notes[0].PostedUtc;
                _gameNotesNewSince = SelectedMainTab == GameUpdatesTab ? _gameNotesSeenUtc : null;
                RequestSave();
            }

            RebuildGameNotes();
            if (added > 0 && !first && !manual)
            {
                GameNotesStatus = $"{added:N0} new note{(added == 1 ? string.Empty : "s")} · " + GameNotesStatus;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or System.IO.InvalidDataException)
        {
            RebuildGameNotes();
            GameNotesStatus = "Couldn't read the EverQuest forums right now; trying again later. " + GameNotesSummary();
        }
        finally
        {
            IsCheckingGameNotes = false;
        }
    }

    private bool CanCheckGameNotes() => _gameNotes is not null && !IsCheckingGameNotes;

    [RelayCommand(CanExecute = nameof(CanCheckGameNotes))]
    private Task CheckGameNotesNow() => CheckGameNotesAsync(manual: true);

    private bool CanOpenGameNote() => SelectedGameNote is not null;

    [RelayCommand(CanExecute = nameof(CanOpenGameNote))]
    private void OpenGameNote()
    {
        if (SelectedGameNote is { } row)
        {
            _openUrl?.Invoke(row.Note.Url);
        }
    }

    /// <summary>Opening the tab marks every note as seen (the dots stay until the tab is left).</summary>
    private void OnGameUpdatesShown()
    {
        if (_gameNotes is null)
        {
            return;
        }

        IReadOnlyList<GameNote> notes = _gameNotes.Notes;
        _gameNotesNewSince = _gameNotesSeenUtc;
        if (notes.Count > 0 && (_gameNotesSeenUtc is null || notes[0].PostedUtc > _gameNotesSeenUtc))
        {
            _gameNotesSeenUtc = notes[0].PostedUtc;
            RequestSave();
        }

        HasNewGameNotes = false;
        RebuildGameNotes();
    }

    private void RebuildGameNotes()
    {
        if (_gameNotes is null)
        {
            return;
        }

        IReadOnlyList<GameNote> notes = _gameNotes.Notes;
        DateTime? newSince = SelectedMainTab == GameUpdatesTab ? _gameNotesNewSince : _gameNotesSeenUtc;
        HasNewGameNotes = SelectedMainTab != GameUpdatesTab && _gameNotesSeenUtc is { } seen && notes.Count > 0 && notes[0].PostedUtc > seen;

        string[] words = GameNotesSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        CultureInfo c = CultureInfo.CurrentCulture;
        // Keep the chosen note, unless it was the newest: then the newest stays chosen as notes come in.
        long keep = SelectedGameNote is { } chosen && GameNoteRows.IndexOf(chosen) > 0 ? chosen.Note.Id : 0;
        var rows = notes
            .Where(n => GameNotesFilter switch
            {
                1 => n.Kind == GameNoteKind.Patch,
                2 => n.Kind == GameNoteKind.Hotfix,
                _ => true,
            })
            .Where(n => words.All(w => n.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || n.Body.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Select(n => new GameNoteRow(n, n.PostedUtc == default ? string.Empty : n.PostedUtc.ToLocalTime().ToString("MMM d, yyyy", c),
                newSince is { } since && n.PostedUtc > since))
            .ToList();

        if (!rows.Select(r => r.Note.Id).SequenceEqual(GameNoteRows.Select(r => r.Note.Id))
            || !rows.Select(r => r.IsNew).SequenceEqual(GameNoteRows.Select(r => r.IsNew)))
        {
            GameNoteRows.Clear();
            foreach (GameNoteRow row in rows)
            {
                GameNoteRows.Add(row);
            }

            SelectedGameNote = GameNoteRows.FirstOrDefault(r => r.Note.Id == keep) ?? GameNoteRows.FirstOrDefault();
        }

        ShowGameNote(SelectedGameNote);

        ShowHotZones(); // a new game update makes older sightings out of date

        DateTime? latestPatch = notes.FirstOrDefault(n => n.Kind == GameNoteKind.Patch)?.PostedUtc.ToLocalTime();
        DateTime next = GameNoteParser.NextPatchDay(DateTime.Today, latestPatch);
        NextPatchText = $"Next game update: about {next.ToString("ddd, MMM d", c)} (usually the third Wednesday of the month)";

        if (!IsCheckingGameNotes)
        {
            GameNotesStatus = GameNotesSummary();
        }
    }

    private string GameNotesSummary()
    {
        if (_gameNotes is null || _gameNotes.Notes.Count == 0)
        {
            return "Game update notes have not been read yet.";
        }

        IReadOnlyList<GameNote> notes = _gameNotes.Notes;
        CultureInfo c = CultureInfo.CurrentCulture;
        string shown = GameNoteRows.Count == notes.Count ? $"{notes.Count:N0} notes" : $"{GameNoteRows.Count:N0} of {notes.Count:N0} notes";
        string oldest = notes.Where(n => n.PostedUtc != default).Select(n => n.PostedUtc).DefaultIfEmpty().Min().ToLocalTime().ToString("MMM yyyy", c);
        string check = _gameNotesLastChecked == default ? string.Empty : $" · checked {_gameNotesLastChecked.ToString("t", c)}";
        string partial = _gameNotes.IsComplete ? string.Empty : " · still reading older notes";
        return $"{shown} since {oldest}{check}{partial}. From the EverQuest forums' Game Update Notes.";
    }

    private void ShowGameNote(GameNoteRow? row)
    {
        GameNoteLines.Clear();
        if (row is null)
        {
            GameNoteHeader = string.Empty;
            return;
        }

        GameNoteHeader = row.Note.Title;
        string[] words = GameNotesSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string raw in row.Note.Body.Split('\n'))
        {
            bool heading = raw.StartsWith("## ", StringComparison.Ordinal);
            string text = heading ? raw[3..] : raw;
            int spaces = text.Length - text.TrimStart(' ').Length;
            text = text.TrimStart(' ');
            bool bullet = text.StartsWith("• ", StringComparison.Ordinal);
            bool match = words.Length > 0 && words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            GameNoteLines.Add(new GameNoteLine(text, heading, bullet ? 8 + (spaces * 8) : 0, bullet, match));
        }

        if (row.Note.Body.Length == 0)
        {
            GameNoteLines.Add(new GameNoteLine("This note has no text; open it on the forums.", false, 0, false, false));
        }
    }
}

// The Triggers tab's /loginterval tip: shown until eqclient.ini says the game writes every log line at once.
public sealed partial class MainViewModel
{
    private DateTime _nextLogIntervalCheckUtc;

    [ObservableProperty]
    private bool _showLogIntervalTip;

    /// <summary>Reads eqclient.ini again (at most once a minute) to show or hide the tip.</summary>
    private void RefreshLogIntervalTip(bool force = false)
    {
        DateTime now = DateTime.UtcNow;
        if (!force && now < _nextLogIntervalCheckUtc)
        {
            return;
        }

        _nextLogIntervalCheckUtc = now.AddMinutes(1);
        string folder = EQOverwatch.Core.Discovery.EqDirectoryScanner.Normalize(EqFolderPath);
        ShowLogIntervalTip = folder.Length > 0 && EQOverwatch.Core.Settings.EqClientIni.LogInterval(folder) != 0;
    }
}
