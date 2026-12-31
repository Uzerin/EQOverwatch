using System.Windows.Threading;
using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App.Overlays;

/// <summary>Your characters' unanswered tells. Refreshed when a tell comes or is answered.</summary>
public partial class TellsOverlayWindow : OverlayWindowBase
{
    private readonly DispatcherTimer _timer;

    public TellsOverlayWindow(TellsOverlayViewModel viewModel)
    {
        InitializeComponent();
        OverlayName = OverlayKind.Tells.Title();
        DataContext = viewModel;
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        void Show()
        {
            _timer.Stop();
            viewModel.Tick();
            if (viewModel.NextTick() is { } next)
            {
                _timer.Interval = next;
                _timer.Start();
            }
        }

        void Changed() => Dispatcher.BeginInvoke(DispatcherPriority.Background, Show);
        _timer.Tick += (_, _) => Show();
        Loaded += (_, _) =>
        {
            viewModel.Watch(Changed);
            Show();
        };
        Closed += (_, _) =>
        {
            viewModel.Unwatch(Changed);
            _timer.Stop();
        };
    }
}
