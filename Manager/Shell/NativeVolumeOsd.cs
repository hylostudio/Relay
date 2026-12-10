using System.Runtime.InteropServices;
using Relay.Manager.Services;

namespace Relay.Manager.Shell;

/// <summary>
/// Moves the Windows 11 volume indicator out of sight while Relay's volume flyout shows, and brings it
/// back when the flyout hides (or Relay exits). Same steps as FluentFlyout's HideVolumeOsd /
/// ShowVolumeOsd (derived from gpkgpk/HideVolumeOSD): the indicator is the Explorer XAML island whose
/// content bridge has an input site with a real size.
/// </summary>
public static class NativeVolumeOsd
{
    private static readonly object Gate = new();
    private static IntPtr _island;
    private static int _originalExStyle;
    private static bool _hidden;

    public static void Hide()
    {
        lock (Gate)
        {
            try
            {
                if (_island != IntPtr.Zero && IsWindow(_island) && Tuck(_island)) return;
                IntPtr found = Find();
                if (found == IntPtr.Zero)
                {
                    Log.Info("Volume flyout: Windows volume indicator not found (it appears after the first volume change).");
                    return;
                }
                _island = found;
                _originalExStyle = GetWindowLong(found, GWL_EXSTYLE);
                Tuck(found);
            }
            catch (Exception ex)
            {
                Log.Error("Hide Windows volume indicator", ex);
            }
        }
    }

    public static void Restore()
    {
        lock (Gate)
        {
            if (_island == IntPtr.Zero || !_hidden) return;
            try
            {
                if (IsWindow(_island))
                {
                    SetWindowLong(_island, GWL_EXSTYLE, _originalExStyle);
                    SetWindowPos(_island, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                    ShowWindow(_island, SW_SHOWNOACTIVATE);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Restore Windows volume indicator", ex);
            }
            _hidden = false;
        }
    }

    private static bool Tuck(IntPtr hwnd)
    {
        Marshal.SetLastPInvokeError(0);
        int prev = SetWindowLong(hwnd, GWL_EXSTYLE, _originalExStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT);
        if (prev == 0 && Marshal.GetLastPInvokeError() != 0) return false;
        if (!SetWindowPos(hwnd, IntPtr.Zero, -99999, -99999, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE)) return false;
        ShowWindow(hwnd, SW_SHOWMINNOACTIVE);
        _hidden = true;
        return true;
    }

    private static IntPtr Find()
    {
        IntPtr island = IntPtr.Zero;
        while ((island = FindWindowEx(IntPtr.Zero, island, "XamlExplorerHostIslandWindow", null)) != IntPtr.Zero)
        {
            IntPtr bridge = FindWindowEx(island, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", "DesktopWindowXamlSource");
            if (bridge == IntPtr.Zero) continue;
            IntPtr input = FindWindowEx(bridge, IntPtr.Zero, "Windows.UI.Input.InputSite.WindowClass", null);
            if (input == IntPtr.Zero) continue;
            ShowWindow(input, SW_SHOWNOACTIVATE);
            if (GetWindowRect(input, out var r) && !(r.Left == 0 && r.Top == 0 && r.Right == 0 && r.Bottom == 0)) return island;
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private const int GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private const int SW_SHOWMINNOACTIVE = 7, SW_SHOWNOACTIVATE = 4;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
}
