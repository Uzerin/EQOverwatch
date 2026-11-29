using System.Windows.Threading;
using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App.Overlays;

/// <summary>Norrath's time of day. Refreshed every second.</summary>
public partial class ClockOverlayWindow : OverlayWindowBase
{
    private readonly DispatcherTimer _timer;

    public ClockOverlayWindow(ClockOverlayViewModel viewModel)
    {
        InitializeComponent();
        OverlayName = OverlayKind.Clock.Title();
        DataContext = viewModel;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => viewModel.Tick();
        Loaded += (_, _) =>
        {
            viewModel.Tick();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }
}
