namespace EQOverwatch.Core.Settings;

/// <summary>A rectangle in device-independent units (e.g. the WPF virtual screen).</summary>
public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>Keeps a restored overlay on screen even if monitors were unplugged or the resolution changed.</summary>
public static class OverlayPlacement
{
    /// <summary>
    /// Returns <paramref name="settings"/> with size and position forced fully inside <paramref name="virtualScreen"/>.
    /// Non-finite values fall back to <paramref name="defaults"/>; the size never drops below the minimums (unless the
    /// screen itself is smaller). Visibility and lock state are preserved.
    /// </summary>
    public static OverlaySettings Clamp(
        OverlaySettings settings,
        ScreenRect virtualScreen,
        double minWidth,
        double minHeight,
        OverlaySettings defaults)
    {
        if (virtualScreen.Width <= 0 || virtualScreen.Height <= 0)
        {
            return settings;
        }

        double width = Math.Clamp(Finite(settings.Width, defaults.Width, positive: true),
            Math.Min(minWidth, virtualScreen.Width), virtualScreen.Width);
        double height = Math.Clamp(Finite(settings.Height, defaults.Height, positive: true),
            Math.Min(minHeight, virtualScreen.Height), virtualScreen.Height);

        double left = Math.Clamp(Finite(settings.Left, defaults.Left), virtualScreen.Left, virtualScreen.Right - width);
        double top = Math.Clamp(Finite(settings.Top, defaults.Top), virtualScreen.Top, virtualScreen.Bottom - height);

        return settings with { Left = left, Top = top, Width = width, Height = height };
    }

    /// <summary>
    /// Moves a window that a monitor can't show (e.g. it sits in a gap between monitors of different sizes, or its monitor is gone) onto the
    /// nearest monitor, fully inside it. A window whose top strip (<paramref name="grip"/> high, where it is dragged) overlaps a monitor by at
    /// least <paramref name="grip"/> × <paramref name="grip"/> / 2 stays where it is.
    /// </summary>
    public static ScreenRect FitToMonitors(ScreenRect window, IReadOnlyList<ScreenRect> monitors, double grip = 30)
    {
        if (monitors.Count == 0)
        {
            return window;
        }

        var strip = new ScreenRect(window.Left, window.Top, window.Width, Math.Min(grip, window.Height));
        foreach (ScreenRect m in monitors)
        {
            double w = Math.Min(strip.Right, m.Right) - Math.Max(strip.Left, m.Left);
            double h = Math.Min(strip.Bottom, m.Bottom) - Math.Max(strip.Top, m.Top);
            if (w >= Math.Min(grip, strip.Width) && h >= Math.Min(grip, strip.Height) / 2)
            {
                return window;
            }
        }

        double cx = window.Left + window.Width / 2, cy = window.Top + window.Height / 2;
        ScreenRect near = monitors.MinBy(m => Distance(m, cx, cy));
        double width = Math.Min(window.Width, near.Width), height = Math.Min(window.Height, near.Height);
        double left = Math.Clamp(window.Left, near.Left, near.Right - width);
        double top = Math.Clamp(window.Top, near.Top, near.Bottom - height);
        return new ScreenRect(left, top, width, height);
    }

    private static double Distance(ScreenRect m, double x, double y)
    {
        double dx = Math.Max(0, Math.Max(m.Left - x, x - m.Right));
        double dy = Math.Max(0, Math.Max(m.Top - y, y - m.Bottom));
        return dx * dx + dy * dy;
    }

    private static double Finite(double value, double fallback, bool positive = false) =>
        double.IsFinite(value) && (!positive || value > 0) ? value : fallback;
}
