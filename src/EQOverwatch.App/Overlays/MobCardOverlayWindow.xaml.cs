using System.Windows.Threading;
using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App.Overlays;

/// <summary>What the app knows about the mob you just /con'd. Hidden between cards while locked.</summary>
public partial class MobCardOverlayWindow : OverlayWindowBase
{
    private readonly DispatcherTimer _timer;

    public MobCardOverlayWindow(MobCardOverlayViewModel viewModel)
    {
        InitializeComponent();
        OverlayName = OverlayKind.MobCard.Title();
        DataContext = viewModel;
        // One timer per card: nothing runs between /cons, and another /con starts the ten seconds over.
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(MobCardOverlayViewModel.ShowSeconds + 0.1) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            viewModel.Tick();
        };
        void Restart()
        {
            _timer.Stop();
            _timer.Start();
        }

        viewModel.Shown += Restart;
        Loaded += (_, _) =>
        {
            if (viewModel.HasCard)
            {
                Restart();
            }
        };
        Closed += (_, _) =>
        {
            viewModel.Shown -= Restart;
            _timer.Stop();
        };
    }
}
