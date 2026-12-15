using Microsoft.Win32;

namespace Relay.Desktop.Services;

/// <summary>One sign-in entry for the desktop and monitor.</summary>
public static class SignIn
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string MonitorValue = "Relay";
    private const string RunValue = "Relay.Manager"; // Preserve existing sign-in entries.

    private static string MonitorCommand => '"' + Path.Combine(AppContext.BaseDirectory, "Relay.Tray.exe") + '"';
    private static string RunCommand => '"' + Path.Combine(AppContext.BaseDirectory, "Relay.exe") + "\" --background";

    public static void Migrate()
    {
        if (!Matches(MonitorValue, MonitorCommand)) return;
        SetEnabled(true);
        SetValue(MonitorValue, null);
    }

    public static bool Enabled => Matches(RunValue, RunCommand);

    public static void SetEnabled(bool on) => SetValue(RunValue, on ? RunCommand : null);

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
