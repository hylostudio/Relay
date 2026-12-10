using Microsoft.Win32;

namespace Relay.Manager.Services;

/// <summary>
/// The usage-time battery estimate for devices whose receiver reports no level (Device settings &gt; Battery).
/// The settings live in HKCU\Software\Relay\Estimates\&lt;VVVVPPPP&gt;, where the native monitor
/// (src/drivers/estimate.cpp) counts the time the receiver is connected and reports "~NN%".
/// </summary>
public static class BatteryEstimates
{
    private const string Root = @"Software\Relay\Estimates";

    public sealed class Config
    {
        public int Vid { get; init; }
        public int Pid { get; init; }
        public bool Enabled { get; set; }
        public bool Paused { get; set; }
        public string Name { get; set; } = "";
        /// <summary>Native DeviceKind: 1 mouse, 2 headset, 3 keyboard, 4 gamepad, 5 phone, 0 other.</summary>
        public int Kind { get; set; } = 2;
        public double Hours { get; set; } = 33;
        /// <summary>Assume fully charged after the receiver was away this long (0 = never).</summary>
        public int AutoChargeHours { get; set; }
        public long ChargedAt { get; set; }
        public long UsedSeconds { get; set; }
        public long LastSeen { get; set; }

        public int Percent => Hours <= 0 ? -1 : (int)Math.Ceiling(Math.Max(0, Hours * 3600 - UsedSeconds) * 100 / (Hours * 3600));
        public double UsedHours => UsedSeconds / 3600.0;
    }

    private static string Key(int vid, int pid) => $@"{Root}\{vid:X4}{pid:X4}";

    public static Config? Get(int vid, int pid)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key(vid, pid));
            if (k == null) return null;
            return new Config
            {
                Vid = vid, Pid = pid,
                Enabled = (k.GetValue("Enabled") as int? ?? 0) != 0,
                Paused = (k.GetValue("Paused") as int? ?? 0) != 0,
                Name = k.GetValue("Name") as string ?? "",
                Kind = k.GetValue("Kind") as int? ?? 2,
                Hours = (k.GetValue("RuntimeMinutes") as int? ?? 0) / 60.0,
                AutoChargeHours = k.GetValue("AutoChargeHours") as int? ?? 0,
                ChargedAt = k.GetValue("ChargedAt") as long? ?? 0,
                UsedSeconds = k.GetValue("UsedSeconds") as long? ?? 0,
                LastSeen = k.GetValue("LastSeen") as long? ?? 0,
            };
        }
        catch (Exception ex)
        {
            Log.Error("Battery estimate: read", ex);
            return null;
        }
    }

    public static IEnumerable<Config> All()
    {
        string[] names;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Root);
            names = k?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch (Exception) { yield break; }
        foreach (var n in names)
        {
            if (n.Length != 8 || !int.TryParse(n[..4], System.Globalization.NumberStyles.HexNumber, null, out int vid) ||
                !int.TryParse(n[4..], System.Globalization.NumberStyles.HexNumber, null, out int pid)) continue;
            if (Get(vid, pid) is { } c) yield return c;
        }
    }

    /// <summary>Saves the user's settings (the monitor owns UsedSeconds / Epoch / LastSeen).</summary>
    public static void Save(Config c)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key(c.Vid, c.Pid));
            bool wasEnabled = (k.GetValue("Enabled") as int? ?? 0) != 0;
            k.SetValue("Enabled", c.Enabled ? 1 : 0, RegistryValueKind.DWord);
            k.SetValue("Paused", c.Paused ? 1 : 0, RegistryValueKind.DWord);
            k.SetValue("Name", c.Name, RegistryValueKind.String);
            k.SetValue("Kind", c.Kind, RegistryValueKind.DWord);
            k.SetValue("RuntimeMinutes", (int)Math.Round(Math.Clamp(c.Hours, 0.5, 1000) * 60), RegistryValueKind.DWord);
            k.SetValue("AutoChargeHours", Math.Clamp(c.AutoChargeHours, 0, 720), RegistryValueKind.DWord);
            // Switching the estimate on starts from a full battery: charge the device first.
            if (c.Enabled && !wasEnabled) k.SetValue("ChargedAt", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.QWord);
        }
        catch (Exception ex)
        {
            Log.Error("Battery estimate: save", ex);
        }
    }

    /// <summary>"Fully charged": the monitor starts counting again from 100% at its next poll.</summary>
    public static void MarkCharged(int vid, int pid)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key(vid, pid));
            k.SetValue("ChargedAt", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.QWord);
            Log.Info($"Battery estimate: {vid:X4}:{pid:X4} marked fully charged");
        }
        catch (Exception ex)
        {
            Log.Error("Battery estimate: charged", ex);
        }
    }
}
