using System.Runtime.InteropServices;
using System.Windows;

namespace Relay.Desktop.Services;

public static class MonitorBridge
{
    private static Thread? _thread;
    private static nint _window;

    [DllImport("Relay.Native.dll", ExactSpelling = true)]
    private static extern int RelayRun(int mode);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint message, nint value, nint data);

    public static bool IsRunning => _thread?.IsAlive == true;
    public static int Diagnostics(bool dump) => RelayRun(dump ? 2 : 1);

    // The monitor owns its HWND and message loop. Never run device queries on the dispatcher.
    public static void Start()
    {
        if (IsRunning) return;
        _thread = new Thread(Run) { Name = "Relay device monitor", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private static void Run()
    {
        try
        {
            if (RelayRun(0) != 0) throw new InvalidOperationException("Could not start the device monitor.");
        }
        catch (Exception ex)
        {
            Log.Error("Device monitor", ex);
            Application.Current?.Dispatcher.BeginInvoke(() =>
                AppState.Current.Notify("Device monitor", ex.Message, isError: true));
        }
    }

    public static void Ready()
    {
        var hwnd = Native.FindWindow("RelayWnd", null);
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) _window = hwnd;
    }

    private static bool Send(uint message, nint value = 0) =>
        _window != 0 && PostMessage(_window, message, value, 0);

    public static bool RequestRefresh() => Send(0x8004);
    public static void NotifySettingsChanged() => Send(0x8005);
    public static void OutputChanged(int level) => Send(0x8006, level);

    public static void Stop()
    {
        if (!IsRunning) return;
        if (_window == 0) Ready();
        if (Send(0x0010)) _thread?.Join(2000);
        _window = 0;
    }
}
