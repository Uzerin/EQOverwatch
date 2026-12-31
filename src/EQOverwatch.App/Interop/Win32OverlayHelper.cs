using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace EQOverwatch.App.Interop;

/// <summary>
/// Win32 extended-window-style plumbing for the overlays. A "locked" overlay is layered, transparent to mouse input
/// (clicks fall through to EverQuest), hidden from Alt+Tab and never takes focus; an "unlocked" overlay is a normal
/// interactive window so it can be dragged and resized.
/// </summary>
public static class Win32OverlayHelper
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_LAYERED = 0x00080000;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    /// <summary>
    /// Applies (or removes) click-through on <paramref name="window"/>. Always sets WS_EX_LAYERED and WS_EX_TOOLWINDOW.
    /// When click-through is on it also sets WS_EX_TRANSPARENT and WS_EX_NOACTIVATE so the overlay can never steal focus
    /// from the game; turning it off clears both so the window can be moved and resized.
    /// With <paramref name="neverActivate"/> the window takes clicks without taking the focus from the game.
    /// Creates the native window handle if the window has not been shown yet.
    /// </summary>
    public static void SetClickThrough(Window window, bool isClickThrough, bool neverActivate = false)
    {
        ArgumentNullException.ThrowIfNull(window);

        IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
        long style = GetExStyle(hwnd);

        style |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
        if (isClickThrough)
        {
            style |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        }
        else
        {
            style &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
            style |= neverActivate ? WS_EX_NOACTIVATE : 0;
        }

        SetExStyle(hwnd, style);
    }

    /// <summary>True when the window currently has WS_EX_TRANSPARENT set.</summary>
    public static bool IsClickThrough(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        return hwnd != IntPtr.Zero && (GetExStyle(hwnd) & WS_EX_TRANSPARENT) != 0;
    }

    private static long GetExStyle(IntPtr hwnd) =>
        IntPtr.Size == 8
            ? GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64()
            : GetWindowLong32(hwnd, GWL_EXSTYLE);

    private static void SetExStyle(IntPtr hwnd, long style)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(style));
        }
        else
        {
            SetWindowLong32(hwnd, GWL_EXSTYLE, (int)style);
        }
    }

    /// <summary>True while either Ctrl key is held (read from the keyboard itself, so it works while the game has focus).</summary>
    public static bool IsCtrlDown() => (GetAsyncKeyState(0x11) & 0x8000) != 0;

    /// <summary>True while the left or right mouse button is held, in any program.</summary>
    public static bool IsMouseButtonDown() => ((GetAsyncKeyState(0x01) | GetAsyncKeyState(0x02)) & 0x8000) != 0;

    /// <summary>Where the mouse is on the screen, in pixels (also over other programs), or null.</summary>
    public static Point? CursorPosition() => GetCursorPos(out NativePoint p) ? new Point(p.X, p.Y) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    // 32-bit processes do not export the *Ptr variants.
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);
}
