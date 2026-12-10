using Relay.Manager.Rgb;

namespace Relay.Manager.Mice.Compx;

/// <summary>Which settings map the mouse's firmware uses (they agree up to 0x004B and at the buttons).</summary>
public enum CompxLayout
{
    /// <summary>Redragon M916 Pro / G49 (g49-web-control SPEC.md).</summary>
    Redragon,
    /// <summary>ATK / VXE firmware (ATK Hub): DPI light effect at 0x004C, function and sensor records at 0x00A9..0x00BA.</summary>
    Atk,
}

/// <summary>How a DPI value is stored: depends on the sensor.</summary>
public enum CompxDpiCodec
{
    /// <summary>dpi / 50 - 1 (PAW3395 and the Redragon mice).</summary>
    Linear,
    /// <summary>PAW3395SE (VXE R1 SE / SE+, ATK X1E, A9, …): a lookup table, 50-step up to 10 000, then 100-step to 18 000.</summary>
    Paw3395Se,
    /// <summary>A sensor Relay has no table for: DPI values are shown but never written.</summary>
    Unknown,
}

/// <summary>
/// Wire format of Compx-based mice: ATK / VXE Dragonfly R1 family, Redragon M916 Pro / G49 and other
/// mice on Compx receivers (VID 3554). 17-byte reports with id 0x08:
/// <c>[08][cmd][00][addrHi][addrLo][len][payload ×10][checksum]</c>, checksum = 0x55 - sum of the 16
/// bytes before it (report id included). Settings live in the mouse's flash as small records with
/// their own checksums. Sources: the Linux hid-kysona driver (battery), github.com/pingpingjinping/
/// g49-web-control SPEC.md (flash map, verified on M916 Pro hardware) and Relay's own battery
/// driver for the VXE R1 receivers.
/// </summary>
public static class CompxProtocol
{
    public const ushort Vid = 0x3554;
    /// <summary>ATK's own receivers (e.g. 373B:1085, the VXE R1 SE+ 1K dongle) speak the same protocol on FF04:0002.</summary>
    public const ushort AtkVid = 0x373B;
    public const byte ReportId = 0x08;
    public const int ReportLength = 17;
    public const int MaxChunk = 10;

    // Commands
    public const byte PcDriverStatus = 0x02, DeviceOnline = 0x03, Battery = 0x04, WriteFlash = 0x07, ReadFlash = 0x08,
                      FactoryReset = 0x09, StatusChanged = 0x0A, ReloadConfig = 0x0F, GetCidMid = 0x10, ReadVersion = 0x12,
                      SetFarDistance = 0x16, GetFarDistance = 0x17;

    // Flash map (2-byte registers [v, 0x55 - v]; 4-byte records [a, b, c, 0x55 - (a + b + c)])
    public const ushort AddrReportRate = 0x0000, AddrStageCount = 0x0002, AddrCurrentStage = 0x0004, AddrLiftOff = 0x000A,
                        AddrDpiStages = 0x000C, AddrDpiColors = 0x002C, AddrDebounce = 0x004C, AddrMotionSync = 0x004E,
                        AddrLedOffTime = 0x0050, AddrAngleSnap = 0x0052, AddrRipple = 0x0054, AddrPowerSaving = 0x0056,
                        AddrSleepTime = 0x0058, AddrCustomSleep = 0x005A, AddrButtons = 0x0060;
    // ATK / VXE firmware (ATK Hub's EEPROM map, all 2-byte registers)
    public const ushort AtkLightEffect = 0x004C, AtkLightBrightness = 0x004E, AtkLightSpeed = 0x0050, AtkLightEnabled = 0x0052,
                        AtkDebounce = 0x00A9, AtkMotionSync = 0x00AB, AtkSleep = 0x00AD, AtkAngleSnap = 0x00AF, AtkRipple = 0x00B1,
                        AtkSensorSleepEnabled = 0x00B5, AtkSensorSleepTime = 0x00B7, AtkSensorMode = 0x00B9;
    /// <summary>DPI light effect values: effect 1 steady / 2 breathing; brightness 16 / 128 / 255; speed 1 / 3 / 5.</summary>
    public static readonly int[] AtkBrightness = { 16, 128, 255 }, AtkSpeeds = { 1, 3, 5 };
    /// <summary>Sleep times offered by ATK Hub (seconds; stored as seconds / 10).</summary>
    public static readonly int[] AtkSleepSeconds = { 30, 60, 120, 180, 300, 1200, 1500, 1800 };
    /// <summary>Mice (cid, mid) with a PAW3395SE sensor, from ATK Hub's device list.</summary>
    public static readonly HashSet<(int Cid, int Mid)> Paw3395SeMice = new()
    {
        (2, 30), (2, 31), (2, 32), (2, 116), (2, 90), (2, 99), (2, 109), (2, 77), (2, 57), (2, 67), (2, 97), (2, 94),
        (2, 107), (2, 122), (2, 123), (2, 120),
    };
    /// <summary>Mice (cid, mid) with a sensor stored as dpi / 50 - 1 (PAW3395: VXE R1 Pro / Ultra).</summary>
    public static readonly HashSet<(int Cid, int Mid)> LinearDpiMice = new() { (2, 7), (2, 8), (2, 114) };

    public const int StageSlots = 8, ButtonSlots = 6;
    public const int MinDpi = 50, MaxDpi = 26000;

    /// <summary>Report-rate codes stored at 0x0000.</summary>
    public static readonly IReadOnlyDictionary<byte, int> Rates = new Dictionary<byte, int>
    {
        [8] = 125, [4] = 250, [2] = 500, [1] = 1000, [16] = 2000, [32] = 4000, [64] = 8000,
    };

    public static int MaxDpiFor(CompxDpiCodec codec) => codec == CompxDpiCodec.Paw3395Se ? 18000 : MaxDpi;

    /// <summary>The DPI values a codec can store closest to <paramref name="dpi"/>.</summary>
    public static int SnapDpi(int dpi, CompxDpiCodec codec)
    {
        int max = MaxDpiFor(codec);
        int v = Math.Clamp((int)Math.Round(dpi / 50.0) * 50, MinDpi, max);
        if (codec == CompxDpiCodec.Paw3395Se && v > 10000 && v % 100 != 0) v += 50;
        return Math.Min(v, max);
    }

    // PAW3395SE: stored byte for 50, 100, … 10 000 DPI (index = dpi / 50 - 1). Values 118..211 double above 10 000.
    private static readonly byte[] SeHex = BuildSeTable();

    private static byte[] BuildSeTable()
    {
        // From ATK Hub: every 50 DPI is one step, except that the counter skips one value every 7 or so steps.
        int[] skipped = { 7, 13, 20, 26, 33, 40, 46, 53, 60, 66, 73, 80, 86, 93, 100, 106, 113, 120, 126, 133, 140, 146, 153,
                          160, 166, 173, 180, 186, 193, 200, 206, 213, 220, 226, 233 };
        var table = new byte[200];
        int hex = 1, i = 0;
        var skip = new HashSet<int>(skipped);
        while (i < 200)
        {
            if (!skip.Contains(hex)) table[i++] = (byte)hex;
            hex++;
        }
        return table;
    }

    /// <summary>Stored DPI record for <paramref name="dpi"/>; null when the codec cannot store it.</summary>
    public static byte[]? EncodeDpi(int dpi, CompxDpiCodec codec)
    {
        if (codec == CompxDpiCodec.Linear) return EncodeDpi(dpi);
        if (codec != CompxDpiCodec.Paw3395Se) return null;
        int v = SnapDpi(dpi, codec);
        bool dbl = v > 10000;
        int baseDpi = dbl ? v / 2 : v;
        int index = baseDpi / 50 - 1;
        if (index < 0 || index >= SeHex.Length || (dbl && (SeHex[index] < 118 || SeHex[index] > 211))) return null;
        byte h = SeHex[index];
        return Rec4(h, h, dbl ? 0x22 : 0);
    }

    /// <summary>DPI of a stored record; null when the byte is not in the codec's table.</summary>
    public static int? DecodeDpi(ReadOnlySpan<byte> r, CompxDpiCodec codec)
    {
        if (codec == CompxDpiCodec.Linear) return DecodeDpi(r);
        if (codec != CompxDpiCodec.Paw3395Se) return null;
        int index = Array.IndexOf(SeHex, r[0]);
        if (index < 0) return null;
        int dpi = (index + 1) * 50;
        return (r[2] & 0x02) != 0 ? dpi * 2 : dpi;
    }

    public static byte HostChecksum(ReadOnlySpan<byte> report16)
    {
        int sum = 0;
        for (int i = 0; i < 16; i++) sum += report16[i];
        return (byte)(0x55 - sum);
    }

    /// <summary>Builds the full 17-byte report (id first).</summary>
    public static byte[] Packet(byte command, ushort address = 0, ReadOnlySpan<byte> payload = default)
    {
        if (payload.Length > MaxChunk) throw new ArgumentException("At most 10 payload bytes per report", nameof(payload));
        var r = new byte[ReportLength];
        r[0] = ReportId;
        r[1] = command;
        r[3] = (byte)(address >> 8);
        r[4] = (byte)address;
        r[5] = (byte)payload.Length;
        payload.CopyTo(r.AsSpan(6));
        r[16] = HostChecksum(r);
        return r;
    }

    /// <summary>True for a well-formed reply to <paramref name="command"/> at <paramref name="address"/>.</summary>
    public static bool IsReply(byte[]? r, byte command, ushort? address)
    {
        if (r == null || r.Length < ReportLength || r[0] != ReportId) return false;
        if (r[1] == StatusChanged && command != StatusChanged) return false;  // unsolicited event
        if (r[1] != command && r[1] != 0x00) return false;
        if (address is { } a && (r[3] != (byte)(a >> 8) || r[4] != (byte)a)) return false;
        return r[16] == HostChecksum(r);
    }

    public static byte[] Rec2(int value) => new[] { (byte)value, (byte)(0x55 - (byte)value) };

    public static byte[] Rec4(int a, int b, int c) => new[] { (byte)a, (byte)b, (byte)c, (byte)(0x55 - ((byte)a + (byte)b + (byte)c)) };

    public static bool Rec2Ok(ReadOnlySpan<byte> r) => r.Length >= 2 && r[1] == (byte)(0x55 - r[0]);

    public static bool Rec4Ok(ReadOnlySpan<byte> r) => r.Length >= 4 && r[3] == (byte)(0x55 - (r[0] + r[1] + r[2]));

    /// <summary>DPI in 50-step granularity; above 12 800 DPI the high bits go into the third byte.</summary>
    public static byte[] EncodeDpi(int dpi)
    {
        int clamped = Math.Clamp((int)Math.Round(dpi / 50.0) * 50, MinDpi, MaxDpi);
        int raw = clamped / 50 - 1;
        int ex = 0;
        if (clamped > 12800)
        {
            int high = raw >> 8;
            ex = (high << 2) | (high << 6);
        }
        return Rec4(raw & 0xFF, raw & 0xFF, ex);
    }

    public static int DecodeDpi(ReadOnlySpan<byte> r)
    {
        int high = Math.Max((r[2] >> 6) & 0x03, (r[2] >> 2) & 0x03);
        int dpi = (((high << 8) | r[0]) + 1) * 50;
        if ((r[2] & 0x22) != 0) dpi *= 2;
        if ((r[2] & 0x11) != 0) dpi *= 2;
        return Math.Clamp(dpi, MinDpi, MaxDpi);
    }

    public static RgbColor DecodeColor(ReadOnlySpan<byte> r) => new(r[0], r[1], r[2]);
}

/// <summary>What a mouse button does (a 4-byte record at 0x0060 + 4 × button).</summary>
public readonly record struct ButtonAction(byte Kind, byte Param1, byte Param2)
{
    public static ButtonAction Left => new(1, 1, 0);
    public static ButtonAction Right => new(1, 2, 0);
    public static ButtonAction Middle => new(1, 4, 0);
    public static ButtonAction Back => new(1, 8, 0);
    public static ButtonAction Forward => new(1, 16, 0);
    public static ButtonAction DpiCycle => new(2, 1, 0);

    public static readonly ButtonAction[] Defaults = { Left, Right, Middle, Back, Forward, DpiCycle };

    /// <summary>The choices offered per button (anything else read from the mouse is kept as "Custom").</summary>
    public static IReadOnlyList<(string Name, ButtonAction Action)> Choices { get; } = new List<(string, ButtonAction)>
    {
        ("Left click", Left), ("Right click", Right), ("Middle click", Middle), ("Back", Back), ("Forward", Forward),
        ("DPI cycle", DpiCycle), ("DPI up", new(2, 2, 0)), ("DPI down", new(2, 3, 0)),
        ("Scroll up", new(0x0B, 1, 0)), ("Scroll down", new(0x0B, 2, 0)), ("Tilt left", new(3, 1, 0)), ("Tilt right", new(3, 2, 0)),
        ("Polling rate cycle", new(7, 0, 0)), ("Disabled", new(0, 0, 0)),
        // Media keys and key combinations live in separate "shortcut" slots on the mouse; use a
        // Relay macro on the Back / Forward button for those instead.
    };

    public string Describe()
    {
        var self = this;
        return Choices.FirstOrDefault(c => c.Action == self).Name ?? $"Custom ({Kind:X2} {Param1:X2} {Param2:X2})";
    }
}

/// <summary>The settings Relay shows and edits. Null fields were not readable and are never written.</summary>
public sealed class CompxSettings
{
    public byte RateCode { get; set; } = 1;
    public int StageCount { get; set; } = 4;
    public int CurrentStage { get; set; }
    public int? LiftOff { get; set; }                 // raw: Redragon 0 = 1 mm, 1 = 2 mm; ATK 1 = 1 mm, 2 = 2 mm, 3 = 0.7 mm
    public int[] Dpi { get; set; } = new int[CompxProtocol.StageSlots];
    public RgbColor[] Colors { get; set; } = new RgbColor[CompxProtocol.StageSlots];
    public int? Debounce { get; set; }                // ms
    public bool? MotionSync { get; set; }
    public bool? AngleSnap { get; set; }
    public bool? Ripple { get; set; }
    public int? SleepTime { get; set; }               // Redragon: raw register (minutes on most firmware); ATK: seconds
    public int? LedOffTime { get; set; }              // raw, shown only
    // ATK / VXE firmware only
    public bool? LightOn { get; set; }                // DPI light effect on
    public int? LightEffect { get; set; }             // 1 steady, 2 breathing (null: not readable, e.g. after ATK Hub switched it off)
    public int? LightBrightness { get; set; }         // 16 / 128 / 255
    public int? LightSpeed { get; set; }              // 1 / 3 / 5
    public int? SensorMode { get; set; }              // 0 basic, 1 competitive ("ATK Shard" firmware)
    public bool? LongRange { get; set; }              // ultra long range mode
    public ButtonAction?[] Buttons { get; set; } = new ButtonAction?[CompxProtocol.ButtonSlots];

    public int Rate => CompxProtocol.Rates.TryGetValue(RateCode, out int hz) ? hz : 1000;

    public CompxSettings Clone() => new()
    {
        RateCode = RateCode, StageCount = StageCount, CurrentStage = CurrentStage, LiftOff = LiftOff,
        Dpi = (int[])Dpi.Clone(), Colors = (RgbColor[])Colors.Clone(), Debounce = Debounce, MotionSync = MotionSync,
        AngleSnap = AngleSnap, Ripple = Ripple, SleepTime = SleepTime, LedOffTime = LedOffTime,
        LightOn = LightOn, LightEffect = LightEffect, LightBrightness = LightBrightness, LightSpeed = LightSpeed,
        SensorMode = SensorMode, LongRange = LongRange,
        Buttons = (ButtonAction?[])Buttons.Clone(),
    };

    public bool SameAs(CompxSettings b) =>
        RateCode == b.RateCode && StageCount == b.StageCount && CurrentStage == b.CurrentStage && LiftOff == b.LiftOff &&
        Dpi.SequenceEqual(b.Dpi) && Colors.SequenceEqual(b.Colors) && Debounce == b.Debounce && MotionSync == b.MotionSync &&
        AngleSnap == b.AngleSnap && Ripple == b.Ripple && SleepTime == b.SleepTime && LightOn == b.LightOn &&
        LightEffect == b.LightEffect && LightBrightness == b.LightBrightness && LightSpeed == b.LightSpeed &&
        SensorMode == b.SensorMode && LongRange == b.LongRange && Buttons.SequenceEqual(b.Buttons);
}
