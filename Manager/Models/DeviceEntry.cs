using Relay.Manager.Rgb;

namespace Relay.Manager.Models;

public sealed class DeviceEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "Unknown device";
    public string Category { get; set; } = "Device";
    public string Connection { get; set; } = "Detected";
    public string Subtitle { get; set; } = "";
    public string Status { get; set; } = "Detected";
    public string BatteryText { get; set; } = "No battery data";
    public int Percent { get; set; } = -1;
    public int LastKnownPercent { get; set; } = -1;
    public bool Charging { get; set; }
    public bool Asleep { get; set; }
    public bool Connected { get; set; } = true;
    public int Millivolts { get; set; }
    public string Detail { get; set; } = "";
    public string LevelText { get; set; } = "";
    public bool IsBatteryMonitored { get; set; }
    public bool IsCustom { get; set; }
    public int Vid { get; set; } = -1;
    public int Pid { get; set; } = -1;
    public int InterfaceNumber { get; set; } = -1;
    public int CollectionCount { get; set; }
    public string CollectionDetails { get; set; } = "";
    public bool HasEVisionLightingCollection { get; set; }
    public string HardwareKey { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Product string as the device reports it (Name may be a friendlier model name).</summary>
    public string ProductString { get; set; } = "";
    /// <summary>Where the battery level comes from; empty when there is none.</summary>
    public string BatterySource { get; set; } = "";
    /// <summary>Why there is no battery level, when a driver or the catalog knows.</summary>
    public string BatteryNote { get; set; } = "";
    public DateTimeOffset? BatteryUpdated { get; set; }
    /// <summary>What the native drivers found out about this device (diagnostics).</summary>
    public List<string> DriverNotes { get; set; } = new();

    public bool HasLighting => HasEVisionLightingCollection || (Vid == 0x258A && Pid == 0x010C && ProductString.Contains("F75", StringComparison.OrdinalIgnoreCase));

    /// <summary>Fluent System Icons name for the device type (used with ui:SymbolIcon).</summary>
    public string Icon => Category.ToLowerInvariant() switch
    {
        "mouse" => "Cursor24",
        "keyboard" => "Keyboard24",
        "headset" or "audio" => "Headset24",
        "controller" or "gamepad" => "Games24",
        "phone" => "Phone24",
        _ => Connection.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ? "Bluetooth24" : "PlugConnected24",
    };

    public int ShownPercent => Percent >= 0 ? Percent : LastKnownPercent;

    /// <summary>"Charging · Bluetooth" style line for compact lists (quick panel, tray menu).</summary>
    public string StatusLine => string.IsNullOrWhiteSpace(Connection) || Connection == Status ? Status : $"{Status} · {Connection}";

    public string BatteryIcon => Charging ? "BatteryCharge24"
        : ShownPercent < 0 ? "Battery024"
        : ShownPercent <= 15 ? "BatteryWarning24"
        : $"Battery{Math.Clamp((ShownPercent + 5) / 10, 0, 10)}24";

    public string BatterySummary => Percent >= 0
        ? $"{(string.IsNullOrWhiteSpace(LevelText) ? Percent + "%" : LevelText)}{(Charging ? " · Charging" : "")}{(Asleep ? " · Asleep" : "")}"
        : LastKnownPercent >= 0 ? $"{(BatterySource.StartsWith("Estimated") ? "~" : "")}{LastKnownPercent}% · Last known" : "Not reported";
}


public sealed class CustomDeviceRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Category { get; set; } = "Other";
    public string Connection { get; set; } = "Not specified";
    public string Notes { get; set; } = "";
}

public sealed class DriveWarning
{
    public bool Enabled { get; set; } = true;
    public int ThresholdPercent { get; set; } = 90;
    public DateTime? LastWarnedUtc { get; set; }
}

public sealed class ManagerSettings
{
    // Appearance
    public string Theme { get; set; } = "System";        // System, Light, Dark
    public string Language { get; set; } = "";           // "" = Windows' display language; en, hu, de, pl, ja
    public string QuickPanelMaterial { get; set; } = "App";
    public string HistoryMaterial { get; set; } = "None";
    public string Backdrop { get; set; } = "Mica";        // Mica, Tabbed (Mica Alt), Acrylic, None
    public string AccentColor { get; set; } = "";         // empty = Windows accent colour
    public bool RememberVolumes { get; set; }
    public Dictionary<string, float> AppVolumes { get; set; } = new();
    public bool TopNavigation { get; set; }
    public bool CompactNavigation { get; set; }

    // Behaviour
    public bool AutoUpdate { get; set; } = true;
    public string OutputId { get; set; } = "";
    public string MicrophoneId { get; set; } = "";
    public bool InstallUpdates { get; set; }
    public int UpdateIntervalHours { get; set; } = 6;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public bool SetupComplete { get; set; }
    public bool RecordHistory { get; set; } = true;
    public bool SmartAlerts { get; set; } = true;
    public bool WarnAgain { get; set; } = true;
    public bool NotifyFull { get; set; } = true;
    public bool NotifyCharging { get; set; } = true;
    public bool ShowCardHistory { get; set; } = true;
    public bool ShowRuntime { get; set; } = true;
    public Dictionary<string, int> AlertLevels { get; set; } = new();
    public Dictionary<string, string> DeviceNames { get; set; } = new();
    public HashSet<string> Forgotten { get; set; } = new();
    public HashSet<string> HiddenPanelItems { get; set; } = new();
    public int PanelColumns { get; set; } = 3;
    public Dictionary<string, string> Shortcuts { get; set; } = new();
    public int RefreshSeconds { get; set; } = 30;
    public bool StartWithWindows { get; set; }
    public bool RunInBackground { get; set; } = true;      // keep the manager in the tray (quick panel, flyouts, music card)
    public bool BackgroundDefaultApplied { get; set; }     // the background sign-in entry was offered once
    public bool CloseToTray { get; set; } = true;
    public int LowBatteryPercent { get; set; } = 20;
    public int MonitorPollSeconds { get; set; } = 60;      // native monitor; it re-checks sleeping devices every 20 s

    // Music card on the taskbar
    public bool MediaCardOnTaskbar { get; set; } = true;
    public string MediaCardPosition { get; set; } = "Auto"; // Auto, Left (after the Widgets button), Right (next to the battery widget)
    public int MediaCardOffset { get; set; } = 12;
    public int MediaCardWidth { get; set; } = 280;
    public bool MediaCardShowWhenPaused { get; set; } = true;
    public bool MediaCardButtons { get; set; } = true;

    // System tools
    public bool StorageWarnings { get; set; } = true;
    public int StorageThresholdPercent { get; set; } = 90;
    public int StorageSnoozeHours { get; set; } = 6;
    public Dictionary<string, DriveWarning> Drives { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool TempIncludeWindowsTemp { get; set; } = true;
    public int TempMinimumAgeHours { get; set; } = 24;
    public bool TempOnlyOld { get; set; } = true;
    public bool TempIncludeRecycleBin { get; set; }
    public bool MemoryDeepClean { get; set; }

    // Macros
    public bool MacrosEnabled { get; set; } = true;
    public List<Relay.Manager.Services.Macros.Macro> Macros { get; set; } = new();

    // Flyouts
    public bool LockKeyFlyouts { get; set; }
    public bool LockKeyCaps { get; set; } = true;
    public bool LockKeyNum { get; set; } = true;
    public bool LockKeyScroll { get; set; }
    public bool DeviceFlyouts { get; set; } = true;
    public bool LowBatteryFlyouts { get; set; } = true;
    public bool WirelessOfflineFlyouts { get; set; }   // a receiver reporting its device offline counts as "disconnected" (off: treated as asleep)
    public int FlyoutDurationMs { get; set; } = 1800;
    public string FlyoutPosition { get; set; } = "Bottom"; // Bottom, Top, Center
    public bool FlyoutsHideInFullscreen { get; set; } = true;

    public RgbSettings Lighting { get; set; } = new();
    public List<CustomDeviceRecord> CustomDevices { get; set; } = new();

    // Older versions stored a palette name; kept so their settings file still loads.
    public string? ThemePreset { get; set; }
}
