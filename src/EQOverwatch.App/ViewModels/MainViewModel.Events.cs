using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Events;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>One event in the list: its heading ("Happening Now" or "Coming Up"), title and "Dec 3 – Jan 7 · 13 days left".</summary>
public sealed record EventRow(GameEvent Event, string Section, string Title, string When);

/// <summary>A character whose achievements file has been read.</summary>
public sealed record EventCharacter(string Name, string Server, string Label);

/// <summary>A line under an achievement: who to talk to (a heading) or a step.</summary>
public sealed record EventStepView(string Text, bool IsStep);

/// <summary>An achievement of the event; finished ones show without their steps.</summary>
public sealed record EventAchievementView(string Mark, string Name, bool IsDone, IReadOnlyList<EventStepView> Steps);

// Game Updates' Events tab: what the in-game calendar lists (expansion unlocks are on the TLP tab), with each character's achievements.
public sealed partial class MainViewModel
{
    /// <summary>The Events tab's place among the Game Updates tabs.</summary>
    public const int EventsTab = 3;

    public const string EventsNow = "Happening Now";
    public const string EventsNext = "Coming Up";

    /// <summary>An event's end is announced this many days before it, and its start for this many days (the app may not run every day).</summary>
    private const int EventNoticeDays = 3;

    private IReadOnlyList<GameEvent> _events = GameEvents.Combine(Array.Empty<GameEvent>());
    private DateOnly _eventsBuiltFor;
    private DateOnly _eventsReminded;
    private string _eventAchievementsSeen = string.Empty;
    private HashSet<string> _eventRemindersShown = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private IReadOnlyList<EventRow> _eventRows = Array.Empty<EventRow>();

    [ObservableProperty]
    private EventRow? _selectedEvent;

    /// <summary>The selected event's description, or how to get it.</summary>
    [ObservableProperty]
    private string _eventText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<EventCharacter> _eventCharacters = Array.Empty<EventCharacter>();

    [ObservableProperty]
    private EventCharacter? _selectedEventCharacter;

    [ObservableProperty]
    private IReadOnlyList<EventAchievementView> _eventAchievements = Array.Empty<EventAchievementView>();

    /// <summary>"Achievements: 0 of 9 done", or empty when the event has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEventAchievements))]
    private string _eventAchievementsText = string.Empty;

    public bool HasEventAchievements => EventAchievementsText.Length > 0;

    /// <summary>How old the achievements are, or how to get them.</summary>
    [ObservableProperty]
    private string _eventAchievementsNote = string.Empty;

    /// <summary>A pop-up when an event starts and 3 days before it ends.</summary>
    [ObservableProperty]
    private bool _eventReminders = true;

    partial void OnSelectedEventChanged(EventRow? value) => ShowEvent();

    partial void OnSelectedEventCharacterChanged(EventCharacter? value) => ShowEvent();

    partial void OnEventRemindersChanged(bool value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    private void RestoreEvents(Core.Settings.AppSettings settings)
    {
        EventReminders = settings.EventReminders;
        _eventRemindersShown = new HashSet<string>(settings.EventsReminded ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    private void SaveEvents(Core.Settings.AppSettings settings)
    {
        settings.EventReminders = EventReminders;
        settings.EventsReminded = _eventRemindersShown.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The exports in the EverQuest folder changed.</summary>
    private void ReadEvents(string folder)
    {
        _events = GameEvents.Combine(GameEvents.ReadFolder(folder));
        _eventsBuiltFor = default;
        _eventsReminded = default;
    }

    /// <summary>Every tick: a new day or new exports rebuild the list; new achievements files are picked up while the tab is open.</summary>
    private void RefreshEvents(DateOnly today)
    {
        if (_eventsReminded != today)
        {
            _eventsReminded = today;
            RemindEvents(today);
        }

        if (_eventsBuiltFor != today)
        {
            _eventsBuiltFor = today;
            GameEvent? keep = SelectedEvent?.Event;
            EventRows = _events.Where(e => e.Last >= today)
                .OrderBy(e => e.IsOn(today) ? 0 : 1).ThenBy(e => e.IsOn(today) ? e.Last : e.First).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
                .Select(e => new EventRow(e, e.IsOn(today) ? EventsNow : EventsNext, e.Title, EventWhen(e, today))).ToList();
            SelectedEvent = EventRows.FirstOrDefault(r => keep is not null && r.Title == keep.Title && r.Event.First == keep.First) ?? EventRows.FirstOrDefault();
        }

        if (SelectedMainTab == GameUpdatesTab && SelectedGameUpdatesTab == EventsTab)
        {
            RefreshEventCharacters();
        }
    }

    /// <summary>The list and reminders as of a day (the regular refresh runs this with today).</summary>
    public void EventsOn(DateOnly today) => RefreshEvents(today);

    private void RefreshEventCharacters()
    {
        List<CharacterData> read = _characterData.All().Where(c => c.AchievementsUtc is not null && !IsRetired(c.Name, c.Server)).ToList();
        string seen = string.Join("|", read.Select(c => $"{c.Name}@{c.Server}@{c.AchievementsUtc!.Value.Ticks.ToString(CultureInfo.InvariantCulture)}"));
        if (seen == _eventAchievementsSeen)
        {
            return;
        }

        _eventAchievementsSeen = seen;
        EventCharacter? keep = SelectedEventCharacter;
        EventCharacters = read.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Server, StringComparer.OrdinalIgnoreCase)
            .Select(c => new EventCharacter(c.Name, c.Server, $"{c.Name} ({TlpServers.Find(c.Server)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(c.Server)})"))
            .ToList();
        CharacterData? newest = read.MaxBy(c => c.AchievementsUtc);
        SelectedEventCharacter = EventCharacters.FirstOrDefault(c => c == keep)
            ?? EventCharacters.FirstOrDefault(c => c.Name == newest?.Name && c.Server == newest.Server);
        ShowEvent();
    }

    private void ShowEvent()
    {
        if (SelectedEvent is not { } row)
        {
            EventText = EventAchievementsText = EventAchievementsNote = string.Empty;
            EventAchievements = Array.Empty<EventAchievementView>();
            return;
        }

        EventText = row.Event.Text.Length > 0 ? row.Event.Text
            : "To see this event's description, open /calendar in game and export its month.";
        CharacterData? data = SelectedEventCharacter is { } c ? _characterData.Find(c.Name, c.Server) : null;
        if (data?.AchievementsUtc is not { } read)
        {
            EventAchievements = Array.Empty<EventAchievementView>();
            EventAchievementsText = string.Empty;
            EventAchievementsNote = "To see what each character still needs, type /outputfile achievements in game.";
            return;
        }

        // Achievements the log has completed since the file was written count as done.
        var doneInLog = new HashSet<string>(_pipeline.Progress.AchievementsDone(data.Name, data.Server).Where(a => a.Utc > read).Select(a => a.Text),
            StringComparer.OrdinalIgnoreCase);
        List<EventAchievementView> list = GameEvents.AchievementsFor(row.Event, data.Achievements)
            .Select(a => EventAchievement(a, row.Title, a.IsDone || doneInLog.Contains(a.Name))).OrderBy(a => a.IsDone).ToList();
        CultureInfo culture = CultureInfo.CurrentCulture;
        EventAchievements = list;
        EventAchievementsText = list.Count == 0 ? string.Empty
            : $"Achievements: {list.Count(a => a.IsDone).ToString(culture)} of {list.Count.ToString(culture)} done";
        EventAchievementsNote = list.Count == 0 ? string.Empty
            : $"From {data.Name}'s achievements file of {read.ToLocalTime().ToString("MMM d", culture)}. Type /outputfile achievements in game to update it.";
    }

    public static EventAchievementView EventAchievement(AchievementEntry a, string title, bool done)
    {
        int colon = a.Name.IndexOf(": ", StringComparison.Ordinal);
        string name = colon > 0 && title.StartsWith(a.Name[..colon], StringComparison.OrdinalIgnoreCase) ? a.Name[(colon + 2)..] : a.Name;
        var steps = new List<EventStepView>();
        string giver = string.Empty;
        foreach (AchievementStep step in done ? Enumerable.Empty<AchievementStep>() : a.StepList ?? Enumerable.Empty<AchievementStep>())
        {
            // "Zoog in The Great Divide - Search for Bram Bandyboot": who and where once, their tasks under it
            Match m = GiverRegex().Match(step.Name);
            string text = m.Success ? m.Groups[2].Value : step.Name;
            if (colon > 0 && text.StartsWith(a.Name[..colon] + " - ", StringComparison.OrdinalIgnoreCase))
            {
                text = text[(colon + 3)..]; // "Frostfell - Santug's List" under Frostfell
            }

            if (m.Success && m.Groups[1].Value != giver)
            {
                steps.Add(new EventStepView(m.Groups[1].Value, false));
            }

            giver = m.Success ? m.Groups[1].Value : string.Empty;
            bool heading = !m.Success && text.EndsWith(':');
            steps.Add(heading ? new EventStepView(text, false) : new EventStepView((step.Done ? "✓ " : "• ") + text, true));
        }

        return new EventAchievementView(done ? "✓" : "○", name, done, steps);
    }

    /// <summary>"Dec 3 – Jan 7 · 13 days left", "Feb 7 – 20 · in 44 days", "Jan 9 · in 15 days".</summary>
    public static string EventWhen(GameEvent e, DateOnly today)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        // An event more than half a year away names its year, so next winter's isn't taken for this one's.
        string Year(DateOnly d) => ", " + d.Year.ToString(CultureInfo.InvariantCulture);
        bool far = e.First.DayNumber - today.DayNumber > 180 && e.First.Year != today.Year;
        string days = e.First.ToString("MMM d", culture) + (far && e.Last.Year != e.First.Year ? Year(e.First) : string.Empty);
        if (e.Last != e.First)
        {
            bool sameMonth = e.First.Month == e.Last.Month && e.First.Year == e.Last.Year;
            days += " – " + (sameMonth ? e.Last.Day.ToString(culture) : e.Last.ToString("MMM d", culture));
        }

        int until = e.First.DayNumber - today.DayNumber, left = e.Last.DayNumber - today.DayNumber;
        days += far ? Year(e.Last) : string.Empty;
        string when = until > 1 ? $"in {until.ToString(culture)} days" : until == 1 ? "tomorrow"
            : e.First == e.Last ? "today" : left == 0 ? "last day" : left == 1 ? "1 day left" : $"{left.ToString(culture)} days left";
        return $"{days} · {when}";
    }

    /// <summary>One pop-up for the events that just started and one for those that end soon, each event once.</summary>
    private void RemindEvents(DateOnly today)
    {
        if (!EventReminders)
        {
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        List<GameEvent> started = _events.Where(e => e.Reminds && e.IsOn(today) && today.DayNumber - e.First.DayNumber <= EventNoticeDays
            && _eventRemindersShown.Add(ReminderKey("start", e))).ToList();
        List<GameEvent> ending = _events.Where(e => e.Reminds && e.IsOn(today) && e.Last.DayNumber - today.DayNumber <= EventNoticeDays
            && e.Last.DayNumber - e.First.DayNumber > EventNoticeDays && _eventRemindersShown.Add(ReminderKey("end", e))).ToList();
        if (started.Count > 0)
        {
            LiveNoticeRequested?.Invoke(new NoticeInfo(started.Count == 1 ? "Event started" : "Events started",
                string.Join("\n", started.Select(e => $"{e.Title}, until {e.Last.ToString("MMM d", culture)}"))), false);
        }

        if (ending.Count > 0)
        {
            LiveNoticeRequested?.Invoke(new NoticeInfo(ending.Count == 1 ? "Event ending soon" : "Events ending soon",
                string.Join("\n", ending.Select(e => $"{e.Title}, last day {e.Last.ToString("MMM d", culture)}"))), false);
        }

        if (started.Count + ending.Count > 0)
        {
            string old = today.AddDays(-200).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _eventRemindersShown.RemoveWhere(k => k.Split('|') is not [_, { } first, _] || string.CompareOrdinal(first, old) < 0);
            SaveUnlessRestoring();
        }
    }

    private static string ReminderKey(string what, GameEvent e) =>
        $"{what}|{(what == "end" ? e.Last : e.First).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}|{e.Title}";

    [GeneratedRegex(@"^(?!Complete )(.+? in .+?) - (.+)$")]
    private static partial Regex GiverRegex();
}
