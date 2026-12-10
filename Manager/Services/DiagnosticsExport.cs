using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Relay.Manager.Mice;
using Relay.Manager.Models;
using Relay.Manager.Rgb;
using Relay.Manager.Rgb.Hid;
using Relay.Manager.Services.Audio;

namespace Relay.Manager.Services;

/// <summary>
/// Everything needed to work out why a device is not detected or shows no battery, in one JSON file.
/// Read-only: it only enumerates (HID attributes and capabilities, Core Audio properties) and copies
/// what the monitor and the mouse scan already found. Device paths and serial numbers are left out.
/// </summary>
public static partial class DiagnosticsExport
{
    private static string H(int v) => v.ToString("X4");

    /// <summary>Collects the report. Blocking (HID strings, a mouse rescan): call from a worker thread with a copy of the device list.</summary>
    public static Report Build(IReadOnlyList<DeviceEntry> devices, bool rescanMice = true)
    {
        var r = new Report
        {
            Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "",
            CapturedUtc = DateTimeOffset.UtcNow.ToString("O"),
            Os = Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " x64" : ""),
        };
        var state = AppState.Current;
        r.MonitorSnapshotUtc = state.Updated?.ToUniversalTime().ToString("O");
        r.MonitorMode = state.Snapshot?.TaskbarMode ?? "monitor not running (no devices.json)";
        r.DriverNotes = state.Snapshot?.Diagnostics ?? new();

        foreach (var d in devices)
        {
            r.Devices.Add(new DeviceReport
            {
                Name = d.Name, Category = d.Category, Connection = d.Connection, Status = d.Status,
                Vid = d.Vid >= 0 ? H(d.Vid) : null, Pid = d.Pid >= 0 ? H(d.Pid) : null, Interface = d.InterfaceNumber,
                Manufacturer = d.Manufacturer, Product = d.ProductString, Collections = d.CollectionCount, CollectionDetails = d.CollectionDetails,
                MouseSettingsSupported = DeviceLinks.IsConfigurableMouse(d), LightingFound = DeviceLinks.LightingFor(d) != null,
                DriverNotes = d.DriverNotes.ToList(),
                Battery = new BatteryReport
                {
                    Monitored = d.IsBatteryMonitored, Percent = d.Percent, LastKnownPercent = d.LastKnownPercent, Charging = d.Charging,
                    Asleep = d.Asleep, Connected = d.Connected, Millivolts = d.Millivolts, Source = d.BatterySource,
                    Note = d.BatteryNote, LastUpdate = d.BatteryUpdated?.ToUniversalTime().ToString("O"),
                },
            });
        }

        try
        {
            foreach (var c in HidCollection.Enumerate())
                r.HidCollections.Add(new HidReport($"{c.Vid:X4}:{c.Pid:X4}", c.Interface, H(c.UsagePage), H(c.Usage), c.InputLength,
                    c.OutputLength, c.FeatureLength, c.Product, c.Manufacturer, H(c.Version)));
        }
        catch (Exception ex) { r.Errors.Add("HID enumeration: " + ex.Message); Log.Error("Diagnostics: HID", ex); }

        try
        {
            if (rescanMice) MouseService.Instance.RefreshAsync().GetAwaiter().GetResult();
            r.Mice.Status = MouseService.Instance.Status;
            r.Mice.ScanLog = MouseService.Instance.ScanLog;
            foreach (var m in MouseService.Instance.Mice)
                r.Mice.Found.Add(new MouseEntry(m.Id, m.Name, m.Layout.ToString(), m.DpiCodec.ToString(),
                    m.CidMid is { } cm ? $"{cm.Cid},{cm.Mid}" : null, m.Settings != null, m.Recognized, m.Diagnostics));
        }
        catch (Exception ex) { r.Errors.Add("Mouse scan: " + ex.Message); Log.Error("Diagnostics: mice", ex); }

        try
        {
            foreach (var e in CoreAudio.Endpoints())
                r.AudioEndpoints.Add(new AudioReport(e.Name, e.Adapter, e.IsCapture ? "Capture" : "Playback", e.State, e.IsDefault,
                    e.Vid >= 0 ? H(e.Vid) : null, e.Pid >= 0 ? H(e.Pid) : null, e.Format, e.InstanceId));
        }
        catch (Exception ex) { r.Errors.Add("Audio endpoints: " + ex.Message); Log.Error("Diagnostics: audio", ex); }

        try
        {
            foreach (var l in RgbService.Instance.Devices) r.LightingDevices.Add($"{l.Name} ({l.Id})");
        }
        catch (Exception ex) { r.Errors.Add("Lighting: " + ex.Message); }
        return r;
    }

    /// <summary>A plain-text version of the report for the Diagnostics page.</summary>
    public static string ToText(Report r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Relay {r.Version} · {r.Os} · captured {r.CapturedUtc}");
        sb.AppendLine($"Monitor: {r.MonitorMode}{(r.MonitorSnapshotUtc != null ? $", last poll {r.MonitorSnapshotUtc}" : "")}");
        sb.AppendLine();
        sb.AppendLine("DEVICES");
        foreach (var d in r.Devices)
        {
            sb.AppendLine($"• {d.Name} [{d.Category}] {d.Connection} · {d.Status}" + (d.Vid != null ? $" · {d.Vid}:{d.Pid}" : ""));
            sb.AppendLine($"    battery: {(d.Battery.Monitored ? (d.Battery.Percent >= 0 ? (d.Battery.Source.StartsWith("Estimated") ? "~" : "") + d.Battery.Percent + "%" : "no level now") + $" via {d.Battery.Source}" : "not reported")}" +
                          (d.MouseSettingsSupported ? " · mouse settings supported" : "") + (d.LightingFound ? " · lighting found" : ""));
            if (d.Battery.Monitored) sb.AppendLine($"    last reading: {d.Battery.LastUpdate ?? "unknown"} · last known: {d.Battery.LastKnownPercent}% · voltage: {(d.Battery.Millivolts > 0 ? d.Battery.Millivolts + " mV" : "not reported")}");
            foreach (var n in d.DriverNotes) sb.AppendLine("    note: " + n);
        }
        sb.AppendLine();
        sb.AppendLine("MOUSE SCAN");
        sb.AppendLine(r.Mice.Status);
        sb.AppendLine(r.Mice.ScanLog.TrimEnd());
        sb.AppendLine();
        sb.AppendLine("AUDIO ENDPOINTS");
        foreach (var a in r.AudioEndpoints)
            sb.AppendLine($"• {a.Flow}: {a.Name}{(a.IsDefault ? " (default)" : "")} · {a.State} · {a.Format}" + (a.Vid != null ? $" · {a.Vid}:{a.Pid}" : ""));
        sb.AppendLine();
        sb.AppendLine($"HID COLLECTIONS ({r.HidCollections.Count})");
        foreach (var h in r.HidCollections)
            sb.AppendLine($"  {h.VidPid} MI {h.Interface,2} {h.UsagePage}:{h.Usage} in {h.InputLength,3} out {h.OutputLength,3} feat {h.FeatureLength,3}  {h.Product}");
        if (r.Errors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("ERRORS");
            foreach (var e in r.Errors) sb.AppendLine("  " + e);
        }
        return sb.ToString();
    }
}
