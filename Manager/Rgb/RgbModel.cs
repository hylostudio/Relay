namespace Relay.Manager.Rgb;

/// <summary>A 24-bit colour. Kept independent of WPF so the protocol code can be unit tested anywhere.</summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static RgbColor Black => new(0, 0, 0);
    public static RgbColor White => new(255, 255, 255);

    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? text, out RgbColor color)
    {
        color = Black;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint v)) return false;
        color = new RgbColor((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Hue in degrees (0..360), saturation and value in 0..1.</summary>
    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * (((b - r) / d) + 2);
            else h = 60 * (((r - g) / d) + 4);
        }
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static RgbColor FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return new RgbColor((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static RgbColor Lerp(RgbColor a, RgbColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new RgbColor((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public override string ToString() => Hex;
}

public enum RgbDeviceKind { Keyboard, Mouse, Headset, Mousemat, Gamepad, Light, Other }

[Flags]
public enum RgbModeFlags
{
    None = 0,
    Speed = 1 << 0,
    DirectionLeftRight = 1 << 1,
    DirectionUpDown = 1 << 2,
    Brightness = 1 << 3,
    ModeColor = 1 << 4,      // one user-selectable colour
    RandomColor = 1 << 5,    // "rainbow / random colours" toggle
    PerKey = 1 << 6,         // per-LED colours (custom / direct)
    Persistent = 1 << 7,     // stored in the device's own memory
}

/// <summary>An effect the device can run. <see cref="Value"/> is the device-specific identifier.</summary>
public sealed record RgbMode(int Value, string Name, string Description, RgbModeFlags Flags, string Icon = "Lightbulb24")
{
    public bool Has(RgbModeFlags f) => (Flags & f) == f;
}

public enum RgbDirection { LeftOrUp = 0, RightOrDown = 1 }

/// <summary>Everything the lighting page edits for one device.</summary>
public sealed class LightingState
{
    public int ModeValue { get; set; } = 6;
    /// <summary>0..<see cref="RgbCapabilities.BrightnessMax"/>.</summary>
    public int Brightness { get; set; } = 4;
    /// <summary>0 (slowest) .. <see cref="RgbCapabilities.SpeedMax"/> (fastest). Devices translate it.</summary>
    public int Speed { get; set; } = 3;
    public RgbDirection Direction { get; set; } = RgbDirection.LeftOrUp;
    public RgbColor Color { get; set; } = new(0x60, 0x3C, 0xFF);
    public bool RandomColor { get; set; }
    /// <summary>On-board profile slot (0-based) when the device has several; -1 keeps the current one.</summary>
    public int Profile { get; set; } = -1;

    public LightingState Clone() => (LightingState)MemberwiseClone();
}

public sealed class RgbCapabilities
{
    public int BrightnessMax { get; init; } = 4;
    public int SpeedMax { get; init; } = 5;
    public int ProfileCount { get; init; }
    public bool PerKey { get; init; }
    public bool CanReadState { get; init; }
    public bool LiveDirect { get; init; }   // non-persistent per-LED updates (identify, previews)
    public int LedSlots { get; init; }      // number of addressable LED slots in the device map
}

/// <summary>How sure we are that the device understands what we send.</summary>
public enum ProtocolConfidence
{
    /// <summary>The device answered a read-only probe with the expected signature.</summary>
    Verified,
    /// <summary>Known family, the probe did not answer. Writes need the user's explicit opt-in.</summary>
    Unverified,
    /// <summary>Provided by an external, already-working controller (OpenRGB).</summary>
    External,
}
