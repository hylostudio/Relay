using System.Text.Json;
using Relay.Manager.Models;
using Relay.Manager.Rgb;

namespace Relay.Manager.Services;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Relay");
    public static string SettingsPath => Path.Combine(DataDirectory, "manager-settings.json");
    public static string SnapshotPath => Path.Combine(DataDirectory, "devices.json");
    public static ManagerSettings Load()
    {
        ManagerSettings settings;
        try
        {

            settings = File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new ManagerSettings()
                : new ManagerSettings();
        }
        catch
        {
            settings = new ManagerSettings();
        }
        settings.Lighting ??= new RgbSettings();
        settings.Macros ??= new();
        foreach (var m in settings.Macros) m.Steps ??= new();
        settings.CustomDevices ??= new List<CustomDeviceRecord>();
        settings.Drives = new Dictionary<string, DriveWarning>(settings.Drives ?? new(), StringComparer.OrdinalIgnoreCase);
        settings.MediaCardWidth = Math.Clamp(settings.MediaCardWidth, 200, 420);
        settings.StorageThresholdPercent = Math.Clamp(settings.StorageThresholdPercent, 50, 99);
        if (settings.MediaCardPosition is not ("Auto" or "Left" or "Right")) settings.MediaCardPosition = "Auto";
        // Fix5 and older stored a palette name; map the dark/light ones onto the Fluent themes.
        if (!string.IsNullOrEmpty(settings.ThemePreset))
        {
            if (settings.ThemePreset is "Light") settings.Theme = "Light";
            else if (settings.ThemePreset is "Midnight" or "Compact" or "Fluent") settings.Theme = "Dark";
            settings.ThemePreset = null;
        }
        if (settings.RefreshSeconds is not (5 or 15 or 30 or 60)) settings.RefreshSeconds = 30;
        return settings;
    }

    public static void Save(ManagerSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        string temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, SettingsPath, true);
    }

    public static BatterySnapshot? LoadSnapshot()
    {
        try
        {

            if (!File.Exists(SnapshotPath)) return null;
            // The monitor replaces the file atomically; share flags keep us from blocking its rename.
            using var stream = new FileStream(SnapshotPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<BatterySnapshot>(stream, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
