using Relay.Manager.Mice;
using Relay.Manager.Mice.Compx;
using Relay.Manager.Models;
using Relay.Manager.Rgb;

namespace Relay.Manager.Services;

/// <summary>
/// Ties a device from the Devices list to what Relay can change on it: its lighting (built-in
/// keyboard driver or OpenRGB) and the settings stored in a Compx mouse (VXE / ATK R1, Redragon M916).
/// </summary>
public static class DeviceLinks
{
    public static IRgbDevice? LightingFor(DeviceEntry d)
    {
        var devices = RgbService.Instance.Devices;
        if (d.Vid >= 0)
        {
            string ids = $"{d.Vid:X4}:{d.Pid:X4}";
            string path = $"vid_{d.Vid:x4}&pid_{d.Pid:x4}";
            foreach (var r in devices)
            {
                if (r.Id.Contains(ids, StringComparison.OrdinalIgnoreCase)) return r;
                // OpenRGB names the HID path (…vid_3554&pid_f58a…) in its location.
                string diag;
                try { diag = r.Diagnostics; } catch (Exception) { continue; }
                if (diag.Contains(path, StringComparison.OrdinalIgnoreCase)) return r;
            }
        }
        return devices.FirstOrDefault(r => r.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase));
    }

    public static CompxMouse? MouseFor(DeviceEntry d) =>
        d.Vid < 0 ? null : MouseService.Instance.Mice.FirstOrDefault(m => m.Id.Equals($"compx:{d.Vid:X4}:{d.Pid:X4}", StringComparison.OrdinalIgnoreCase));

    /// <summary>The device is (the receiver or cable of) a mouse whose settings Relay can edit.</summary>
    public static bool IsConfigurableMouse(DeviceEntry d) => d.Vid >= 0 && MouseService.IsKnown(d.Vid, d.Pid);

    /// <summary>The device has a lighting driver in Relay (whether or not it was scanned yet).</summary>
    public static bool MayHaveLighting(DeviceEntry d) => d.HasLighting || (d.Vid == 0x3554 && d.Pid == 0xFA09 && d.Category == "Keyboard") || (d.Vid == 0x258A && d.Pid == 0x010C && d.ProductString.Contains("F75", StringComparison.OrdinalIgnoreCase)) || LightingFor(d) != null;
}
