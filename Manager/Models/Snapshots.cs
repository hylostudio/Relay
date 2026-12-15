namespace Relay.Manager.Models;

/// <summary>What the native monitor writes to devices.json.</summary>
public sealed class BatterySnapshot
{
    public string? Updated { get; set; }
    public string TaskbarMode { get; set; } = "";
    public List<BatteryDeviceSnapshot> Devices { get; set; } = new();
    public List<HidDeviceSnapshot> HidDevices { get; set; } = new();
    /// <summary>Drivers' explanations (e.g. why a device reports no battery). No paths or serial numbers.</summary>
    public List<DeviceNoteSnapshot> Diagnostics { get; set; } = new();
}

public sealed class DeviceNoteSnapshot
{
    public int Vid { get; set; }
    public int Pid { get; set; }
    public string Device { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class BatteryDeviceSnapshot
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Via { get; set; } = "";
    public string Kind { get; set; } = "Other";
    public int Percent { get; set; } = -1;
    public int LastKnownPercent { get; set; } = -1;
    public long LastBatteryUnix { get; set; }
    public string Detail { get; set; } = "";
    public string LevelText { get; set; } = "";
    public bool Charging { get; set; }
    public bool Remembered { get; set; }
    public bool Asleep { get; set; }
    public bool Connected { get; set; } = true;
    public int Millivolts { get; set; }
    public int Vid { get; set; }
    public int Pid { get; set; }
    /// <summary>Where the level comes from ("HID battery usage", "Windows Bluetooth battery"); empty = vendor protocol driver.</summary>
    public string Source { get; set; } = "";
}

public sealed class HidDeviceSnapshot
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public int Vid { get; set; }
    public int Pid { get; set; }
    public int Interface { get; set; } = -1;
    public int UsagePage { get; set; }
    public int Usage { get; set; }
    public int InputLength { get; set; }
    public int OutputLength { get; set; }
    public int FeatureLength { get; set; }
    public bool Bluetooth { get; set; }
}
