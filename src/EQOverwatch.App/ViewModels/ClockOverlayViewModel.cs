using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Maps;

namespace EQOverwatch.App.ViewModels;

/// <summary>The Norrath clock overlay: the in-game time and whether it is day or night.</summary>
public sealed partial class ClockOverlayViewModel : ObservableObject
{
    private readonly NorrathClock _clock;
    private readonly Func<DateTime> _utcNow;

    [ObservableProperty]
    private string _time = "—";

    [ObservableProperty]
    private string _phase = "Type /time in game";

    [ObservableProperty]
    private bool _isNight;

    public ClockOverlayViewModel(NorrathClock clock, Func<DateTime>? utcNow = null)
    {
        _clock = clock;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public void Tick()
    {
        if (_clock.MinuteOfDay(_utcNow()) is not { } minute)
        {
            Time = "—";
            Phase = "Type /time in game";
            IsNight = false;
            return;
        }

        Time = NorrathClock.Format(minute);
        IsNight = !NorrathClock.IsDay(minute);
        Phase = IsNight ? "Night" : "Day";
    }
}
