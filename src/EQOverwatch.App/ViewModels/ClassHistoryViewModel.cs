using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Roster;

namespace EQOverwatch.App.ViewModels;

/// <summary>One class change in the Class History tab.</summary>
public sealed partial class ClassHistoryRow : ObservableObject
{
    public ClassHistoryRow(ClassChange change)
    {
        Change = change;
    }

    public ClassChange Change { get; }

    public DateTime LocalTime => Change.At.ToLocalTime();

    public string FromText => LocalTime.ToString("MMM d, yyyy HH:mm", CultureInfo.CurrentCulture);

    public string Class => Change.Class;

    public string SourceText => Change.Manual ? "Added by you" : "Log";

    public bool IsManual => Change.Manual;
}

/// <summary>
/// The Class History tab: the dated class list the fight lists use (a fight uses the latest change at or before its start). You can add a
/// change anywhere in the list or remove one; fights that changed class say so.
/// </summary>
public sealed partial class ClassHistoryViewModel : ObservableObject
{
    private readonly PlayerRoster _roster;
    private readonly Func<IReadOnlyList<string>>? _fightLabels;
    private readonly Action? _beforeChange;
    private readonly Func<int>? _afterChange;

    /// <param name="fightLabels">This character's class label on each fight in the fight list (for the "N fights changed" note).</param>
    /// <param name="beforeChange">Called just before a change is made.</param>
    /// <param name="afterChange">Called just after a change: returns how many ranked kills go to the Server Class Ranking again.</param>
    public ClassHistoryViewModel(PlayerRoster roster, string characterName, string serverName, Func<IReadOnlyList<string>>? fightLabels = null,
        Action? beforeChange = null, Func<int>? afterChange = null)
    {
        _beforeChange = beforeChange;
        _afterChange = afterChange;
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        CharacterName = characterName;
        ServerName = serverName ?? string.Empty;
        _fightLabels = fightLabels;
        DateTime now = DateTime.Now;
        _newDate = now.Date;
        _newTime = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        Reload();
        _newClass = Rows.Count > 0 ? Rows[^1].Class : EqClass.Names[0];
    }

    public string CharacterName { get; }

    public string ServerName { get; }

    public ObservableCollection<ClassHistoryRow> Rows { get; } = new();

    public IReadOnlyList<string> ClassNames => EqClass.Names;

    public bool HasRows => Rows.Count > 0;

    public bool HasNoRows => Rows.Count == 0;

    [ObservableProperty]
    private DateTime? _newDate;

    /// <summary>"HH:mm" (24-hour); "8:15 PM" also works.</summary>
    [ObservableProperty]
    private string _newTime;

    [ObservableProperty]
    private string _newClass;

    [ObservableProperty]
    private string _message = string.Empty;

    public bool HasMessage => Message.Length > 0;

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));

    /// <summary>Reads the list again (the logs may have added a change).</summary>
    public void Reload()
    {
        Rows.Clear();
        foreach (ClassChange change in _roster.GetClassHistory(CharacterName, ServerName))
        {
            Rows.Add(new ClassHistoryRow(change));
        }

        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(HasNoRows));
    }

    /// <summary>The picker's date and time as a local time, or null when the time cannot be read.</summary>
    public DateTime? PickedTime()
    {
        if (NewDate is not { } day)
        {
            return null;
        }

        string text = NewTime?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return day.Date;
        }

        string[] formats = { "H:mm", "HH:mm", "H:mm:ss", "h:mm tt", "h:mmtt", "h tt", "htt" };
        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t)
            || DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out t))
        {
            return DateTime.SpecifyKind(day.Date + t.TimeOfDay, DateTimeKind.Local);
        }

        return null;
    }

    [RelayCommand]
    private void Add()
    {
        if (PickedTime() is not { } at)
        {
            Message = "Pick a date and a time like 20:15.";
            return;
        }

        IReadOnlyList<string> before = _fightLabels?.Invoke() ?? Array.Empty<string>();
        _beforeChange?.Invoke();
        if (!_roster.AddClassChange(CharacterName, ServerName, at, NewClass))
        {
            Message = $"{NewClass} from {at:MMM d, yyyy HH:mm} is already in the list.";
            return;
        }

        Reload();
        Message = ChangedNote(before, $"Added {NewClass} from {at.ToString("MMM d, yyyy HH:mm", CultureInfo.CurrentCulture)}.");
    }

    /// <summary>Fills the picker with a row's time plus a minute, so the next Add goes right after it.</summary>
    [RelayCommand]
    private void InsertBelow(ClassHistoryRow? row)
    {
        if (row is null)
        {
            return;
        }

        DateTime at = row.LocalTime.AddMinutes(1);
        NewDate = at.Date;
        NewTime = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        Message = "Set the date, time and class, then Add change.";
    }

    [RelayCommand]
    private void Remove(ClassHistoryRow? row)
    {
        if (row is null)
        {
            return;
        }

        IReadOnlyList<string> before = _fightLabels?.Invoke() ?? Array.Empty<string>();
        _beforeChange?.Invoke();
        if (!_roster.RemoveClassChange(CharacterName, ServerName, row.Change.At, row.Change.Class))
        {
            Reload();
            return;
        }

        Reload();
        Message = ChangedNote(before, $"Removed {row.Class} from {row.FromText}." +
                                      (row.IsManual ? string.Empty : " Reading the logs again will not bring it back."));
    }

    private string ChangedNote(IReadOnlyList<string> before, string done)
    {
        int resent = _afterChange?.Invoke() ?? 0;
        if (resent > 0)
        {
            done += resent == 1
                ? " 1 raid boss kill goes to the Server Class Ranking again with the new class."
                : $" {resent} raid boss kills go to the Server Class Ranking again with the new class.";
        }

        if (_fightLabels is null)
        {
            return done;
        }

        IReadOnlyList<string> after = _fightLabels();
        int changed = 0;
        for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
        {
            if (!string.Equals(before[i], after[i], StringComparison.Ordinal))
            {
                changed++;
            }
        }

        return changed switch
        {
            0 => $"{done} No fights in the list changed class.",
            1 => $"{done} 1 fight in the Encounter DPS list now shows the new class.",
            _ => $"{done} {changed} fights in the Encounter DPS list now show the new class.",
        };
    }
}
