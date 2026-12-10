namespace Relay.Manager.Rgb.OpenRgb;

/// <summary>Adapts one OpenRGB controller to <see cref="IRgbDevice"/>. Mode values are OpenRGB mode indexes.</summary>
public sealed class OpenRgbDevice : IRgbDevice
{
    private readonly OpenRgbClient _client;
    private OrgbController _controller;
    private LightingState? _lastApplied;

    public OpenRgbDevice(OpenRgbClient client, OrgbController controller)
    {
        _client = client;
        _controller = controller;
        Modes = controller.Modes.Select((m, i) => new RgbMode(i, m.Name, Describe(m), MapFlags(m), IconFor(m.Name))).ToList();
    }

    public OrgbController Controller => _controller;
    public string Id => "openrgb:" + Sanitize($"{_controller.Vendor}|{_controller.Name}|{_controller.Location}");
    public string Name => _controller.Name;
    public string Vendor => string.IsNullOrWhiteSpace(_controller.Vendor) ? "OpenRGB" : _controller.Vendor;
    public RgbDeviceKind Kind => _controller.Type switch
    {
        5 => RgbDeviceKind.Keyboard,
        6 => RgbDeviceKind.Mouse,
        7 => RgbDeviceKind.Mousemat,
        8 or 9 => RgbDeviceKind.Headset,
        10 => RgbDeviceKind.Gamepad,
        11 or 4 => RgbDeviceKind.Light,
        _ => RgbDeviceKind.Other,
    };
    public string Source => $"OpenRGB SDK · protocol {_client.ProtocolVersion}";
    public ProtocolConfidence Confidence => ProtocolConfidence.External;
    public IReadOnlyList<RgbMode> Modes { get; }
    public Layouts.KeyboardLayout? Layout => null;

    public RgbCapabilities Capabilities => new()
    {
        BrightnessMax = 100,
        SpeedMax = 100,
        ProfileCount = 0,
        PerKey = DirectModeIndex() >= 0,
        CanReadState = true,
        LiveDirect = DirectModeIndex() >= 0,
        LedSlots = _controller.LedNames.Count,
    };

    public IReadOnlyList<string> LedNames => _controller.LedNames;

    public string Diagnostics =>
        $"Device: {_controller.Name}\nVendor: {_controller.Vendor}\nDescription: {_controller.Description}\n" +
        $"Firmware/version: {_controller.Version}\nLocation: {_controller.Location}\nSerial: {_controller.Serial}\n" +
        $"Zones: {string.Join(", ", _controller.Zones.Select(z => $"{z.Name} ({z.LedsCount} LEDs)"))}\n" +
        $"Modes: {string.Join(", ", _controller.Modes.Select(m => m.Name))}\n" +
        $"Connected through the OpenRGB SDK server (protocol {_client.ProtocolVersion}, server {_client.ServerVersion}).";

    public void Refresh(OrgbController updated) => _controller = updated;

    public LightingState? ReadState()
    {
        if (_controller.ActiveMode < 0 || _controller.ActiveMode >= _controller.Modes.Count) return null;
        var m = _controller.Modes[_controller.ActiveMode];
        return new LightingState
        {
            ModeValue = _controller.ActiveMode,
            Speed = ToPercent(m.Speed, m.SpeedMin, m.SpeedMax),
            Brightness = (m.Flags & OrgbMode.HasBrightness) != 0 ? ToPercent(m.Brightness, m.BrightnessMin, m.BrightnessMax) : 100,
            Direction = m.Direction is 1 or 3 ? RgbDirection.RightOrDown : RgbDirection.LeftOrUp,
            RandomColor = m.ColorMode == OrgbMode.ColorModeRandom,
            Color = m.Colors.Count > 0 ? OpenRgbProtocol.FromOrgbColor(m.Colors[0])
                  : _controller.Colors.Count > 0 ? OpenRgbProtocol.FromOrgbColor(_controller.Colors[0]) : new RgbColor(255, 255, 255),
            Profile = -1,
        };
    }

    public void Apply(LightingState state)
    {
        int index = Math.Clamp(state.ModeValue, 0, _controller.Modes.Count - 1);
        var src = _controller.Modes[index];
        var m = new OrgbMode
        {
            Name = src.Name, Value = src.Value, Flags = src.Flags, SpeedMin = src.SpeedMin, SpeedMax = src.SpeedMax,
            BrightnessMin = src.BrightnessMin, BrightnessMax = src.BrightnessMax, ColorsMin = src.ColorsMin,
            ColorsMax = src.ColorsMax, Speed = src.Speed, Brightness = src.Brightness, Direction = src.Direction,
            ColorMode = src.ColorMode, Colors = new List<uint>(src.Colors),
        };
        if ((m.Flags & OrgbMode.HasSpeed) != 0) m.Speed = FromPercent(state.Speed, m.SpeedMin, m.SpeedMax);
        if ((m.Flags & OrgbMode.HasBrightness) != 0) m.Brightness = FromPercent(state.Brightness, m.BrightnessMin, m.BrightnessMax);
        if ((m.Flags & OrgbMode.HasDirectionLR) != 0) m.Direction = state.Direction == RgbDirection.LeftOrUp ? 0u : 1u;
        else if ((m.Flags & OrgbMode.HasDirectionUD) != 0) m.Direction = state.Direction == RgbDirection.LeftOrUp ? 2u : 3u;
        else if ((m.Flags & OrgbMode.HasDirectionHV) != 0) m.Direction = state.Direction == RgbDirection.LeftOrUp ? 4u : 5u;

        uint color = OpenRgbProtocol.ToOrgbColor(state.Color);
        if (state.RandomColor && (m.Flags & OrgbMode.HasRandomColor) != 0)
        {
            m.ColorMode = OrgbMode.ColorModeRandom;
        }
        else if ((m.Flags & OrgbMode.HasModeSpecificColor) != 0)
        {
            m.ColorMode = OrgbMode.ColorModeModeSpecific;
            int count = (int)Math.Max(1, Math.Max(m.ColorsMin, (uint)m.Colors.Count));
            if (m.ColorsMax > 0) count = (int)Math.Min(count, m.ColorsMax);
            m.Colors = Enumerable.Repeat(color, count).ToList();
        }

        _client.SetMode(_controller.Index, index, m, save: false);
        if ((m.Flags & OrgbMode.HasPerLedColor) != 0 && (m.Flags & OrgbMode.HasModeSpecificColor) == 0 && !state.RandomColor)
            _client.UpdateLeds(_controller.Index, Enumerable.Repeat(color, _controller.LedNames.Count).ToList());

        _controller.ActiveMode = index;
        _controller.Modes[index] = m;
        _lastApplied = state.Clone();
    }

    public void SetPerKey(IReadOnlyDictionary<int, RgbColor> colors, LightingState state, bool persist)
    {
        int direct = DirectModeIndex();
        if (direct < 0) throw new NotSupportedException("This device has no per-LED mode in OpenRGB.");
        if (_controller.ActiveMode != direct)
        {
            _client.SetMode(_controller.Index, direct, _controller.Modes[direct], save: false);
            _controller.ActiveMode = direct;
        }
        var list = new uint[_controller.LedNames.Count];
        foreach (var (slot, c) in colors)
            if (slot >= 0 && slot < list.Length) list[slot] = OpenRgbProtocol.ToOrgbColor(c);
        _client.UpdateLeds(_controller.Index, list);
    }

    public void Identify(int ledSlot, RgbColor color) =>
        SetPerKey(new Dictionary<int, RgbColor> { [ledSlot] = color }, new LightingState(), persist: false);

    public void EndTemporary()
    {
        if (_lastApplied != null) Apply(_lastApplied);
    }

    public void Dispose() { /* the shared client is owned by RgbService */ }

    private int DirectModeIndex()
    {
        int best = -1;
        for (int i = 0; i < _controller.Modes.Count; i++)
        {
            var m = _controller.Modes[i];
            if ((m.Flags & OrgbMode.HasPerLedColor) == 0) continue;
            if (m.Name.Equals("Direct", StringComparison.OrdinalIgnoreCase)) return i;
            if (best < 0) best = i;
        }
        return best;
    }

    private static int ToPercent(uint value, uint min, uint max)
    {
        if (min == max) return 100;
        double t = min < max ? (value - (double)min) / (max - min) : (min - (double)value) / (min - max);
        return (int)Math.Round(Math.Clamp(t, 0, 1) * 100);
    }

    private static uint FromPercent(int percent, uint min, uint max)
    {
        double t = Math.Clamp(percent, 0, 100) / 100.0;
        return min <= max ? (uint)Math.Round(min + (max - min) * t) : (uint)Math.Round(min - (min - max) * t);
    }

    private static RgbModeFlags MapFlags(OrgbMode m)
    {
        var f = RgbModeFlags.None;
        if ((m.Flags & OrgbMode.HasSpeed) != 0) f |= RgbModeFlags.Speed;
        if ((m.Flags & OrgbMode.HasDirectionLR) != 0 || (m.Flags & OrgbMode.HasDirectionHV) != 0) f |= RgbModeFlags.DirectionLeftRight;
        if ((m.Flags & OrgbMode.HasDirectionUD) != 0) f |= RgbModeFlags.DirectionUpDown;
        if ((m.Flags & OrgbMode.HasBrightness) != 0) f |= RgbModeFlags.Brightness;
        if ((m.Flags & OrgbMode.HasModeSpecificColor) != 0) f |= RgbModeFlags.ModeColor;
        if ((m.Flags & OrgbMode.HasRandomColor) != 0) f |= RgbModeFlags.RandomColor;
        if ((m.Flags & OrgbMode.HasPerLedColor) != 0)
        {
            f |= RgbModeFlags.PerKey;
            if ((m.Flags & OrgbMode.HasModeSpecificColor) == 0) f |= RgbModeFlags.ModeColor; // whole-device colour via per-LED
        }
        if ((m.Flags & (OrgbMode.ManualSave | OrgbMode.AutomaticSave)) != 0) f |= RgbModeFlags.Persistent;
        return f;
    }

    private static string Describe(OrgbMode m) =>
        (m.Flags & OrgbMode.HasPerLedColor) != 0 ? "Software-controlled colours (OpenRGB)." : "Hardware effect provided by OpenRGB.";

    private static string IconFor(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("direct") || n.Contains("custom")) return "PaintBrush24";
        if (n.Contains("static")) return "Lightbulb24";
        if (n.Contains("breath")) return "Pulse24";
        if (n.Contains("spectrum") || n.Contains("cycle")) return "ArrowSync24";
        if (n.Contains("wave") || n.Contains("rainbow")) return "WeatherSunny24";
        if (n.Contains("react")) return "Keyboard24";
        if (n.Contains("star") || n.Contains("twinkle")) return "Sparkle24";
        if (n.Contains("off")) return "Power24";
        return "Color24";
    }

    private static string Sanitize(string s) => new(s.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray());
}
