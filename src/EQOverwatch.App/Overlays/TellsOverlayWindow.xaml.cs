using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using EQOverwatch.App.Interop;
using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App.Overlays;

/// <summary>
/// Your characters' unanswered tells. Refreshed when a tell comes or is answered; a right-click on one marks it read, also while the
/// overlay is locked: then it takes clicks only while the mouse is over a tell, and never the focus.
/// </summary>
public partial class TellsOverlayWindow : OverlayWindowBase
{
    private static readonly TimeSpan MouseInterval = TimeSpan.FromMilliseconds(100);

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _mouseTimer;
    private readonly TellsOverlayViewModel _viewModel;

    public TellsOverlayWindow(TellsOverlayViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        OverlayName = OverlayKind.Tells.Title();
        DataContext = viewModel;
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _mouseTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = MouseInterval };
        _mouseTimer.Tick += (_, _) => FollowMouse();
        void Show()
        {
            _timer.Stop();
            viewModel.Tick();
            if (viewModel.NextTick() is { } next)
            {
                _timer.Interval = next;
                _timer.Start();
            }

            _mouseTimer!.IsEnabled = viewModel.Rows.Count > 0; // no tell waiting: nothing to look for
            FollowMouse();
        }

        void Changed() => Dispatcher.BeginInvoke(DispatcherPriority.Background, Show);
        _timer.Tick += (_, _) => Show();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(LockedMouse);
        Loaded += (_, _) =>
        {
            viewModel.Watch(Changed);
            Show();
        };
        Closed += (_, _) =>
        {
            viewModel.Unwatch(Changed);
            _timer.Stop();
            _mouseTimer.Stop();
        };
    }

    /// <summary>
    /// Locked: takes clicks while the mouse is over a tell, else lets them through to the game. Nothing changes while a button is held, so
    /// a click or a camera turn ends where it began.
    /// </summary>
    private void FollowMouse()
    {
        if (!IsLocked || !IsVisible || Win32OverlayHelper.IsMouseButtonDown())
        {
            return;
        }

        bool over = Win32OverlayHelper.CursorPosition() is { } cursor && TellAt(PointFromScreen(cursor)) is not null;
        if (Win32OverlayHelper.IsClickThrough(this) == over)
        {
            Win32OverlayHelper.SetClickThrough(this, !over, neverActivate: true);
        }
    }

    /// <summary>
    /// Locked: the mouse messages are handled here, before WPF gets them, because WPF gives a clicked window the keyboard and the game
    /// would lose it.
    /// </summary>
    private IntPtr LockedMouse(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int MouseActivate = 0x0021, FirstButton = 0x0201, RightUp = 0x0205, LastButton = 0x0209, NoActivate = 3;
        if (!IsLocked)
        {
            return IntPtr.Zero;
        }

        if (message == MouseActivate)
        {
            handled = true;
            return new IntPtr(NoActivate);
        }

        if (message is >= FirstButton and <= LastButton)
        {
            handled = true;
            long at = lParam.ToInt64();
            if (message == RightUp && PresentationSource.FromVisual(this)?.CompositionTarget is { } target
                && TellAt(target.TransformFromDevice.Transform(new Point((short)(at & 0xFFFF), (short)((at >> 16) & 0xFFFF)))) is { } row)
            {
                _viewModel.MarkRead(row);
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>The tell shown at a point of this window, or null.</summary>
    public TellOverlayRow? TellAt(Point point) =>
        point.X >= 0 && point.Y >= 0 && point.X < ActualWidth && point.Y < ActualHeight
            ? (InputHitTest(point) as FrameworkElement)?.DataContext as TellOverlayRow
              ?? (InputHitTest(point) as FrameworkContentElement)?.DataContext as TellOverlayRow
            : null;

    private void OnTellRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TellOverlayRow row })
        {
            e.Handled = true;
            _viewModel.MarkRead(row);
        }
    }
}
