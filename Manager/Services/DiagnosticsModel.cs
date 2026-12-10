using System.Text.Json;
using System.Text.Json.Serialization;
using Relay.Manager.Models;

namespace Relay.Manager.Services;

/// <summary>The diagnostics report format (kept free of Windows dependencies so it can be tested).</summary>
public static partial class DiagnosticsExport
{
    public const int FormatVersion = 1;

    public sealed class Report
    {
        public string Tool { get; set; } = "Relay";
        public int FormatVersion { get; set; } = DiagnosticsExport.FormatVersion;
        public string Version { get; set; } = "";
        public string CapturedUtc { get; set; } = "";
        public string Os { get; set; } = "";
        public string? MonitorSnapshotUtc { get; set; }
        public string MonitorMode { get; set; } = "";
        public List<DeviceReport> Devices { get; set; } = new();
        public List<HidReport> HidCollections { get; set; } = new();
        public MouseReport Mice { get; set; } = new();
        public List<AudioReport> AudioEndpoints { get; set; } = new();
        public List<string> LightingDevices { get; set; } = new();
        public List<DeviceNoteSnapshot> DriverNotes { get; set; } = new();
        public List<string> Errors { get; set; } = new();
        public string Privacy { get; set; } = "No device paths, serial numbers or USB port locations are included.";
    }

    public sealed class DeviceReport
    {
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string Connection { get; set; } = "";
        public string Status { get; set; } = "";
        public string? Vid { get; set; }
        public string? Pid { get; set; }
        public int Interface { get; set; } = -1;
        public string Manufacturer { get; set; } = "";
        public string Product { get; set; } = "";
        public int Collections { get; set; }
        public string CollectionDetails { get; set; } = "";
        public BatteryReport Battery { get; set; } = new();
        public bool MouseSettingsSupported { get; set; }
        public bool LightingFound { get; set; }
        public List<string> DriverNotes { get; set; } = new();
    }

    public sealed class BatteryReport
    {
        public bool Monitored { get; set; }
        public int Percent { get; set; } = -1;
        public int LastKnownPercent { get; set; } = -1;
        public bool Charging { get; set; }
        public bool Asleep { get; set; }
        public bool Connected { get; set; }
        public int Millivolts { get; set; }
        public string Source { get; set; } = "";
        public string Note { get; set; } = "";
        public string? LastUpdate { get; set; }
    }

    public sealed record HidReport(string VidPid, int Interface, string UsagePage, string Usage, int InputLength, int OutputLength,
                                   int FeatureLength, string Product, string Manufacturer, string Release);

    public sealed class MouseReport
    {
        public string Status { get; set; } = "";
        public string ScanLog { get; set; } = "";
        public List<MouseEntry> Found { get; set; } = new();
    }

    public sealed record MouseEntry(string Id, string Name, string Layout, string DpiStorage, string? CidMid, bool Answering,
                                    bool Recognized, string Diagnostics);

    public sealed record AudioReport(string Name, string Adapter, string Flow, string State, bool IsDefault, string? Vid, string? Pid,
                                     string Format, string Hardware);

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string ToJson(Report r) => JsonSerializer.Serialize(r, Json);

}
