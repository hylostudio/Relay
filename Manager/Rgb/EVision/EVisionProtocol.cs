namespace Relay.Manager.Rgb.EVision;

// eVision (SONiX-based) keyboard protocol on the vendor collection, usage page FF1C.
//
// Frame (64 bytes, report id 0x04):
//   [0] 0x04  [1..2] 16-bit little-endian sum of bytes 3..63  [3] command  [4] payload size
//   [5..6] little-endian offset  [7] status (0 in requests; non-zero error code in replies)  [8..63] payload
//
// Firmware that speaks the "v2" dialect answers every frame with the same header (same checksum,
// command and offset) and a status byte, which lets us verify the dialect with read-only requests
// before anything is written. Command and parameter meanings follow the public OpenRGB
// EVisionKeyboardController / EVisionV2KeyboardController implementations (GPL-2.0-or-later),
// re-implemented here for Relay (GPL-3.0).
public static class EVisionProtocol
{
    public const byte ReportId = 0x04;
    public const int FrameLength = 64;
    public const int MaxPayload = FrameLength - 8;      // 56
    public const int LegacyColorChunk = 0x36;           // 54 bytes per legacy colour packet

    public const byte CmdBeginConfigure = 0x01;
    public const byte CmdEndConfigure = 0x02;
    public const byte CmdReadCapabilities = 0x03;
    public const byte CmdReadConfig = 0x05;
    public const byte CmdWriteConfig = 0x06;
    public const byte CmdReadCustomColors = 0x0A;
    public const byte CmdWriteCustomColors = 0x0B;
    public const byte CmdLegacyWriteCustomColors = 0x11;
    public const byte CmdDirectColors = 0x12;
    public const byte CmdEndDirect = 0x13;

    // Byte offsets inside one profile's configuration block.
    public const int ParamMode = 0x00;
    public const int ParamBrightness = 0x01;
    public const int ParamSpeed = 0x02;
    public const int ParamDirection = 0x03;
    public const int ParamRandomColor = 0x04;
    public const int ParamModeColor = 0x05;            // R, G, B
    public const int ParamColorOffset = 0x08;
    public const int ParamLedModeColor = 0x11;
    public const int ParamCurrentCustomSet = 0x19;
    public const int ConfigBlockSize = 18;

    public const int OffsetCurrentProfile = 0x00;
    public const int OffsetFirstProfile = 0x01;
    public const int ProfileStride = 0x40;
    public const int ProfileCount = 3;
    public const int CustomSetStride = 512;
    public const int CustomSetCount = 10;

    public const byte ModeCustom = 0x14;
    public const byte ModeSurmount = 0x11;
    public const int BrightnessMax = 4;
    public const int DeviceSpeedSlowest = 5;           // device: 0 = fastest, 5 = slowest

    public static ushort Checksum(byte[] frame)
    {
        int sum = 0;
        for (int i = 3; i < FrameLength && i < frame.Length; i++) sum += frame[i];
        return (ushort)sum;
    }

    public static byte[] BuildFrame(byte command, ushort offset = 0, ReadOnlySpan<byte> payload = default, int? sizeField = null)
    {
        if (payload.Length > MaxPayload) throw new ArgumentOutOfRangeException(nameof(payload), "payload exceeds one frame");
        var f = new byte[FrameLength];
        f[0] = ReportId;
        f[3] = command;
        f[4] = (byte)(sizeField ?? payload.Length);
        f[5] = (byte)(offset & 0xFF);
        f[6] = (byte)(offset >> 8);
        payload.CopyTo(f.AsSpan(8));
        ushort sum = Checksum(f);
        f[1] = (byte)(sum & 0xFF);
        f[2] = (byte)(sum >> 8);
        return f;
    }

    public readonly record struct Reply(bool Valid, int Status, byte[] Payload)
    {
        public bool Ok => Valid && Status == 0;
    }

    /// <summary>Checks that <paramref name="reply"/> answers <paramref name="request"/> (v2 echo rules).</summary>
    public static Reply ParseReply(byte[] request, byte[]? reply)
    {
        if (reply == null || reply.Length < FrameLength) return new Reply(false, -1, Array.Empty<byte>());
        bool echo = reply[0] == ReportId && reply[1] == request[1] && reply[2] == request[2] &&
                    reply[3] == request[3] && reply[5] == request[5] && reply[6] == request[6];
        if (!echo) return new Reply(false, -1, Array.Empty<byte>());
        if (reply[7] != 0) return new Reply(true, reply[7], Array.Empty<byte>());
        int size = reply[4];
        if (size > MaxPayload) return new Reply(false, -1, Array.Empty<byte>());
        return new Reply(true, 0, reply.AsSpan(8, size).ToArray());
    }

    public static ushort ProfileOffset(int profile) => (ushort)(Math.Clamp(profile, 0, ProfileCount - 1) * ProfileStride + OffsetFirstProfile);

    /// <summary>Converts the UI speed (0 slow .. 5 fast) to the device value (0 fast .. 5 slow).</summary>
    public static byte DeviceSpeed(int uiSpeed) => (byte)(DeviceSpeedSlowest - Math.Clamp(uiSpeed, 0, DeviceSpeedSlowest));
    public static int UiSpeed(byte deviceSpeed) => DeviceSpeedSlowest - Math.Clamp((int)deviceSpeed, 0, DeviceSpeedSlowest);

    /// <summary>The v2 firmware stores 1 for left/up and 0 for right/down; the legacy dialect the opposite.</summary>
    public static byte DeviceDirection(RgbDirection d, bool legacy) =>
        legacy ? (byte)(d == RgbDirection.LeftOrUp ? 0 : 1) : (byte)(d == RgbDirection.LeftOrUp ? 1 : 0);

    public static RgbDirection UiDirection(byte value, bool legacy) =>
        legacy ? (value == 0 ? RgbDirection.LeftOrUp : RgbDirection.RightOrDown)
               : (value != 0 ? RgbDirection.LeftOrUp : RgbDirection.RightOrDown);

    /// <summary>Surmount has four fixed colour themes instead of a free colour.</summary>
    public static byte SurmountTheme(RgbColor c)
    {
        double hue = c.ToHsv().H;
        if (hue <= 30 || hue > 300) return 0; // red
        if (hue <= 90) return 1;              // yellow
        if (hue <= 150) return 2;             // green
        return 3;                             // cyan
    }

    /// <summary>The 18-byte effect block of one profile, as written with <see cref="CmdWriteConfig"/>.</summary>
    public static byte[] EncodeConfig(LightingState s, bool legacy, byte ledMode = 0)
    {
        var b = new byte[ConfigBlockSize];
        b[ParamMode] = (byte)s.ModeValue;
        b[ParamBrightness] = (byte)Math.Clamp(s.Brightness, 0, BrightnessMax);
        b[ParamSpeed] = DeviceSpeed(s.Speed);
        b[ParamDirection] = DeviceDirection(s.Direction, legacy);
        b[ParamRandomColor] = (byte)(s.RandomColor ? (legacy ? 1 : 0xFF) : 0);
        b[ParamModeColor + 0] = s.Color.R;
        b[ParamModeColor + 1] = s.Color.G;
        b[ParamModeColor + 2] = s.Color.B;
        b[ParamColorOffset] = 0;
        if (s.ModeValue != ModeCustom)
            b[ParamLedModeColor] = s.ModeValue == ModeSurmount ? SurmountTheme(s.Color) : ledMode;
        return b;
    }

    public static LightingState DecodeConfig(ReadOnlySpan<byte> b, int profile)
    {
        if (b.Length < ParamColorOffset) throw new ArgumentException("configuration block too short");
        return new LightingState
        {
            ModeValue = b[ParamMode],
            Brightness = Math.Clamp((int)b[ParamBrightness], 0, BrightnessMax),
            Speed = UiSpeed(b[ParamSpeed]),
            Direction = UiDirection(b[ParamDirection], legacy: false),
            RandomColor = b[ParamRandomColor] != 0,
            Color = new RgbColor(b[ParamModeColor], b[ParamModeColor + 1], b[ParamModeColor + 2]),
            Profile = profile,
        };
    }

    /// <summary>Splits a large write into frames of at most <paramref name="chunk"/> bytes.</summary>
    public static IEnumerable<byte[]> ChunkedFrames(byte command, int startOffset, byte[] data, int chunk = MaxPayload)
    {
        for (int done = 0; done < data.Length; done += chunk)
        {
            int n = Math.Min(chunk, data.Length - done);
            yield return BuildFrame(command, (ushort)(startOffset + done), data.AsSpan(done, n));
        }
    }

    /// <summary>LED colour buffer: three bytes per LED slot, RGB order.</summary>
    public static byte[] ColorBuffer(int slots, IReadOnlyDictionary<int, RgbColor> colors)
    {
        var buf = new byte[slots * 3];
        foreach (var (slot, c) in colors)
        {
            if (slot < 0 || slot >= slots) continue;
            buf[slot * 3 + 0] = c.R;
            buf[slot * 3 + 1] = c.G;
            buf[slot * 3 + 2] = c.B;
        }
        return buf;
    }

    public static string Hex(ReadOnlySpan<byte> data, int max = 64)
    {
        var n = Math.Min(max, data.Length);
        return string.Join(' ', data[..n].ToArray().Select(b => b.ToString("X2"))) + (data.Length > max ? " …" : "");
    }

    /// <summary>Effects the eVision firmware family implements (values are the device mode ids).</summary>
    public static IReadOnlyList<RgbMode> Modes { get; } = new List<RgbMode>
    {
        new(0x06, "Static", "One steady colour on every key.", RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Lightbulb24"),
        new(0x05, "Breathing", "Fades in and out.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Pulse24"),
        new(0x04, "Spectrum cycle", "The whole board cycles through the rainbow.", RgbModeFlags.Speed | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "ArrowSync24"),
        new(0x01, "Wave", "Colour flows across the keys.", RgbModeFlags.Speed | RgbModeFlags.DirectionLeftRight | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "WeatherSunny24"),
        new(0x02, "Wide wave", "A wider, softer wave.", RgbModeFlags.Speed | RgbModeFlags.DirectionLeftRight | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "SlideTransition24"),
        new(0x03, "Colour wheel", "Colours rotate around the board.", RgbModeFlags.Speed | RgbModeFlags.DirectionLeftRight | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "ArrowRepeatAll24"),
        new(0x0C, "Rainbow rain", "Vertical rainbow wave.", RgbModeFlags.Speed | RgbModeFlags.DirectionUpDown | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "WeatherMoon24"),
        new(0x12, "Rainbow circle", "Rainbow rings from the centre.", RgbModeFlags.DirectionLeftRight | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Diamond24"),
        new(0x07, "Reactive", "Keys light up when pressed.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Keyboard24"),
        new(0x08, "Ripple", "A ripple spreads from each key press.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "SoundWaveCircle24"),
        new(0x09, "Reactive line", "A line runs along the row you type on.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Flash24"),
        new(0x0A, "Starlight", "Random keys twinkle.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Sparkle24"),
        new(0x0F, "Starlight (slow)", "Slow, sparse twinkle.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Star24"),
        new(0x0B, "Blooming", "Colour blooms outwards.", RgbModeFlags.Speed | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Heart24"),
        new(0x0D, "Hurricane", "A swirling pattern.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "ArrowClockwise24"),
        new(0x0E, "Accumulate", "Keys fill up as you type.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "DataUsage24"),
        new(0x10, "Visor", "A bar sweeps back and forth.", RgbModeFlags.Speed | RgbModeFlags.ModeColor | RgbModeFlags.RandomColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "ArrowSwap24"),
        new(0x11, "Surmount", "Typing-speed meter (red, yellow, green or cyan theme).", RgbModeFlags.ModeColor | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "Gauge24"),
        new(ModeCustom, "Custom (per-key)", "Your own colour for every key, stored on the keyboard.", RgbModeFlags.PerKey | RgbModeFlags.Brightness | RgbModeFlags.Persistent, "PaintBrush24"),
    };
}
