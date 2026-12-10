namespace Relay.Manager.Models;

/// <summary>What Relay knows about a specific product beyond what Windows reports.</summary>
public sealed record KnownDevice(string Model, string Category, string Connection, string BatteryNote)
{
    /// <summary>Battery life per charge from the manufacturer, for the usage-time estimate (null = unknown).</summary>
    public double? BatteryHours { get; init; }
}

/// <summary>
/// Products identified by their USB ids AND their product string: vendor ids such as Jieli's 4C4A are
/// reused by many unrelated products, so the ids alone never decide.
/// </summary>
public static class KnownDevices
{
    public static KnownDevice? Match(int vid, int pid, string? product)
    {
        string p = (product ?? "").ToLowerInvariant();
        if (vid == 0x4C4A && pid == 0x4155 && (p.Contains("igh-5000") || p.Contains("igh5000")))
        {
            return new KnownDevice(
                "ISY IGH-5000", "Headset", "2.4 GHz USB receiver",
                "Not reported: the IGH-5000's receiver exposes only media keys (HID Consumer Control) and audio. It has no battery " +
                "report over USB, so Relay shows no level instead of a guessed one. For a level, switch the headset to Bluetooth mode (press On/Off twice) and pair it " +
                "with this PC: Windows' battery level is then shown if the headset sends one. Headset's own signals (manual): voice prompt and red LED flash below 3.3 V, " +
                "switch-off below 3.1 V, red LED while charging, blue when full.") { BatteryHours = 33 };
        }
        return null;
    }
}
