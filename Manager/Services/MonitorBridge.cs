using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Relay.Manager.Services;

/// <summary>Talks to the native background monitor (Relay.Tray.exe) through posted window messages only.</summary>
public static class MonitorBridge
{
    private const uint RefreshRequest = 0x8000 + 4;   // WM_APP + 4
    private const uint SettingsChanged = 0x8000 + 5;  // WM_APP + 5: re-read HKCU\Software\Relay

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public static void Stop()
    {
        IntPtr hwnd = FindWindow("RelayWnd", null);
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool IsRunning => FindWindow("RelayWnd", null) != IntPtr.Zero;

    public static bool RequestRefresh()
    {
        IntPtr hwnd = FindWindow("RelayWnd", null);
        if (hwnd != IntPtr.Zero) return PostMessage(hwnd, RefreshRequest, IntPtr.Zero, IntPtr.Zero);
        EnsureMonitorStarted();
        return false;
    }

    public static void NotifySettingsChanged()
    {
        IntPtr hwnd = FindWindow("RelayWnd", null);
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, SettingsChanged, IntPtr.Zero, IntPtr.Zero);
    }

    public static string? EnsureMonitorStarted()
    {
        if (IsRunning) return null;
        string exe = Path.Combine(AppContext.BaseDirectory, "Relay.Tray.exe");
        if (!File.Exists(exe)) return "Relay.Tray.exe was not found next to Relay.exe.";
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
            return null;
        }
        catch (Exception ex)
        {
            return "The background monitor could not be started: " + ex.Message;
        }
    }
}
