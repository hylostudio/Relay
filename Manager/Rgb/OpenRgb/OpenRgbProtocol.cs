using System.Buffers.Binary;
using System.Text;

namespace Relay.Manager.Rgb.OpenRgb;

// OpenRGB SDK network protocol (https://openrgb.org, "OpenRGB SDK Documentation").
// Relay negotiates protocol version 3, which every OpenRGB release since 0.6 understands and
// newer servers still serve for older clients.

public sealed class OrgbMode
{
    public string Name { get; set; } = "";
    public int Value { get; set; }
    public uint Flags { get; set; }
    public uint SpeedMin { get; set; }
    public uint SpeedMax { get; set; }
    public uint BrightnessMin { get; set; }
    public uint BrightnessMax { get; set; }
    public uint ColorsMin { get; set; }
    public uint ColorsMax { get; set; }
    public uint Speed { get; set; }
    public uint Brightness { get; set; }
    public uint Direction { get; set; }
    public uint ColorMode { get; set; }
    public List<uint> Colors { get; set; } = new();

    public const uint HasSpeed = 1 << 0, HasDirectionLR = 1 << 1, HasDirectionUD = 1 << 2, HasDirectionHV = 1 << 3,
        HasBrightness = 1 << 4, HasPerLedColor = 1 << 5, HasModeSpecificColor = 1 << 6, HasRandomColor = 1 << 7,
        ManualSave = 1 << 8, AutomaticSave = 1 << 9;
    public const uint ColorModeNone = 0, ColorModePerLed = 1, ColorModeModeSpecific = 2, ColorModeRandom = 3;
}

public sealed class OrgbZone
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public uint LedsMin { get; set; }
    public uint LedsMax { get; set; }
    public uint LedsCount { get; set; }
    public uint MatrixHeight { get; set; }
    public uint MatrixWidth { get; set; }
    public uint[] Matrix { get; set; } = Array.Empty<uint>();
}

public sealed class OrgbController
{
    public int Index { get; set; }
    public int Type { get; set; }
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Description { get; set; } = "";
    public string Version { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Location { get; set; } = "";
    public int ActiveMode { get; set; }
    public List<OrgbMode> Modes { get; set; } = new();
    public List<OrgbZone> Zones { get; set; } = new();
    public List<string> LedNames { get; set; } = new();
    public List<uint> Colors { get; set; } = new();
}

public static class OpenRgbProtocol
{
    public const int Port = 6742;
    public const uint ClientProtocolVersion = 3;
    public const uint RequestControllerCount = 0;
    public const uint RequestControllerData = 1;
    public const uint RequestProtocolVersion = 40;
    public const uint SetClientName = 50;
    public const uint DeviceListUpdated = 100;
    public const uint UpdateLeds = 1050;
    public const uint SetCustomMode = 1100;
    public const uint UpdateMode = 1101;
    public const uint SaveMode = 1102;

    public static byte[] Header(uint deviceIndex, uint packetId, int payloadSize)
    {
        var h = new byte[16];
        h[0] = (byte)'O'; h[1] = (byte)'R'; h[2] = (byte)'G'; h[3] = (byte)'B';
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), deviceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(8), packetId);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(12), (uint)payloadSize);
        return h;
    }

    public static uint ToOrgbColor(RgbColor c) => (uint)(c.R | c.G << 8 | c.B << 16);
    public static RgbColor FromOrgbColor(uint v) => new((byte)v, (byte)(v >> 8), (byte)(v >> 16));

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;
        public Reader(ReadOnlySpan<byte> data) { _data = data; _pos = 0; }
        public uint U32() { var v = BinaryPrimitives.ReadUInt32LittleEndian(_data.Slice(_pos, 4)); _pos += 4; return v; }
        public int I32() { var v = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_pos, 4)); _pos += 4; return v; }
        public ushort U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(_pos, 2)); _pos += 2; return v; }
        public string Str()
        {
            int len = U16();
            var s = _data.Slice(_pos, len);
            _pos += len;
            int nul = s.IndexOf((byte)0);
            return Encoding.UTF8.GetString(nul >= 0 ? s[..nul] : s);
        }
        public void Skip(int n) => _pos += n;
    }

    /// <summary>Parses a REQUEST_CONTROLLER_DATA reply (including its leading size field).</summary>
    public static OrgbController ParseController(ReadOnlySpan<byte> data, uint version, int index)
    {
        var r = new Reader(data);
        r.U32(); // total size
        var c = new OrgbController { Index = index, Type = r.I32(), Name = r.Str() };
        if (version >= 1) c.Vendor = r.Str();
        c.Description = r.Str();
        c.Version = r.Str();
        c.Serial = r.Str();
        c.Location = r.Str();
        int modes = r.U16();
        c.ActiveMode = r.I32();
        for (int i = 0; i < modes; i++) c.Modes.Add(ParseMode(ref r, version));
        int zones = r.U16();
        for (int i = 0; i < zones; i++)
        {
            var z = new OrgbZone { Name = r.Str(), Type = r.I32(), LedsMin = r.U32(), LedsMax = r.U32(), LedsCount = r.U32() };
            int matrixBytes = r.U16();
            if (matrixBytes > 0)
            {
                z.MatrixHeight = r.U32();
                z.MatrixWidth = r.U32();
                int cells = (int)(z.MatrixHeight * z.MatrixWidth);
                z.Matrix = new uint[cells];
                for (int k = 0; k < cells; k++) z.Matrix[k] = r.U32();
            }
            c.Zones.Add(z);
        }
        int leds = r.U16();
        for (int i = 0; i < leds; i++)
        {
            c.LedNames.Add(r.Str());
            r.U32(); // device-specific value
        }
        int colors = r.U16();
        for (int i = 0; i < colors; i++) c.Colors.Add(r.U32());
        return c;
    }

    private static OrgbMode ParseMode(ref Reader r, uint version)
    {
        var m = new OrgbMode { Name = r.Str(), Value = r.I32(), Flags = r.U32(), SpeedMin = r.U32(), SpeedMax = r.U32() };
        if (version >= 3) { m.BrightnessMin = r.U32(); m.BrightnessMax = r.U32(); }
        m.ColorsMin = r.U32();
        m.ColorsMax = r.U32();
        m.Speed = r.U32();
        if (version >= 3) m.Brightness = r.U32();
        m.Direction = r.U32();
        m.ColorMode = r.U32();
        int n = r.U16();
        for (int i = 0; i < n; i++) m.Colors.Add(r.U32());
        return m;
    }

    /// <summary>Payload of UPDATEMODE / SAVEMODE: size, mode index, mode description.</summary>
    public static byte[] ModePayload(int modeIndex, OrgbMode m, uint version)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0u); // patched below
        w.Write(modeIndex);
        var name = Encoding.UTF8.GetBytes(m.Name);
        w.Write((ushort)(name.Length + 1));
        w.Write(name);
        w.Write((byte)0);
        w.Write(m.Value);
        w.Write(m.Flags);
        w.Write(m.SpeedMin);
        w.Write(m.SpeedMax);
        if (version >= 3) { w.Write(m.BrightnessMin); w.Write(m.BrightnessMax); }
        w.Write(m.ColorsMin);
        w.Write(m.ColorsMax);
        w.Write(m.Speed);
        if (version >= 3) w.Write(m.Brightness);
        w.Write(m.Direction);
        w.Write(m.ColorMode);
        w.Write((ushort)m.Colors.Count);
        foreach (var c in m.Colors) w.Write(c);
        w.Flush();
        var bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        return bytes;
    }

    /// <summary>Payload of UPDATELEDS: size, colour count, colours.</summary>
    public static byte[] LedsPayload(IReadOnlyList<uint> colors)
    {
        var bytes = new byte[4 + 2 + colors.Count * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)colors.Count);
        for (int i = 0; i < colors.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6 + i * 4), colors[i]);
        return bytes;
    }
}
