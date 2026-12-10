using Microsoft.Win32;

namespace Relay.Manager.Services;

/// <summary>Taskbar widget options shared with the native monitor through HKCU\Software\Relay.</summary>
public static class TaskbarSettings
{
    private const string KeyPath = @"Software\Relay";

    public static bool ShowOnTaskbar { get => Get("TaskbarWidget", 1) != 0; set => Set("TaskbarWidget", value ? 1 : 0); }
    public static bool BackgroundPlate { get => Get("WidgetBackground", 0) != 0; set => Set("WidgetBackground", value ? 1 : 0); }
    public static bool HideLastKnown { get => Get("HideLastKnownDevices", 0) != 0; set => Set("HideLastKnownDevices", value ? 1 : 0); }
    /// <summary>Extra gap (DPI-independent pixels) between the widget and the notification area.</summary>
    public static int Offset { get => Get("TaskbarOffset", 0); set => Set("TaskbarOffset", Math.Clamp(value, 0, 400)); }
    /// <summary>How often the native monitor polls (sleeping devices are re-checked every 20 s regardless).</summary>
    public static int PollSeconds { get => Math.Clamp(Get("PollSeconds", 60), 15, 600); set => Set("PollSeconds", Math.Clamp(value, 15, 600)); }

    private static int Get(string name, int fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, false);
            return key?.GetValue(name) is int v ? v : fallback;
        }
        catch { return fallback; }
    }

    private static void Set(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true);
        key?.SetValue(name, value, RegistryValueKind.DWord);
    }

    /// <summary>Applies changes made above to the running monitor.</summary>
    public static void Commit() => MonitorBridge.NotifySettingsChanged();
}
