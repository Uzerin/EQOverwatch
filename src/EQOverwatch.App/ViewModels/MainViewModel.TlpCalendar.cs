using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// The game's /calendar exports (EQCalendarExport*.ics in the EverQuest folder) put their unlock days on the TLP tab and the reminders.
public sealed partial class MainViewModel
{
    /// <summary>How often the EverQuest folder is looked at for new or changed calendar exports.</summary>
    private static readonly TimeSpan CalendarCheckEvery = TimeSpan.FromMinutes(1);

    private string _postsSeen = string.Empty;

    /// <summary>Puts the unlock days of downloaded News posts on the schedules when new posts came in; returns true when that ran.</summary>
    internal bool CheckTlpPosts()
    {
        IReadOnlyList<Core.GameNotes.GameNote> posts = _news?.Notes ?? Array.Empty<Core.GameNotes.GameNote>();
        string seen = posts.Count.ToString(CultureInfo.InvariantCulture) + "|" + (posts.Count > 0 ? posts.Max(p => p.Id).ToString(CultureInfo.InvariantCulture) : "0");
        if (seen == _postsSeen)
        {
            return false;
        }

        _postsSeen = seen;
        TlpServers.ApplyPosts(TlpUnlockPosts.FromPosts(posts.Select(p => (p.Title, p.PostedUtc))));
        return true;
    }

    /// <summary>"Unlock dates from your in-game /calendar exports: 6 events (December 2026)." or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTlpCalendar))]
    private string _tlpCalendarText = string.Empty;

    public bool HasTlpCalendar => TlpCalendarText.Length > 0;

    private DateTime _nextCalendarCheckUtc = DateTime.MinValue;
    private string _calendarSeen = string.Empty;

    private string CalendarFolder => string.IsNullOrWhiteSpace(EqFolderPath) ? string.Empty : Core.Discovery.EqDirectoryScanner.Normalize(EqFolderPath);

    /// <summary>Reads the exports again when one was added or changed; returns true when the TLP schedules changed.</summary>
    internal bool CheckTlpCalendar(DateTime nowUtc, bool force = false)
    {
        if (!force && nowUtc < _nextCalendarCheckUtc)
        {
            return false;
        }

        _nextCalendarCheckUtc = nowUtc + CalendarCheckEvery;
        string folder = CalendarFolder;
        List<FileInfo> files;
        try
        {
            files = folder.Length > 0 && Directory.Exists(folder)
                ? new DirectoryInfo(folder).GetFiles(TlpCalendar.FilePattern).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<FileInfo>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        string seen = folder + "|" + string.Join("|", files.Select(f => f.Name + "@" + f.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
        if (seen == _calendarSeen)
        {
            return false;
        }

        _calendarSeen = seen;
        IReadOnlyList<TlpCalendarEvent> events = TlpCalendar.ReadFolder(folder);
        int applied = TlpServers.ApplyCalendar(events);
        ReadEvents(folder);
        TlpCalendarText = applied == 0 ? string.Empty : CalendarText(applied, events);
        return true;
    }

    /// <summary>"Unlock dates from your in-game /calendar exports: 6 events (April to December 2026)."</summary>
    internal static string CalendarText(int applied, IReadOnlyList<TlpCalendarEvent> events)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        string first = events.Min(e => e.Date).ToString("MMMM yyyy", culture);
        string last = events.Max(e => e.Date).ToString("MMMM yyyy", culture);
        string months = first == last ? first : first + " to " + last;
        return $"Unlock dates from your in-game /calendar exports: {applied.ToString(culture)} {(applied == 1 ? "event" : "events")} ({months}).";
    }

    [RelayCommand]
    private void OpenCalendarFolder()
    {
        if (CalendarFolder.Length > 0)
        {
            _dialogs.ShowInFolder(CalendarFolder, select: false);
        }
    }
}
