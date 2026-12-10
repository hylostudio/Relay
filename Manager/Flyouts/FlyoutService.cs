using System.Windows.Input;
using Relay.Manager.Services;
using Wpf.Ui.Controls;

namespace Relay.Manager.Flyouts;

/// <summary>Shows lock-key and device flyouts according to the user's settings.</summary>
public sealed class FlyoutService : IDisposable
{
    private FlyoutWindow? _window;
    private KeyboardHook? _hook;

    public static FlyoutService Instance { get; } = new();

    public void Start()
    {
        AppState.Current.DeviceEventRaised += OnDeviceEvent;
        ApplySettings();
    }

    /// <summary>Installs or removes the keyboard hook to match the settings.</summary>
    public void ApplySettings()
    {
        bool wantHook = AppState.Current.Settings.LockKeyFlyouts;
        if (wantHook && _hook == null) { _hook = new KeyboardHook(); _hook.LockKeyReleased += OnLockKey; }
        else if (!wantHook && _hook != null) { _hook.Dispose(); _hook = null; }
    }

    private void OnLockKey(Key key)
    {
        var s = AppState.Current.Settings;
        if (!s.LockKeyFlyouts) return;
        if (key == Key.CapsLock && !s.LockKeyCaps || key == Key.NumLock && !s.LockKeyNum || key == Key.Scroll && !s.LockKeyScroll) return;
        bool on = Keyboard.IsKeyToggled(key);
        string name = key switch { Key.CapsLock => "Caps Lock", Key.NumLock => "Num Lock", _ => "Scroll Lock" };
        Show(on ? SymbolRegular.LockClosed24 : SymbolRegular.LockOpen24, name, "", on ? Loc.T("On") : Loc.T("Off"), null);
    }

    private void OnDeviceEvent(object? sender, DeviceEvent e)
    {
        var s = AppState.Current.Settings;
        string name = string.IsNullOrWhiteSpace(e.Name) ? Loc.T("Device") : e.Name;
        int pct = e.Percent;
        double? meter = pct >= 0 ? pct / 100.0 : null;
        var icon = e.Category switch
        {
            "Mouse" => SymbolRegular.CursorClick24,
            "Keyboard" => SymbolRegular.Keyboard24,
            "Headset" => SymbolRegular.HeadphonesSoundWave24,
            "Gamepad" => SymbolRegular.Games24,
            _ => SymbolRegular.PlugConnected24,
        };
        switch (e.Kind)
        {
            case DeviceEventKind.Connected when s.DeviceFlyouts:
                Show(icon, name, pct >= 0 ? Loc.F("Connected · {0}% battery", pct) : Loc.T("Connected"), null, meter);
                break;
            case DeviceEventKind.Disconnected when s.DeviceFlyouts:
                Show(SymbolRegular.PlugDisconnected24, name, Loc.T("Disconnected"), null, null, durationMs: 3000);
                break;
            case DeviceEventKind.ChargingStarted when s.DeviceFlyouts:
                Show(SymbolRegular.BatteryCharge24, name, pct >= 0 ? Loc.F("Charging · {0}%", pct) : Loc.T("Charging"), null, meter);
                break;
            case DeviceEventKind.Charged when s.DeviceFlyouts:
                Show(SymbolRegular.BatteryCheckmark24, name, Loc.T("Fully charged"), "100%", 1.0);
                break;
            case DeviceEventKind.LowBattery when s.LowBatteryFlyouts:
                Show(SymbolRegular.BatteryWarning24, name, pct <= 5 ? Loc.F("Battery almost empty · {0}%", pct) : Loc.F("Battery low · {0}% · charge it soon", pct), null, meter, durationMs: 4000);
                break;
        }
    }

    public void Show(SymbolRegular icon, string title, string detail, string? state, double? meter, int? durationMs = null)
    {
        var s = AppState.Current.Settings;
        if (s.FlyoutsHideInFullscreen && FullscreenAppActive()) return;
        try
        {
            _window ??= new FlyoutWindow();
            _window.Present(icon, title, detail, state, meter, Math.Max(durationMs ?? 0, s.FlyoutDurationMs), s.FlyoutPosition);
        }
        catch (Exception ex)
        {
            Log.Error("Flyout", ex);
        }
    }

    /// <summary>
    /// A game, video or slide show fills the primary monitor (where flyouts appear). A full-screen
    /// window on another monitor (an OBS projector, a video on the second screen) does not count.
    /// </summary>
    private static bool FullscreenAppActive()
    {
        IntPtr taskbar = Native.FindWindow("Shell_TrayWnd", null);
        return taskbar != IntPtr.Zero && Native.FullscreenOn(taskbar, IntPtr.Zero);
    }

    public void Dispose()
    {
        _hook?.Dispose();
        _hook = null;
        _window?.Close();
        _window = null;
    }

}
