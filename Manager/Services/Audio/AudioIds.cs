using System.Text.RegularExpressions;

namespace Relay.Manager.Services.Audio;

/// <summary>USB ids in Windows instance ids (no Windows dependency, so it can be tested).</summary>
public static class AudioIds
{
    /// <summary>VID / PID in an instance id ("…VID_4C4A&amp;PID_4155…"); -1 when there are none.</summary>
    public static (int Vid, int Pid) Parse(string? instance)
    {
        if (string.IsNullOrEmpty(instance)) return (-1, -1);
        var m = Regex.Match(instance, @"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})");
        return m.Success ? (Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16)) : (-1, -1);
    }

    /// <summary>The instance id without its last part (serial number or USB port location, which identifies one person's device).</summary>
    public static string Redact(string? instance)
    {
        if (string.IsNullOrEmpty(instance)) return "";
        int last = instance.LastIndexOf('\\');
        return last > 0 ? instance[..last] + "\\…" : instance;
    }
}
