using System.Windows.Threading;
using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core;

namespace EQOverwatch.App.Overlays;

/// <summary>Flash alerts and countdown bars for one category (Buffs, Debuffs, Songs, Raid Triggers or CH Chain). Refreshed every 50ms.</summary>
public partial class TimerOverlayWindow : OverlayWindowBase
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>How often an overlay with no alerts or bars looks for new ones.</summary>
    public static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(200);

    private readonly TimerOverlayViewModel _viewModel;
    private readonly DispatcherTimer _timer;

    public TimerOverlayWindow(TimerOverlayViewModel viewModel, OverlayKind kind)
        : this(viewModel, kind.Title())
    {
    }

    /// <summary>A timer overlay with its own name (one you made yourself).</summary>
    public TimerOverlayWindow(TimerOverlayViewModel viewModel, string name)
    {
        InitializeComponent();

        OverlayName = name;
        Title = $"{AppInfo.Name} — {name}";

        _viewModel = viewModel;
        DataContext = viewModel;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = RefreshInterval };
        _timer.Tick += (_, _) =>
        {
            _viewModel.Tick();
            PeekWhileCtrl();
            // Nothing to show: look five times a second instead of twenty, so an empty overlay costs next to nothing.
            TimeSpan want = _viewModel.Alerts.Count + _viewModel.Bars.Count > 0 ? RefreshInterval : IdleInterval;
            if (_timer.Interval != want)
            {
                _timer.Interval = want;
            }
        };

        Loaded += (_, _) =>
        {
            _viewModel.Tick();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private bool _peeking;

    /// <summary>A locked overlay lets clicks through; holding Ctrl makes it take clicks (for the right-click menu) until Ctrl is let go.</summary>
    private void PeekWhileCtrl()
    {
        bool want = IsLocked && Interop.Win32OverlayHelper.IsCtrlDown();
        if (want == _peeking)
        {
            return;
        }

        if (!want && IsAnyMenuOpen())
        {
            return; // keep taking clicks while the menu is open
        }

        _peeking = want;
        Interop.Win32OverlayHelper.SetClickThrough(this, IsLocked && !want);
    }

    private static bool IsAnyMenuOpen() => System.Windows.Input.Mouse.Captured is System.Windows.Controls.ContextMenu or System.Windows.Controls.MenuItem;
}
