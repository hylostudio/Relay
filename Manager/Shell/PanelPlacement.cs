using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Relay.Manager.Services;

namespace Relay.Manager.Shell;

/// <summary>Puts a pop-up (quick panel, volume mixer) where Windows puts its own flyouts.</summary>
public static class PanelPlacement
{
    /// <summary>Above the notification area of the monitor the cursor is on, or centred above <paramref name="anchor"/>.</summary>
    public static void Place(Window window, Native.RECT? anchor = null)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.GetCursorPos(out var cursor);
        if (anchor is { } a) cursor = new Native.POINT { X = (a.Left + a.Right) / 2, Y = (a.Top + a.Bottom) / 2 };
        IntPtr monitor = Native.MonitorFromPoint(cursor, Native.MONITOR_DEFAULTTOPRIMARY);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref mi)) return;
        var work = mi.rcWork;
        var full = mi.rcMonitor;
        // Two passes: moving to a monitor with another DPI rescales the window after the first move.
        for (int pass = 0; pass < 2; pass++)
        {
            double scale = Math.Max(96, Native.GetDpiForWindow(hwnd)) / 96.0;
            window.MaxHeight = Math.Max(300, work.Height / scale - 24);
            window.UpdateLayout();
            int w = (int)Math.Ceiling(window.ActualWidth * scale), h = (int)Math.Ceiling(window.ActualHeight * scale);
            int gap = (int)Math.Round(12 * scale);
            int x = work.Right - w - gap;
            int y = work.Bottom - h - gap;
            if (work.Top > full.Top) y = work.Top + gap;                                    // taskbar at the top
            else if (work.Left > full.Left) x = work.Left + gap;                            // taskbar on the left
            else if (work.Bottom == full.Bottom && work.Right == full.Right) y -= (int)(48 * scale); // auto-hide taskbar
            if (anchor is { } an) x = (an.Left + an.Right) / 2 - w / 2;                     // centred over the anchor
            x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
            y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
    }
}
