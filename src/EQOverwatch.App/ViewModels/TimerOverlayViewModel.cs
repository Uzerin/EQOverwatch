using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.App.Presentation;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;

namespace EQOverwatch.App.ViewModels;

/// <summary>The overlay right-click menu: Dismiss any alert or bar, and Snooze the custom trigger behind it.</summary>
public abstract partial class OverlayItemViewModel : ObservableObject
{
    protected OverlayItemViewModel(long id, Guid groupId)
    {
        Id = id;
        GroupId = groupId;
    }

    public long Id { get; }

    /// <summary>The trigger rule behind it (Guid.Empty when none).</summary>
    public Guid GroupId { get; }

    /// <summary>True when a custom trigger is behind it (only those can be snoozed).</summary>
    public bool CanSnooze => TimerOverlayViewModel.IsCustomTrigger?.Invoke(GroupId) == true;

    [RelayCommand]
    private void Dismiss() => TimerOverlayViewModel.DismissBar?.Invoke(Id);

    /// <summary>Minutes as text ("5", "10", "30"); "0" snoozes until the app restarts.</summary>
    [RelayCommand]
    private void Snooze(string? minutes)
    {
        if (!CanSnooze)
        {
            return;
        }

        int m = int.TryParse(minutes, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0;
        TimerOverlayViewModel.SnoozeTrigger?.Invoke(GroupId, m > 0 ? TimeSpan.FromMinutes(m) : null);
    }
}

/// <summary>One text alert in the flash banner.</summary>
public sealed partial class AlertViewModel : OverlayItemViewModel
{
    public AlertViewModel(long id, string text, Guid groupId = default)
        : base(id, groupId)
    {
        _text = text;
    }

    [ObservableProperty]
    private string _text;
}

/// <summary>One countdown bar. <see cref="Fraction"/> is 1 when it starts and drains to 0.</summary>
public sealed partial class TimerBarViewModel : OverlayItemViewModel
{
    public const double UrgentThresholdSeconds = 3.0;

    public TimerBarViewModel(long id, Guid groupId = default)
        : base(id, groupId)
    {
    }

    [ObservableProperty]
    private string _label = string.Empty;

    [ObservableProperty]
    private string _remainingText = string.Empty;

    [ObservableProperty]
    private double _fraction = 1.0;

    [ObservableProperty]
    private bool _isUrgent;

    /// <summary>A debuff's counters ("3 disease"), shown beside the label; empty for none.</summary>
    [ObservableProperty]
    private string _note = string.Empty;

    /// <summary>The short green bar shown after a "cured of" line removed the debuff.</summary>
    [ObservableProperty]
    private bool _isCured;

    /// <summary>Picks the bar color (the theme's Buffs / Debuffs / Songs / Raid Triggers color).</summary>
    [ObservableProperty]
    private TimerOverlayCategory _category;

    public void Update(ActiveTimerSnapshot snapshot, DateTime nowUtc)
    {
        Category = snapshot.Category;
        double remaining = snapshot.RemainingSeconds(nowUtc);
        Label = snapshot.Text;
        Note = snapshot.Note;
        IsCured = snapshot.Cured;
        if (snapshot.CountUp)
        {
            // A stopwatch: the time so far, and the bar fills up.
            RemainingText = OverlayFormat.Remaining(snapshot.ElapsedSeconds(nowUtc));
            Fraction = 1.0 - snapshot.FractionRemaining(nowUtc);
            IsUrgent = false;
            return;
        }

        RemainingText = OverlayFormat.Remaining(remaining);
        Fraction = snapshot.FractionRemaining(nowUtc);
        IsUrgent = !snapshot.Cured && remaining <= UrgentThresholdSeconds;
    }
}

/// <summary>
/// Drives one timer overlay. <see cref="Tick"/> reads <c>TriggerSnapshot.GetActive(utcNow)</c>, keeps only the overlay's own
/// <see cref="TimerOverlayCategory"/> (all of them when no category is given), and updates two stacked regions:
/// a flash banner of recent text alerts and a list of draining countdown bars. View models are reused between ticks.
/// </summary>
public sealed class TimerOverlayViewModel : ObservableObject
{
    /// <summary>A text alert is shown for this long (or its own duration, if that is shorter).</summary>
    public const double AlertDisplaySeconds = 4.0;

    private readonly Func<TriggerSnapshot> _source;
    private readonly Func<DateTime> _utcNow;
    private readonly TimerOverlayCategory? _category;
    private readonly Func<string, string, DateTime, bool>? _isCharacterActive;

    public TimerOverlayViewModel(
        TriggerEngineService engine, TimerOverlayCategory? category = null, Func<DateTime>? utcNow = null,
        Func<string, string, DateTime, bool>? isCharacterActive = null)
        : this(() => engine.Snapshot, utcNow, category, isCharacterActive)
    {
    }

    /// <param name="isCharacterActive">When given, bars and alerts show only for characters (name, server) it calls active (logged in); null shows them all.</param>
    public TimerOverlayViewModel(
        Func<TriggerSnapshot> source, Func<DateTime>? utcNow = null, TimerOverlayCategory? category = null,
        Func<string, string, DateTime, bool>? isCharacterActive = null)
    {
        _isCharacterActive = isCharacterActive;
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _category = category;
    }

    /// <summary>The overlay this view model feeds, or null when it shows every category.</summary>
    public TimerOverlayCategory? Category => _category;

    /// <summary>
    /// Set for one of your own overlays: it shows the triggers routed to it (whatever their category), and the built-in overlays
    /// leave those out.
    /// </summary>
    public string? CustomOverlayId { get; init; }

    private static volatile IReadOnlyDictionary<Guid, string> _routes = new Dictionary<Guid, string>();

    /// <summary>Which trigger definitions show in which of your own overlays (definition id to overlay id).</summary>
    public static void SetRoutes(IReadOnlyDictionary<Guid, string> routes) => _routes = routes;

    /// <summary>Set by the main window: removes an alert or bar now.</summary>
    public static Action<long>? DismissBar { get; set; }

    /// <summary>Set by the main window: true when the id is one of your custom triggers.</summary>
    public static Func<Guid, bool>? IsCustomTrigger { get; set; }

    /// <summary>Set by the main window: snoozes a custom trigger (null length: until the app restarts).</summary>
    public static Action<Guid, TimeSpan?>? SnoozeTrigger { get; set; }

    /// <summary>Newest alert first.</summary>
    public ObservableCollection<AlertViewModel> Alerts { get; } = new();

    /// <summary>Soonest-expiring bar first.</summary>
    public ObservableCollection<TimerBarViewModel> Bars { get; } = new();

    /// <summary>Call from the overlay's dispatcher timer (ten times a second).</summary>
    public void Tick()
    {
        DateTime now = _utcNow();
        IReadOnlyDictionary<Guid, string> routes = _routes;
        IReadOnlyList<ActiveTimerSnapshot> active;
        if (CustomOverlayId is { } mine)
        {
            active = _source().GetActive(now).Where(t => routes.TryGetValue(t.TriggerId, out string? to) && to == mine).ToArray();
        }
        else
        {
            active = _category is { } category ? _source().GetActive(now, category) : _source().GetActive(now);
            if (routes.Count > 0)
            {
                active = active.Where(t => !routes.ContainsKey(t.TriggerId)).ToArray();
            }
        }

        if (_isCharacterActive is { } isActive)
        {
            active = active.Where(t => string.IsNullOrEmpty(t.CharacterName) || isActive(t.CharacterName, t.Server, now)).ToArray();
        }

        ActiveTimerSnapshot[] alerts = active
            .Where(t => t.Kind == TimerKind.TextAlert
                        && (now - t.StartedUtc).TotalSeconds < Math.Min(AlertDisplaySeconds, t.DurationSeconds))
            .OrderByDescending(t => t.StartedUtc)
            .ThenByDescending(t => t.Id)
            .ToArray();

        ActiveTimerSnapshot[] bars = active
            .Where(t => t.Kind == TimerKind.Countdown)
            .OrderBy(t => t.ExpiresUtc)
            .ThenBy(t => t.Id)
            .ToArray();

        ObservableSync.Sync(
            Alerts, alerts,
            snapshotKey: s => s.Id,
            viewModelKey: vm => vm.Id,
            create: s => new AlertViewModel(s.Id, s.Text, s.GroupId),
            update: (vm, s) => vm.Text = s.Text);

        ObservableSync.Sync(
            Bars, bars,
            snapshotKey: s => s.Id,
            viewModelKey: vm => vm.Id,
            create: s => new TimerBarViewModel(s.Id, s.GroupId),
            update: (vm, s) => vm.Update(s, now));
    }
}
