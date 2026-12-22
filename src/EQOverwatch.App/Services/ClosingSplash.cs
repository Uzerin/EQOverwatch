using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace EQOverwatch.App.Services;

/// <summary>
/// The small "Closing…" window shown while the app shuts down, so it never looks frozen. It runs on its own UI thread: the shutdown's saving
/// and stopping block the main one, and this window keeps drawing (its bar keeps moving) meanwhile. It opens where the app's window was and
/// is a normal window, so it doesn't cover the game: with the app minimized it is only on the taskbar.
/// </summary>
public sealed class ClosingSplash
{
    private static readonly Brush Back = Frozen(0x14, 0x16, 0x1B);
    private static readonly Brush Edge = Frozen(0x2C, 0x31, 0x3B);
    private static readonly Brush Text = Frozen(0xCF, 0xD6, 0xDD);
    private static readonly Brush Dim = Frozen(0x7D, 0x85, 0x90);
    private static readonly Brush Bright = Frozen(0xFF, 0xFF, 0xFF);
    private static readonly Brush Accent = Frozen(0x63, 0x66, 0xF1);
    private static readonly Brush Done = Frozen(0x3F, 0xB9, 0x50);

    private const double SplashWidth = 420;

    private readonly string[] _steps;
    private readonly Rect? _app;
    private readonly ManualResetEventSlim _ready = new();
    private Dispatcher? _dispatcher;
    private Window? _window;
    private TextBlock[] _lines = Array.Empty<TextBlock>();
    private int _current = -1;

    /// <summary>The one being shown, closed at the very end of the app's exit.</summary>
    public static ClosingSplash? Current { get; private set; }

    public const int UploadStep = 0;
    public const int SaveStep = 1;
    public const int StopStep = 2;

    private ClosingSplash(string title, bool upload, Rect? app)
    {
        _app = app;
        _steps = new[]
        {
            upload ? "Uploading shared data" : string.Empty,
            "Saving fight history and settings",
            "Stopping log watching",
        };
        var thread = new Thread(() => Run(title)) { IsBackground = true, Name = "Closing window" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(3));
    }

    /// <summary>
    /// Opens the window (once) in the middle of <paramref name="app"/>, the app's window; call before hiding that one.
    /// <paramref name="upload"/> adds the upload step.
    /// </summary>
    public static ClosingSplash Show(string title, bool upload, Window app) => Current ??= new ClosingSplash(title, upload, BoundsOf(app));

    /// <summary>Where a window is on the screens (also when maximized), or null when it is minimized or hidden.</summary>
    public static Rect? BoundsOf(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.IsVisible || window.WindowState == WindowState.Minimized
            || PresentationSource.FromVisual(window)?.CompositionTarget is not { } target)
        {
            return null;
        }

        // The part below the title bar, which is what PointToScreen counts from.
        Point corner = target.TransformFromDevice.Transform(window.PointToScreen(new Point(0, 0)));
        Size size = window.Content is FrameworkElement { ActualWidth: > 0 } inside
            ? new Size(inside.ActualWidth, inside.ActualHeight)
            : new Size(window.ActualWidth, window.ActualHeight);
        return new Rect(corner, size);
    }

    /// <summary>The top left corner that puts a window of this size in the middle of <paramref name="app"/>.</summary>
    public static Point CenterOn(Rect app, double width, double height) =>
        new(app.X + (app.Width - width) / 2, app.Y + (app.Height - height) / 2);

    /// <summary>Marks the steps before <paramref name="step"/> done and that one as running.</summary>
    public void Step(int step) => _dispatcher?.BeginInvoke(() =>
    {
        _current = step;
        for (int i = 0; i < _lines.Length; i++)
        {
            if (_lines[i].Tag is not int index)
            {
                continue;
            }

            bool done = index < step;
            bool now = index == step;
            _lines[i].Text = (done ? "✓  " : now ? "●  " : "○  ") + _steps[index] + (now ? "…" : string.Empty);
            _lines[i].Foreground = done ? Done : now ? Bright : Dim;
        }
    });

    /// <summary>Closes the window and ends its thread.</summary>
    public static void CloseCurrent()
    {
        ClosingSplash? splash = Current;
        Current = null;
        if (splash?._dispatcher is { } d && !d.HasShutdownStarted)
        {
            d.BeginInvoke(() =>
            {
                splash._window?.Close();
                d.BeginInvokeShutdown(DispatcherPriority.Background);
            });
        }
    }

    private void Run(string title)
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        var panel = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Bright });
        panel.Children.Add(new TextBlock { Text = "Closing…", FontSize = 16, Foreground = Bright, Margin = new Thickness(0, 14, 0, 0) });
        panel.Children.Add(new ProgressBar
        {
            IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 10, 0, 0), Foreground = Accent, Background = Frozen(0x26, 0x2A, 0x33),
            BorderThickness = new Thickness(0),
        });
        var lines = new List<TextBlock>();
        var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        for (int i = 0; i < _steps.Length; i++)
        {
            if (_steps[i].Length == 0)
            {
                continue;
            }

            var line = new TextBlock { Text = "○  " + _steps[i], FontSize = 14, Foreground = Dim, Margin = new Thickness(0, 2, 0, 2), Tag = i };
            lines.Add(line);
            list.Children.Add(line);
        }

        _lines = lines.ToArray();
        panel.Children.Add(list);
        if (_steps[UploadStep].Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Uploads take up to 10 seconds. Anything not sent goes at the next sync.", FontSize = 12, Foreground = Dim,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
            });
        }

        _window = new Window
        {
            Title = title + " is closing",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = false,
            Background = Back,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            Width = SplashWidth,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowState = _app is null ? WindowState.Minimized : WindowState.Normal,
            ShowInTaskbar = true,
            ShowActivated = false,
            Foreground = Text,
            FontFamily = new FontFamily("Segoe UI"),
            Content = panel,
        };
        if (_app is { } app)
        {
            // The height is known once the window has measured its text.
            Place(app, 200);
            _window.SizeChanged += (_, e) => Place(app, e.NewSize.Height);
        }

        _window.Show();
        if (_current >= 0)
        {
            Step(_current);
        }

        _ready.Set();
        Dispatcher.Run();
    }

    private void Place(Rect app, double height)
    {
        Point corner = CenterOn(app, SplashWidth, height);
        // With the app mostly off the screen, the nearest screen's edge.
        var fit = Core.Settings.OverlayPlacement.FitToMonitors(new Core.Settings.ScreenRect(corner.X, corner.Y, SplashWidth, height), Interop.Monitors.WorkAreasDip());
        _window!.Left = fit.Left;
        _window.Top = fit.Top;
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
