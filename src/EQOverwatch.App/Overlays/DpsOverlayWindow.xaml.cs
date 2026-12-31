using System.Windows.Threading;
using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App.Overlays;

/// <summary>Mini DPS meter. Refreshed ten times a second from the live tracker's snapshot.</summary>
public partial class DpsOverlayWindow : OverlayWindowBase
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(100);

    private readonly DpsOverlayViewModel _viewModel;
    private readonly DispatcherTimer _timer;

    public DpsOverlayWindow(DpsOverlayViewModel viewModel)
    {
        InitializeComponent();

        OverlayName = OverlayKind.Dps.Title();

        _viewModel = viewModel;
        DataContext = viewModel;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = RefreshInterval };
        _timer.Tick += (_, _) => _viewModel.Tick();

        Loaded += (_, _) =>
        {
            _viewModel.Tick();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }
}
