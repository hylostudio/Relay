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
            if (File.Exists(SettingsPath))
            {
                using var file = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                settings = file.Deserialize<ManagerSettings>(JsonOptions) ?? new();
                // Existing installs predate the welcome screen.
                if (!file.RootElement.TryGetProperty("setupComplete", out _))
                {
                    settings.SetupComplete = true;
                    settings.NotifyFull = settings.NotifyCharging = settings.DeviceFlyouts;
                }
            }
            else settings = new();
        }
        catch
        {
            settings = new ManagerSettings();
        }
        settings.DeviceNames ??= new();
        settings.Forgotten ??= new();
        settings.AlertLevels ??= new();
        settings.HiddenPanelItems ??= new();
        settings.Shortcuts ??= new();
        settings.AppVolumes ??= new();
        settings.PanelColumns = Math.Clamp(settings.PanelColumns, 2, 4);
        if (settings.UpdateIntervalHours is not (1 or 6 or 12 or 24)) settings.UpdateIntervalHours = 6;
        settings.Lighting ??= new RgbSettings();
        settings.Macros ??= new();
        foreach (var m in settings.Macros) m.Steps ??= new();
        settings.CustomDevices ??= new List<CustomDeviceRecord>();
        settings.Drives = new Dictionary<string, DriveWarning>(settings.Drives ?? new(), StringComparer.OrdinalIgnoreCase);
        settings.MediaCardWidth = Math.Clamp(settings.MediaCardWidth, 200, 420);
        settings.StorageThresholdPercent = Math.Clamp(settings.StorageThresholdPercent, 50, 99);
        if (settings.MediaCardPosition is not ("Auto" or "Left" or "Right")) settings.MediaCardPosition = "Auto";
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
