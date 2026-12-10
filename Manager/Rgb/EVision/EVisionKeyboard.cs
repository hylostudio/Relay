using System.Text;
using Relay.Manager.Rgb.Hid;
using Relay.Manager.Rgb.Layouts;

namespace Relay.Manager.Rgb.EVision;

public enum EVisionDialect
{
    /// <summary>Answers every frame with an echo + status byte; supports reads, profiles and direct mode.</summary>
    V2,
    /// <summary>Did not answer the read-only probe. Same framing family, write-only, unverified.</summary>
    Legacy,
}

/// <summary>
/// Native driver for eVision keyboards (MageGee SKY81 320F:5123 and relatives).
///
/// Detection is done in two steps: the HID identity (vendor usage page FF1C, 64-byte reports) picks
/// the endpoint, then a read-only capabilities request decides the dialect. Only a keyboard that
/// answers that request with a valid echo is driven without asking; otherwise every write needs the
/// user's explicit "experimental" opt-in for that VID:PID.
/// </summary>
public sealed class EVisionKeyboard : IRgbDevice
{
    private const int DefaultSlots = 126;
    private readonly IReportTransport _transport;
    private readonly HidCollection _collection;
    private readonly EVisionModel? _model;
    private readonly object _io = new();
    private readonly StringBuilder _log = new();
    private readonly bool _legacyWritesAllowed;
    private int _slots = DefaultSlots;
    private int _currentProfile;

    private EVisionKeyboard(HidCollection collection, IReportTransport transport, bool legacyWritesAllowed)
    {
        _collection = collection;
        _transport = transport;
        _legacyWritesAllowed = legacyWritesAllowed;
        _model = EVisionModels.Find(collection.Vid, collection.Pid);
    }

    public EVisionDialect Dialect { get; private set; } = EVisionDialect.Legacy;
    public HidCollection Collection => _collection;
    public bool LegacyWritesAllowed => _legacyWritesAllowed;
    public int CurrentProfile => _currentProfile;

    public string Id => $"evision:{_collection.Vid:X4}:{_collection.Pid:X4}";
    public string Name => _model?.Name ?? (string.IsNullOrWhiteSpace(_collection.Product)
        ? $"eVision-compatible keyboard {_collection.Identity}"
        : $"{_collection.Product} ({_collection.Identity})");
    public string Vendor => _model?.Vendor ?? (string.IsNullOrWhiteSpace(_collection.Manufacturer) ? "eVision" : _collection.Manufacturer);
    public RgbDeviceKind Kind => RgbDeviceKind.Keyboard;
    public string Source => Dialect == EVisionDialect.V2 ? "Built-in driver · eVision v2 (verified)" : "Built-in driver · eVision legacy (unverified)";
    public ProtocolConfidence Confidence => Dialect == EVisionDialect.V2 ? ProtocolConfidence.Verified : ProtocolConfidence.Unverified;
    public IReadOnlyList<RgbMode> Modes => EVisionProtocol.Modes;
    public KeyboardLayout? Layout => _model?.Layout ?? KeyboardLayout.Ansi104;
    public SlotScheme DefaultScheme => Dialect == EVisionDialect.V2 ? SlotScheme.ColumnMajor6 : SlotScheme.RowMajor21;
    public string Diagnostics => _log.ToString();

    public RgbCapabilities Capabilities => Dialect == EVisionDialect.V2
        ? new RgbCapabilities
        {
            BrightnessMax = EVisionProtocol.BrightnessMax, SpeedMax = EVisionProtocol.DeviceSpeedSlowest,
            ProfileCount = EVisionProtocol.ProfileCount, PerKey = true, CanReadState = true, LiveDirect = true, LedSlots = _slots,
        }
        : new RgbCapabilities
        {
            BrightnessMax = EVisionProtocol.BrightnessMax, SpeedMax = EVisionProtocol.DeviceSpeedSlowest,
            ProfileCount = 0, PerKey = true, CanReadState = false, LiveDirect = false, LedSlots = DefaultSlots,
        };

    /// <summary>Opens the collection and runs the read-only probe. Returns null when it cannot be opened.</summary>
    public static EVisionKeyboard? Open(HidCollection collection, bool legacyWritesAllowed,
        Func<HidCollection, IReportTransport?>? opener = null)
    {
        var transport = (opener ?? (c => HidChannel.Open(c)))(collection);
        if (transport == null) return null;
        var kb = new EVisionKeyboard(collection, transport, legacyWritesAllowed);
        kb.Probe();
        return kb;
    }

    // ---- probe ---------------------------------------------------------------------------------

    private void Probe()
    {
        _log.AppendLine($"Device: {Name}");
        _log.AppendLine($"Endpoint: {_collection}");
        if (!string.IsNullOrWhiteSpace(_collection.Product) || !string.IsNullOrWhiteSpace(_collection.Manufacturer))
            _log.AppendLine($"Strings: \"{_collection.Manufacturer}\" / \"{_collection.Product}\"");
        _log.AppendLine(_model != null ? $"Model table: {_model.Name}{(_model.OpenRgbListed ? " (also listed by OpenRGB)" : "")}"
                                       : "Model table: not listed; using the eVision family defaults");

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            var request = EVisionProtocol.BuildFrame(EVisionProtocol.CmdReadCapabilities, 0, default, 7);
            _log.AppendLine($"Probe {attempt}: read capabilities → {EVisionProtocol.Hex(request, 12)}");
            var reply = Query(request, attempt == 1 ? 400 : 800, out byte[]? raw);
            _log.AppendLine(raw == null ? "  no answer" : $"  answer {EVisionProtocol.Hex(raw, 20)}");
            if (!reply.Valid) continue;

            Dialect = EVisionDialect.V2;
            if (reply.Ok && reply.Payload.Length >= 7)
            {
                bool signature = reply.Payload[0] == 0xAA || reply.Payload[1] == 0x55;
                if (reply.Payload[5] > 0) _slots = reply.Payload[5];
                _log.AppendLine($"  v2 dialect confirmed{(signature ? " (AA 55 signature)" : " (echo matched, no AA 55 signature)")}; LED slots {_slots}, macro area {reply.Payload[6] * 0x80} bytes");
            }
            else
            {
                _log.AppendLine($"  v2 framing confirmed, capabilities status {reply.Status}; using {_slots} LED slots");
            }

            var profile = Read(EVisionProtocol.CmdReadConfig, EVisionProtocol.OffsetCurrentProfile, 1);
            _currentProfile = profile is { Length: 1 } && profile[0] < EVisionProtocol.ProfileCount ? profile[0] : 0;
            _log.AppendLine($"  active on-board profile: {_currentProfile + 1}");
            return;
        }

        Dialect = EVisionDialect.Legacy;
        _log.AppendLine("Result: no v2 answer. The keyboard may use the legacy write-only dialect, another firmware, or");
        _log.AppendLine("        the keyboard's own lighting app may be holding the endpoint. Writes stay disabled until you enable");
        _log.AppendLine("        experimental control for this keyboard in the keyboard's Lighting settings (Devices > the keyboard > Settings).");
    }

    // ---- transport helpers -----------------------------------------------------------------------

    private EVisionProtocol.Reply Query(byte[] request, int timeoutMs, out byte[]? lastRaw)
    {
        lastRaw = null;
        _transport.Flush();
        if (!_transport.Write(request)) return new EVisionProtocol.Reply(false, -1, Array.Empty<byte>());
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            int remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0) return new EVisionProtocol.Reply(false, -1, Array.Empty<byte>());
            var raw = _transport.Read(remaining);
            if (raw == null) return new EVisionProtocol.Reply(false, -1, Array.Empty<byte>());
            if (raw.Length == EVisionProtocol.FrameLength + 1 && raw[0] == 0) raw = raw[1..];
            lastRaw = raw;
            var reply = EVisionProtocol.ParseReply(request, raw);
            if (reply.Valid) return reply;
            // Not ours (e.g. a stale or unrelated report on the same collection): keep listening.
        }
    }

    private EVisionProtocol.Reply Query(byte command, ushort offset = 0, ReadOnlySpan<byte> payload = default, int? sizeField = null, int timeoutMs = 500) =>
        Query(EVisionProtocol.BuildFrame(command, offset, payload, sizeField), timeoutMs, out _);

    private byte[]? Read(byte command, int offset, int size)
    {
        var result = new byte[size];
        int done = 0;
        while (done < size)
        {
            int n = Math.Min(size - done, EVisionProtocol.MaxPayload);
            var reply = Query(command, (ushort)(offset + done), default, n);
            if (!reply.Ok || reply.Payload.Length == 0 || reply.Payload.Length > n) return null;
            reply.Payload.CopyTo(result, done);
            done += reply.Payload.Length;
        }
        return result;
    }

    private void WriteV2(byte command, int offset, byte[] data)
    {
        foreach (var frame in EVisionProtocol.ChunkedFrames(command, offset, data))
        {
            var reply = Query(frame, 500, out _);
            if (!reply.Ok)
                throw new IOException(reply.Valid
                    ? $"The keyboard rejected command 0x{command:X2} at offset {frame[5] | frame[6] << 8} (status {reply.Status})."
                    : $"The keyboard did not acknowledge command 0x{command:X2}. Is the keyboard's own lighting app running?");
        }
    }

    private void WriteLegacy(byte[] frame)
    {
        _transport.Write(frame);
        _transport.Read(150); // the legacy firmware answers each packet; the content is not checked
    }

    private void EnsureWritable()
    {
        if (Dialect == EVisionDialect.Legacy && !_legacyWritesAllowed)
            throw new InvalidOperationException(
                "This keyboard did not answer the safe detection probe, so Relay will not write to it yet. " +
                "Turn on \"Experimental control\" in the keyboard's Lighting settings to try the legacy eVision commands.");
    }

    // ---- IRgbDevice ------------------------------------------------------------------------------

    public LightingState? ReadState()
    {
        if (Dialect != EVisionDialect.V2) return null;
        lock (_io)
        {
            var p = Read(EVisionProtocol.CmdReadConfig, EVisionProtocol.OffsetCurrentProfile, 1);
            if (p == null) return null;
            _currentProfile = p[0] < EVisionProtocol.ProfileCount ? p[0] : 0;
            var block = Read(EVisionProtocol.CmdReadConfig, EVisionProtocol.ProfileOffset(_currentProfile), EVisionProtocol.ConfigBlockSize);
            if (block == null) return null;
            var state = EVisionProtocol.DecodeConfig(block, _currentProfile);
            if (!EVisionProtocol.Modes.Any(m => m.Value == state.ModeValue)) state.ModeValue = 0x06;
            return state;
        }
    }

    public void Apply(LightingState state)
    {
        EnsureWritable();
        lock (_io)
        {
            if (Dialect == EVisionDialect.Legacy)
            {
                var block = EVisionProtocol.EncodeConfig(state, legacy: true);
                WriteLegacy(EVisionProtocol.BuildFrame(EVisionProtocol.CmdWriteConfig, 0, block.AsSpan(0, 8)));
                return;
            }

            Query(EVisionProtocol.CmdBeginConfigure);
            try
            {
                if (state.Profile >= 0 && state.Profile < EVisionProtocol.ProfileCount && state.Profile != _currentProfile)
                {
                    WriteV2(EVisionProtocol.CmdWriteConfig, EVisionProtocol.OffsetCurrentProfile, new[] { (byte)state.Profile });
                    _currentProfile = state.Profile;
                }
                else
                {
                    var p = Read(EVisionProtocol.CmdReadConfig, EVisionProtocol.OffsetCurrentProfile, 1);
                    _currentProfile = p is { Length: 1 } && p[0] < EVisionProtocol.ProfileCount ? p[0] : 0;
                }

                ushort baseOffset = EVisionProtocol.ProfileOffset(_currentProfile);
                var block = EVisionProtocol.EncodeConfig(state, legacy: false);
                if (state.ModeValue == EVisionProtocol.ModeCustom)
                {
                    // Keep the stored LED-mode byte; the custom colour set lives at its own offset.
                    WriteV2(EVisionProtocol.CmdWriteConfig, baseOffset, block.AsSpan(0, EVisionProtocol.ParamLedModeColor).ToArray());
                    WriteV2(EVisionProtocol.CmdWriteConfig, baseOffset + EVisionProtocol.ParamCurrentCustomSet, new byte[] { 0 });
                }
                else
                {
                    WriteV2(EVisionProtocol.CmdWriteConfig, baseOffset, block);
                }
            }
            finally
            {
                Query(EVisionProtocol.CmdEndConfigure);
            }
        }
    }

    public void SetPerKey(IReadOnlyDictionary<int, RgbColor> colors, LightingState state, bool persist)
    {
        EnsureWritable();
        if (Dialect == EVisionDialect.Legacy)
        {
            if (!persist) throw new NotSupportedException("Live per-key preview needs the v2 firmware dialect.");
            lock (_io)
            {
                var data = EVisionProtocol.ColorBuffer(DefaultSlots, colors);
                foreach (var frame in EVisionProtocol.ChunkedFrames(EVisionProtocol.CmdLegacyWriteCustomColors, 0, data, EVisionProtocol.LegacyColorChunk))
                    WriteLegacy(frame);
            }
            var custom = state.Clone();
            custom.ModeValue = EVisionProtocol.ModeCustom;
            Apply(custom);
            return;
        }

        lock (_io)
        {
            var data = EVisionProtocol.ColorBuffer(_slots, colors);
            if (!persist)
            {
                WriteV2(EVisionProtocol.CmdDirectColors, 0, data);
                return;
            }
            Query(EVisionProtocol.CmdBeginConfigure);
            try
            {
                WriteV2(EVisionProtocol.CmdWriteCustomColors, 0, data); // colour set 1 of 10
            }
            finally
            {
                Query(EVisionProtocol.CmdEndConfigure);
            }
        }
        var customState = state.Clone();
        customState.ModeValue = EVisionProtocol.ModeCustom;
        Apply(customState);
    }

    public void Identify(int ledSlot, RgbColor color)
    {
        if (Dialect != EVisionDialect.V2) throw new NotSupportedException("Key identification needs the v2 firmware dialect.");
        lock (_io)
        {
            var data = EVisionProtocol.ColorBuffer(_slots, new Dictionary<int, RgbColor> { [ledSlot] = color });
            WriteV2(EVisionProtocol.CmdDirectColors, 0, data);
        }
    }

    public void EndTemporary()
    {
        if (Dialect != EVisionDialect.V2) return;
        lock (_io) Query(EVisionProtocol.CmdEndDirect);
    }

    public void Dispose() => _transport.Dispose();

    /// <summary>Creates a driver around an already-open transport (used by the protocol tests).</summary>
    internal static EVisionKeyboard ForTest(HidCollection c, IReportTransport t, bool legacyAllowed)
    {
        var kb = new EVisionKeyboard(c, t, legacyAllowed);
        kb.Probe();
        return kb;
    }
}
