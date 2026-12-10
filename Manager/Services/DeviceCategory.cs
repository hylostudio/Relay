namespace Relay.Manager.Services;

public static class DeviceCategory
{
    public static string Guess(int usagePage, int usage, string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("headset") || lower.Contains("earbud") || lower.Contains("headphone")) return "Headset";
        if (lower.Contains("mouse")) return "Mouse";
        if (lower.Contains("keyboard") || lower.Contains("sky81") || lower.Contains("magegee")) return "Keyboard";
        if (usagePage == 0x01 && usage == 0x02) return "Mouse";
        if (usagePage == 0x01 && usage == 0x06) return "Keyboard";
        if (usagePage == 0x01 && usage is 0x04 or 0x05) return "Gamepad";
        return "Other";
    }
}
