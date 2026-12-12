using System.Windows;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.Interop;

/// <summary>The monitors' work areas, for putting windows left off screen back on one.</summary>
public static class Monitors
{
    /// <summary>Work areas in device pixels (the units of window placements).</summary>
    public static IReadOnlyList<ScreenRect> WorkAreasPx() =>
        System.Windows.Forms.Screen.AllScreens.Select(s => new ScreenRect(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Width, s.WorkingArea.Height)).ToList();

    /// <summary>Work areas in WPF units (the units of overlay positions).</summary>
    public static IReadOnlyList<ScreenRect> WorkAreasDip()
    {
        var primary = System.Windows.Forms.Screen.PrimaryScreen;
        double scale = primary is null || SystemParameters.PrimaryScreenWidth <= 0 ? 1 : primary.Bounds.Width / SystemParameters.PrimaryScreenWidth;
        return WorkAreasPx().Select(r => new ScreenRect(r.Left / scale, r.Top / scale, r.Width / scale, r.Height / scale)).ToList();
    }
}
