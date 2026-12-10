using System.Text;
using Relay.Manager.Rgb;
using Relay.Manager.Rgb.Hid;

namespace Relay.Manager.Mice.Compx;

/// <summary>
/// One Compx mouse (through its receiver or its cable). Opening it only reads: the settings area of
/// the flash is read and every record's checksum and range is checked. Writing is enabled only when
/// that layout is recognised, every write is acknowledged and read back, and only records that
/// changed are written (the flash wears, and untouched settings stay exactly as they were).
/// </summary>
public sealed class CompxMouse : IDisposable
{
    private readonly IReportTransport _io;
    private readonly object _gate = new();
    private readonly StringBuilder _log = new();
    private readonly Func<int, Task>? _delay;

    public CompxMouse(IReportTransport io, string id, string name, bool wired, Func<int, Task>? delay = null,
                      CompxLayout layout = CompxLayout.Redragon)
    {
        _io = io;
        Id = id;
        Name = name;
        Wired = wired;
        _delay = delay;
        Layout = layout;
        DpiCodec = layout == CompxLayout.Atk ? CompxDpiCodec.Unknown : CompxDpiCodec.Linear;
    }

    public CompxLayout Layout { get; }
    /// <summary>How this mouse stores DPI (ATK firmware: chosen by the mouse's cid/mid after <see cref="Read"/>).</summary>
    public CompxDpiCodec DpiCodec { get; private set; }
    public (int Cid, int Mid)? CidMid { get; private set; }
    public int MaxDpi => CompxProtocol.MaxDpiFor(DpiCodec);

    public string Id { get; }
    public string Name { get; }
    public bool Wired { get; }
    /// <summary>The settings layout was read back with valid checksums and sensible values.</summary>
    public bool Recognized { get; private set; }
    public string Diagnostics => _log.ToString();
    public CompxSettings? Settings { get; private set; }

    private void Sleep(int ms)
    {
        if (_delay != null) _delay(ms).GetAwaiter().GetResult();
        else Thread.Sleep(ms);
    }

    /// <summary>Sends one request and waits for its reply (unsolicited status reports are skipped).</summary>
    private byte[]? Exchange(byte command, ushort address, ReadOnlySpan<byte> payload, int timeoutMs = 700, bool matchAddress = true)
    {
        var packet = CompxProtocol.Packet(command, address, payload);
        _io.Flush();
        if (!_io.Write(packet)) return null;
        var end = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return null;
            var r = _io.Read(left);
            if (r == null) return null;
            if (CompxProtocol.IsReply(r, command, matchAddress ? address : null)) return r;
        }
    }

    /// <summary>Reads up to 10 bytes of flash; null when the mouse does not answer (asleep, out of range).</summary>
    public byte[]? ReadFlash(ushort address, int length)
    {
        lock (_gate)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var r = Exchange(CompxProtocol.ReadFlash, address, new byte[Math.Clamp(length, 1, CompxProtocol.MaxChunk)]);
                if (r == null) continue;
                int n = r[5] > 0 && r[5] <= CompxProtocol.MaxChunk ? r[5] : length;
                return r.AsSpan(6, Math.Min(n, length)).ToArray();
            }
            return null;
        }
    }

    /// <summary>Writes one record, waits for the acknowledgement and checks it by reading it back.</summary>
    public bool WriteFlash(ushort address, byte[] data)
    {
        lock (_gate)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var ack = Exchange(CompxProtocol.WriteFlash, address, data, 500);
                Sleep(15);
                var back = ReadFlash(address, data.Length);
                if (back != null && back.AsSpan().SequenceEqual(data)) return true;
                _log.AppendLine($"write 0x{address:X4} attempt {attempt + 1}: ack {(ack != null ? "yes" : "no")}, read-back {(back == null ? "none" : Convert.ToHexString(back))}");
            }
            return false;
        }
    }

    /// <summary>Reads all settings and decides whether the layout is the known Compx one.</summary>
    public CompxSettings? Read()
    {
        _log.Clear();
        var s = new CompxSettings();
        bool ok = true;
        if (Layout == CompxLayout.Atk) ReadCidMid();

        byte[]? Reg(ushort addr, string name)
        {
            var r = ReadFlash(addr, 2);
            if (r == null) { _log.AppendLine($"{name} @0x{addr:X4}: no answer"); return null; }
            if (!CompxProtocol.Rec2Ok(r)) { _log.AppendLine($"{name} @0x{addr:X4}: {Convert.ToHexString(r)} (checksum mismatch)"); return null; }
            return r;
        }

        var rate = Reg(CompxProtocol.AddrReportRate, "report rate");
        var count = Reg(CompxProtocol.AddrStageCount, "DPI stages");
        var current = Reg(CompxProtocol.AddrCurrentStage, "active stage");
        if (rate == null || count == null || current == null) { Settings = null; Recognized = false; return null; }
        s.RateCode = rate[0];
        s.StageCount = count[0];
        s.CurrentStage = current[0];
        if (!CompxProtocol.Rates.ContainsKey(s.RateCode)) { ok = false; _log.AppendLine($"unknown report rate code {s.RateCode}"); }
        if (s.StageCount is < 1 or > CompxProtocol.StageSlots) { ok = false; _log.AppendLine($"stage count {s.StageCount} out of range"); }
        if (s.CurrentStage < 0 || s.CurrentStage >= Math.Max(1, s.StageCount)) { ok = false; _log.AppendLine($"active stage {s.CurrentStage} out of range"); }

        var lod = Reg(CompxProtocol.AddrLiftOff, "lift-off");
        if (lod != null && (Layout == CompxLayout.Atk ? lod[0] is >= 1 and <= 3 : lod[0] <= 1)) s.LiftOff = lod[0];

        for (int i = 0; i < CompxProtocol.StageSlots; i++)
        {
            var d = ReadFlash((ushort)(CompxProtocol.AddrDpiStages + i * 4), 4);
            bool valid = d != null && CompxProtocol.Rec4Ok(d);
            int? dpi = valid ? CompxProtocol.DecodeDpi(d!, DpiCodec) : null;
            if (dpi is { } v) s.Dpi[i] = v;
            else if (valid && DpiCodec == CompxDpiCodec.Unknown) s.Dpi[i] = 0;   // shown as unknown, never written
            else if (i < s.StageCount) { ok = false; _log.AppendLine($"DPI stage {i + 1}: {(d == null ? "no answer" : Convert.ToHexString(d))}"); }
            else s.Dpi[i] = 800;

            var c = ReadFlash((ushort)(CompxProtocol.AddrDpiColors + i * 4), 4);
            s.Colors[i] = c != null && CompxProtocol.Rec4Ok(c) ? CompxProtocol.DecodeColor(c) : new RgbColor(255, 0, 0);
        }

        int? Opt(ushort addr, string name, int max)
        {
            var r = ReadFlash(addr, 2);
            return r != null && CompxProtocol.Rec2Ok(r) && r[0] <= max ? r[0] : null;
        }
        if (Layout == CompxLayout.Atk)
        {
            s.Debounce = Opt(CompxProtocol.AtkDebounce, "debounce", 30);
            s.MotionSync = Opt(CompxProtocol.AtkMotionSync, "motion sync", 1) is { } ms ? ms == 1 : null;
            s.AngleSnap = Opt(CompxProtocol.AtkAngleSnap, "straight line correction", 1) is { } a ? a == 1 : null;
            s.Ripple = Opt(CompxProtocol.AtkRipple, "ripple correction", 1) is { } rp ? rp == 1 : null;
            s.SleepTime = Opt(CompxProtocol.AtkSleep, "sleep", 255) is { } sl and > 0 ? sl * 10 : null;
            s.SensorMode = Opt(CompxProtocol.AtkSensorMode, "sensor mode", 1);
            s.LightOn = Opt(CompxProtocol.AtkLightEnabled, "DPI light", 1) is { } on ? on == 1 : null;
            if (s.LightOn != null)
            {
                s.LightEffect = Opt(CompxProtocol.AtkLightEffect, "DPI light effect", 2) is { } fx and >= 1 ? fx : null;
                s.LightBrightness = Opt(CompxProtocol.AtkLightBrightness, "DPI light brightness", 255);
                s.LightSpeed = Opt(CompxProtocol.AtkLightSpeed, "DPI light speed", 9);
            }
            s.LongRange = ReadLongRange();
            _log.AppendLine($"ATK firmware, cid/mid {(CidMid is { } cm ? $"{cm.Cid},{cm.Mid}" : "unknown")}, DPI storage {DpiCodec}");
        }
        else
        {
            s.Debounce = Opt(CompxProtocol.AddrDebounce, "debounce", 30);
            s.MotionSync = Opt(CompxProtocol.AddrMotionSync, "motion sync", 1) is { } ms ? ms == 1 : null;
            s.AngleSnap = Opt(CompxProtocol.AddrAngleSnap, "angle snapping", 1) is { } a ? a == 1 : null;
            s.Ripple = Opt(CompxProtocol.AddrRipple, "ripple control", 1) is { } rp ? rp == 1 : null;
            s.SleepTime = Opt(CompxProtocol.AddrSleepTime, "sleep", 255);
            s.LedOffTime = Opt(CompxProtocol.AddrLedOffTime, "LED off time", 255);
        }

        for (int i = 0; i < CompxProtocol.ButtonSlots; i++)
        {
            var b = ReadFlash((ushort)(CompxProtocol.AddrButtons + i * 4), 4);
            s.Buttons[i] = b != null && CompxProtocol.Rec4Ok(b) && b[0] <= 0x0B ? new ButtonAction(b[0], b[1], b[2]) : null;
        }

        Recognized = ok;
        _log.Insert(0, ok ? "Settings layout recognised (all checksums valid).\n" : "Settings layout NOT recognised: Relay will not write to this mouse.\n");
        Settings = s;
        return s;
    }

    /// <summary>Writes what differs between <see cref="Settings"/> and <paramref name="wanted"/>, then reloads the sensor.</summary>
    public (bool Ok, int Written, string Error) Apply(CompxSettings wanted)
    {
        if (!Recognized || Settings == null) return (false, 0, "The mouse's settings were not recognised, so nothing is written.");
        var have = Settings;
        int written = 0;
        string? error = null;

        bool Put(ushort addr, byte[] now, byte[] before)
        {
            if (now.AsSpan().SequenceEqual(before)) return true;
            if (WriteFlash(addr, now)) { written++; return true; }
            error = $"The mouse did not accept the change at 0x{addr:X4}. Move it to wake it up (or plug in the cable) and try again.";
            return false;
        }

        int count = Math.Clamp(wanted.StageCount, 1, CompxProtocol.StageSlots);
        int current = Math.Clamp(wanted.CurrentStage, 0, count - 1);
        bool ok = CompxProtocol.Rates.ContainsKey(wanted.RateCode)
                  && Put(CompxProtocol.AddrReportRate, CompxProtocol.Rec2(wanted.RateCode), CompxProtocol.Rec2(have.RateCode))
                  && Put(CompxProtocol.AddrStageCount, CompxProtocol.Rec2(count), CompxProtocol.Rec2(have.StageCount))
                  && Put(CompxProtocol.AddrCurrentStage, CompxProtocol.Rec2(current), CompxProtocol.Rec2(have.CurrentStage));
        if (ok && wanted.LiftOff is { } lod && have.LiftOff is { } oldLod)
            ok = Put(CompxProtocol.AddrLiftOff, CompxProtocol.Rec2(lod), CompxProtocol.Rec2(oldLod));
        for (int i = 0; ok && i < CompxProtocol.StageSlots; i++)
        {
            if (wanted.Dpi[i] != have.Dpi[i] && CompxProtocol.EncodeDpi(wanted.Dpi[i], DpiCodec) is { } enc)
                ok = Put((ushort)(CompxProtocol.AddrDpiStages + i * 4), enc, CompxProtocol.EncodeDpi(have.Dpi[i], DpiCodec) ?? new byte[4]);
            var c = wanted.Colors[i];
            var oc = have.Colors[i];
            if (ok && c != oc)
                ok = Put((ushort)(CompxProtocol.AddrDpiColors + i * 4), CompxProtocol.Rec4(c.R, c.G, c.B), CompxProtocol.Rec4(oc.R, oc.G, oc.B));
        }
        void Opt(ushort addr, int? now, int? before)
        {
            if (!ok || now is not { } n || before is not { } b) return;   // unknown on this mouse: never written
            ok = Put(addr, CompxProtocol.Rec2(n), CompxProtocol.Rec2(b));
        }
        if (Layout == CompxLayout.Atk)
        {
            Opt(CompxProtocol.AtkDebounce, wanted.Debounce, have.Debounce);
            Opt(CompxProtocol.AtkMotionSync, B(wanted.MotionSync), B(have.MotionSync));
            Opt(CompxProtocol.AtkAngleSnap, B(wanted.AngleSnap), B(have.AngleSnap));
            Opt(CompxProtocol.AtkRipple, B(wanted.Ripple), B(have.Ripple));
            Opt(CompxProtocol.AtkSensorMode, wanted.SensorMode, have.SensorMode);
            if (ok && wanted.SleepTime is { } sec && have.SleepTime is { } oldSec && sec != oldSec)
            {
                // As ATK Hub does: the sleep time also goes to the sensor's own sleep timer, which is switched on.
                int v = Math.Clamp(sec / 10, 1, 255);
                ok = Put(CompxProtocol.AtkSleep, CompxProtocol.Rec2(v), CompxProtocol.Rec2(oldSec / 10))
                     && Put(CompxProtocol.AtkSensorSleepEnabled, CompxProtocol.Rec2(1), ReadRaw(CompxProtocol.AtkSensorSleepEnabled))
                     && Put(CompxProtocol.AtkSensorSleepTime, CompxProtocol.Rec2(v), ReadRaw(CompxProtocol.AtkSensorSleepTime));
            }
            if (ok && wanted.LightOn is { } on && have.LightOn is { } wasOn)
            {
                if (on)
                {
                    int fx = wanted.LightEffect ?? have.LightEffect ?? 1;
                    ok = Put(CompxProtocol.AtkLightEffect, CompxProtocol.Rec2(fx), have.LightEffect is { } ofx ? CompxProtocol.Rec2(ofx) : new byte[2]);
                    if (wanted.LightBrightness is { } br) Opt(CompxProtocol.AtkLightBrightness, br, have.LightBrightness ?? -1);
                    if (wanted.LightSpeed is { } sp) Opt(CompxProtocol.AtkLightSpeed, sp, have.LightSpeed ?? -1);
                }
                Opt(CompxProtocol.AtkLightEnabled, on ? 1 : 0, wasOn ? 1 : 0);
            }
            if (ok && wanted.LongRange is { } lr && have.LongRange is { } oldLr && lr != oldLr)
            {
                if (WriteLongRange(lr)) written++;
                else { ok = false; error = "The mouse did not accept the long range setting."; }
            }
        }
        else
        {
            Opt(CompxProtocol.AddrDebounce, wanted.Debounce, have.Debounce);
            Opt(CompxProtocol.AddrMotionSync, B(wanted.MotionSync), B(have.MotionSync));
            Opt(CompxProtocol.AddrAngleSnap, B(wanted.AngleSnap), B(have.AngleSnap));
            Opt(CompxProtocol.AddrRipple, B(wanted.Ripple), B(have.Ripple));
            Opt(CompxProtocol.AddrSleepTime, wanted.SleepTime, have.SleepTime);
        }
        for (int i = 0; ok && i < CompxProtocol.ButtonSlots; i++)
        {
            if (wanted.Buttons[i] is not { } nb || have.Buttons[i] is not { } ob || nb == ob) continue;
            ok = Put((ushort)(CompxProtocol.AddrButtons + i * 4), CompxProtocol.Rec4(nb.Kind, nb.Param1, nb.Param2), CompxProtocol.Rec4(ob.Kind, ob.Param1, ob.Param2));
        }

        if (written > 0 && Layout == CompxLayout.Redragon) ReloadSensor();   // ATK firmware applies each write at once
        Read();  // what the mouse holds now (also after a partial failure)
        return (ok, written, error ?? "");
    }

    private static int? B(bool? v) => v is { } b ? (b ? 1 : 0) : null;

    private byte[] ReadRaw(ushort address) => ReadFlash(address, 2) ?? new byte[2];

    /// <summary>ATK firmware: which mouse is behind the receiver (picks the DPI table).</summary>
    private void ReadCidMid()
    {
        byte[]? r;
        lock (_gate) r = Exchange(CompxProtocol.GetCidMid, 0, ReadOnlySpan<byte>.Empty, matchAddress: false);
        if (r == null) { _log.AppendLine("cid/mid: no answer"); return; }
        CidMid = (r[6], r[7]);
        DpiCodec = CompxProtocol.Paw3395SeMice.Contains(CidMid.Value) ? CompxDpiCodec.Paw3395Se
                 : CompxProtocol.LinearDpiMice.Contains(CidMid.Value) || Id.StartsWith("compx:3554:", StringComparison.OrdinalIgnoreCase) ? CompxDpiCodec.Linear
                 : CompxDpiCodec.Unknown;
    }

    private bool? ReadLongRange()
    {
        byte[]? r;
        lock (_gate) r = Exchange(CompxProtocol.GetFarDistance, 0, ReadOnlySpan<byte>.Empty, matchAddress: false);
        return r != null && r[2] == 0 && r[6] <= 1 ? r[6] == 1 : null;   // r[2]: status (0 = success)
    }

    private bool WriteLongRange(bool on)
    {
        var payload = new byte[CompxProtocol.MaxChunk];
        payload[0] = (byte)(on ? 1 : 0);
        lock (_gate) Exchange(CompxProtocol.SetFarDistance, 0, payload, 500, matchAddress: false);
        Sleep(15);
        return ReadLongRange() == on;
    }

    /// <summary>Makes the sensor pick up the new values without unplugging.</summary>
    public void ReloadSensor()
    {
        lock (_gate)
        {
            _io.Write(CompxProtocol.Packet(CompxProtocol.ReloadConfig, 0, new byte[] { 0 }));
            Sleep(60);
        }
    }

    /// <summary>Switches the active DPI stage right away (writes one register and reloads).</summary>
    public bool SetStage(int stage)
    {
        if (!Recognized || Settings == null) return false;
        stage = Math.Clamp(stage, 0, Settings.StageCount - 1);
        if (!WriteFlash(CompxProtocol.AddrCurrentStage, CompxProtocol.Rec2(stage))) return false;
        Settings.CurrentStage = stage;
        if (Layout == CompxLayout.Redragon) ReloadSensor();
        return true;
    }

    /// <summary>Restores the mouse's own defaults (the same as the vendor app's reset).</summary>
    public bool FactoryReset()
    {
        lock (_gate)
        {
            bool sent = _io.Write(CompxProtocol.Packet(CompxProtocol.FactoryReset, 0, new byte[] { 1 }));
            Sleep(300);
            return sent;
        }
    }

    public void Dispose() => _io.Dispose();
}
