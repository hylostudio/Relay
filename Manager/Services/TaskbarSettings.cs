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

    public static bool ShowDisconnected => Get("ShowDisconnected", 0) != 0;
    public static bool Flag(string name, bool fallback = false) => Get(name, fallback ? 1 : 0) != 0;

    public static HashSet<string> Hidden()
    {
        using var root = Registry.CurrentUser.OpenSubKey(KeyPath);
        return new(root?.GetValue("HiddenDevices") as string[] ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
    }

    public static void SetVisible(string key, bool visible)
    {
        var hidden = Hidden();
        if (visible) hidden.Remove(key);
        else hidden.Add(key);
        using var root = Registry.CurrentUser.CreateSubKey(KeyPath);
        root.SetValue("HiddenDevices", hidden.ToArray(), RegistryValueKind.MultiString);
        Commit();
    }

    public static void WriteProfile(Models.ManagerSettings settings, string? removedKey = null)
    {
        using var root = Registry.CurrentUser.CreateSubKey(KeyPath);
        using var names = root.CreateSubKey("Names");
        foreach (var (id, name) in settings.DeviceNames)
            if (id.StartsWith("battery:")) names.SetValue(id[8..], name);
        root.SetValue("Forgotten", settings.Forgotten.Where(id => id.StartsWith("battery:"))
            .Select(id => id[8..]).ToArray(), RegistryValueKind.MultiString);
        if (removedKey != null)
        {
            names.DeleteValue(removedKey, false);
            if (settings.Forgotten.Contains("battery:" + removedKey))
            {
                using var levels = root.OpenSubKey("LastKnown", true);
                levels?.DeleteValue(removedKey, false);
                SetVisible(removedKey, true);
            }
        }
        Commit();
    }

    internal static int Get(string name, int fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, false);
            return key?.GetValue(name) is int v ? v : fallback;
        }
        catch { return fallback; }
    }

    internal static void Set(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true);
        key?.SetValue(name, value, RegistryValueKind.DWord);
    }

    /// <summary>Applies changes made above to the running monitor.</summary>
    public static void Commit() => MonitorBridge.NotifySettingsChanged();
}
