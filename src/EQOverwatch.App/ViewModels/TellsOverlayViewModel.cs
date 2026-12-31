using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Progress;

namespace EQOverwatch.App.ViewModels;

/// <summary>One unanswered tell on the Tells overlay.</summary>
public sealed partial class TellOverlayRow : ObservableObject
{
    public TellOverlayRow(TellEntry tell)
    {
        Tell = tell;
    }

    public TellEntry Tell { get; }

    public string To => Tell.Character;

    public string From => Tell.From;

    public string Text => Tell.Text;

    public DateTime Utc => Tell.Utc;

    /// <summary>"now", "2m": the only part of a row that changes while it waits.</summary>
    [ObservableProperty]
    private string _ago = string.Empty;
}

/// <summary>One open dynamic zone on the Tells overlay: "Vex Thal 4:55:12", red under 15 minutes.</summary>
public sealed record DzOverlayRow(string Zone, string Remaining, bool Ending, string Members);

/// <summary>The Tells overlay: the newest unanswered tells to your characters, refreshed from the inbox.</summary>
public sealed partial class TellsOverlayViewModel : ObservableObject
{
    public const int MaxRows = 6;

    private readonly TellInbox _inbox;
    private readonly OverlayNoticeFeed? _notices;
    private readonly DynamicZoneTracker? _zones;

    /// <summary>Under this much time left a zone's timer turns red.</summary>
    public static readonly TimeSpan EndingSoon = TimeSpan.FromMinutes(15);
    private readonly Func<DateTime> _utcNow;
    private long _version = -1;
    private long _noticeVersion = -1;
    private int _noticeCount;

    public TellsOverlayViewModel(TellInbox inbox, Func<DateTime>? utcNow = null, OverlayNoticeFeed? notices = null, DynamicZoneTracker? zones = null)
    {
        _zones = zones;
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _notices = notices;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Calls <paramref name="handler"/> when a tell, roll, linkdead notice or dynamic zone comes or goes (on any thread).</summary>
    public void Watch(Action handler)
    {
        _inbox.Updated += handler;
        if (_notices is not null)
        {
            _notices.Updated += handler;
        }

        if (_zones is not null)
        {
            _zones.Updated += handler;
        }
    }

    public void Unwatch(Action handler)
    {
        _inbox.Updated -= handler;
        if (_notices is not null)
        {
            _notices.Updated -= handler;
        }

        if (_zones is not null)
        {
            _zones.Updated -= handler;
        }
    }

    /// <summary>
    /// When to <see cref="Tick"/> again with nothing new: in a second while a dynamic zone counts down, when the next notice goes away,
    /// in a minute while a tell waits (its age), or null: not until something happens.
    /// </summary>
    public TimeSpan? NextTick()
    {
        if (ZoneRows.Count > 0)
        {
            return TimeSpan.FromSeconds(1);
        }

        TimeSpan? next = Rows.Count > 0 ? TimeSpan.FromMinutes(1) : null;
        if (RecentNotices.Count > 0)
        {
            TimeSpan ends = RecentNotices.Min(n => n.Ends) - _utcNow() + TimeSpan.FromMilliseconds(50);
            ends = ends < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : ends;
            next = next is { } n && n < ends ? n : ends;
        }

        return next;
    }

    /// <summary>Rolls and linkdead players from the last 30 seconds, newest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<OverlayNotice> _recentNotices = Array.Empty<OverlayNotice>();

    [ObservableProperty]
    private IReadOnlyList<TellOverlayRow> _rows = Array.Empty<TellOverlayRow>();

    /// <summary>Your open dynamic zones, the one closing soonest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<DzOverlayRow> _zoneRows = Array.Empty<DzOverlayRow>();

    [ObservableProperty]
    private string _countText = string.Empty; // empty with nothing waiting: the locked overlay shows no line

    /// <summary>True while a tell is waiting for an answer.</summary>
    [ObservableProperty]
    private bool _hasUnanswered;

    /// <summary>Rebuilds the tells when the inbox changed; otherwise only their ages move on.</summary>
    public void Tick()
    {
        DateTime now = _utcNow();
        if (_zones is not null)
        {
            List<DzOverlayRow> zones = _zones.Current(now)
                .Select(z => new DzOverlayRow(z.Zone, Clock(z.Remaining(now)), z.Remaining(now) < EndingSoon, string.Join(", ", z.Members)))
                .ToList();
            if (!zones.SequenceEqual(ZoneRows))
            {
                ZoneRows = zones;
            }
        }

        if (_notices is not null)
        {
            IReadOnlyList<OverlayNotice> current = _notices.Current(now);
            if (_notices.Version != _noticeVersion || current.Count != _noticeCount)
            {
                _noticeVersion = _notices.Version;
                _noticeCount = current.Count;
                RecentNotices = current;
            }
        }

        if (_inbox.Version == _version)
        {
            Age(now);
            return;
        }

        _version = _inbox.Version;
        List<TellEntry> waiting = _inbox.All().Where(t => t.IsUnanswered).ToList();
        CountText = waiting.Count == 0 ? string.Empty : $"{waiting.Count} unanswered";
        HasUnanswered = waiting.Count > 0;
        Rows = waiting.Take(MaxRows).Select(t => new TellOverlayRow(t)).ToList();
        Age(now);
    }

    /// <summary>A tell was right-clicked: it leaves the overlay and no longer counts as unanswered.</summary>
    public void MarkRead(TellOverlayRow row)
    {
        if (_inbox.MarkRead(row.Tell))
        {
            _ = Task.Run(_inbox.Flush);
        }

        Tick();
    }

    private void Age(DateTime now)
    {
        foreach (TellOverlayRow row in Rows)
        {
            row.Ago = Ago(now - row.Utc);
        }
    }

    /// <summary>"4:55:12".</summary>
    public static string Clock(TimeSpan span) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}");

    public static string Ago(TimeSpan span) =>
        span.TotalMinutes < 1 ? "now"
        : span.TotalHours < 1 ? ((int)span.TotalMinutes).ToString(CultureInfo.CurrentCulture) + "m"
        : span.TotalDays < 1 ? ((int)span.TotalHours).ToString(CultureInfo.CurrentCulture) + "h"
        : ((int)span.TotalDays).ToString(CultureInfo.CurrentCulture) + "d";
}
