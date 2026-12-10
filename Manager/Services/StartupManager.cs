using Microsoft.Win32;

namespace Relay.Manager.Services;

/// <summary>Sign-in entries: the native monitor, and optionally the manager in the background (flyouts, lighting restore).</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string MonitorValue = "Relay";
    private const string ManagerValue = "Relay.Manager";

    private static string MonitorCommand => '"' + Path.Combine(AppContext.BaseDirectory, "Relay.Tray.exe") + '"';
    private static string ManagerCommand => '"' + Path.Combine(AppContext.BaseDirectory, "Relay.exe") + "\" --background";

    public static bool MonitorEnabled => Matches(MonitorValue, MonitorCommand);
    public static bool ManagerEnabled => Matches(ManagerValue, ManagerCommand);

    public static void SetMonitor(bool on) => SetValue(MonitorValue, on ? MonitorCommand : null);
    public static void SetManager(bool on) => SetValue(ManagerValue, on ? ManagerCommand : null);

    private static bool Matches(string name, string expected)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return string.Equals(key?.GetValue(name) as string, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static void SetValue(string name, string? command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (key == null) return;
        if (command != null) key.SetValue(name, command, RegistryValueKind.String);
        else key.DeleteValue(name, false);
    }
}
