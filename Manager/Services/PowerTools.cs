using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Relay.Manager.Services;

public sealed record PowerPlan(Guid Id, string Name, bool Active);

/// <summary>Power plans, "keep awake" and restarting Explorer: small Windows chores from the tray.</summary>
public static class PowerTools
{
    private const uint ACCESS_SCHEME = 16;
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

    [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr schemeGuid, IntPtr subGroup, uint accessFlags, uint index, byte[]? buffer, ref uint bufferSize);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subGroup, IntPtr setting, byte[]? buffer, ref uint bufferSize);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr activeScheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>Lists the power plans (Balanced, High performance, Ultimate...). Empty when Windows hides them.</summary>
    public static List<PowerPlan> Plans()
    {
        var plans = new List<PowerPlan>();
        Guid active = Guid.Empty;
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            active = Marshal.PtrToStructure<Guid>(ptr);
            LocalFree(ptr);
        }
        for (uint i = 0; i < 32; i++)
        {
            uint size = 16;
            var buffer = new byte[16];
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ACCESS_SCHEME, i, buffer, ref size) != 0) break;
            var id = new Guid(buffer);
            plans.Add(new PowerPlan(id, FriendlyName(id), id == active));
        }
        return plans;
    }

    private static string FriendlyName(Guid id)
    {
        uint size = 0;
        PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if (size == 0 || size > 4096) return id.ToString();
        var buffer = new byte[size];
        if (PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != 0) return id.ToString();
        return System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
    }

    public static bool Activate(Guid id) => PowerSetActiveScheme(IntPtr.Zero, ref id) == 0;

    /// <summary>Keeps the PC (and optionally the screen) awake while Relay runs. Call on the UI thread.</summary>
    public static bool KeepAwake { get; private set; }

    public static void SetKeepAwake(bool on, bool display = true)
    {
        KeepAwake = on;
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | (display ? ES_DISPLAY_REQUIRED : 0) : ES_CONTINUOUS);
    }

    /// <summary>
    /// Restarts the Windows shell: asks the taskbar's Explorer to exit cleanly (the same as Ctrl+Shift+right-click
    /// "Exit Explorer"), waits for it, ends it only if it hangs, then starts Explorer again.
    /// </summary>
    public static async Task RestartExplorerAsync()
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        Process? shell = null;
        if (tray != IntPtr.Zero && GetWindowThreadProcessId(tray, out uint pid) != 0)
        {
            try { shell = Process.GetProcessById((int)pid); } catch (ArgumentException) { }
            PostMessage(tray, 0x5B4, IntPtr.Zero, IntPtr.Zero); // WM_USER + 436: exit Explorer gracefully
        }
        if (shell != null)
        {
            using (shell)
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                try { await shell.WaitForExitAsync(wait.Token); }
                catch (OperationCanceledException)
                {
                    try { shell.Kill(); } catch (Exception) { }
                }
            }
        }
        await Task.Delay(600);
        if (FindWindow("Shell_TrayWnd", null) == IntPtr.Zero)
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
    }
}
