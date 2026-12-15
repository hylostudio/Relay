using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Relay.Manager.Rgb;
using Relay.Manager.Rgb.Aula;
using Relay.Manager.Rgb.EVision;
using Relay.Manager.Rgb.Hid;
using Relay.Manager.Rgb.Layouts;
using Relay.Manager.Rgb.OpenRgb;
using Relay.Manager.Mice.Compx;
using Relay.Manager.Models;
using Relay.Manager.Services;
using Relay.Manager.Services.Macros;
using Relay.Manager.Services.Audio;

int failures = 0, passed = 0;
void Check(bool ok, string what)
{
    if (ok) passed++;
    else { failures++; Console.WriteLine("FAIL: " + what); }
}
void Throws<T>(Action a, string what) where T : Exception
{
    try { a(); Check(false, what + " (no exception)"); }
    catch (T) { Check(true, what); }
    catch (Exception ex) { Check(false, $"{what} (threw {ex.GetType().Name})"); }
}

{
    var entries = ReleaseHistory.Read("""
        # Relay 1.0.0
        - Old
        # Relay 1.0.1
        - First
        # Relay 1.5.0-nightly.432
        - Skip
        # Relay 1.4.1
        - **Navigation** changes
        # Changelog
        ## 1.0.0
        """).ToList();
    Check(entries.Count == 2, "only stable releases since 1.0.1");
    Check(entries[0].Version == new Version(1, 4, 1), "newest release first");
    Check(entries[0].Lines.Single() == "• **Navigation** changes", "keep Markdown for rich text");
    Check(entries[1].Lines.Single() == "• First", "nightly body excluded");
}

// Battery series and updater contracts, shared with the desktop app.
{
    var now = DateTimeOffset.FromUnixTimeSeconds(1900000000);
    var history = new List<BatteryPoint>();
    bool Add(int minutes, int level, bool charging = false) =>
        BatterySeries.Add(history, new(now.AddMinutes(minutes), level, charging), now);
    Check(Add(-60, 80) && !Add(-55, 80) && !Add(-61, 70), "duplicate and out-of-order samples");
    Check(Add(-30, 75) && Add(0, 70) && BatterySeries.HoursLeft(history, now) == 7, "steady discharge runtime");
    Check(BatterySeries.HoursLeft(history, now.AddHours(1)) == null, "stale trend expires");
    Check(!Add(1, 50) && !Add(0, 120), "invalid samples rejected");
    history.Clear();
    Check(Add(-90, 90) && Add(-30, 75) && Add(0, 70) && BatterySeries.HoursLeft(history, now) == null, "ignore discharge before gap");
    history.Clear();
    Check(Add(-60, 70) && Add(-30, 70, true) && Add(0, 80) && BatterySeries.HoursLeft(history, now) == null, "charging interrupts trend");
    history.Clear();
    Check(Add(-30, 50) && Add(-29, 50, true) && Add(-28, 50, false), "capture charging state changes at equal percentage");
}

{
    const string file = "Relay-Setup-1.3.1.exe";
    const string url = "https://github.com/hylostudio/Relay/releases/download/v1.3.1/" + file;
    ReleaseInfo ParseRelease(string address, string tag = "v1.3.1", bool preview = false) =>
        ReleaseInfo.Parse(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            tag_name = tag, prerelease = preview, draft = false,
            assets = new[] { new { name = file, browser_download_url = address } }
        }));
    var release = ParseRelease(url);
    Check(release.Installer == file && release.AssetUrl(file) == url, "official installer link");
    var hash = new string('a', 64);
    Check(release.Checksum(hash + "  " + file + "\r\n") == hash, "read Windows checksum file");
    Throws<InvalidDataException>(() => ParseRelease(url, preview:true), "exclude prerelease");
    Throws<InvalidDataException>(() => ParseRelease(url, "v1.3.1-nightly.1"), "exclude nightly");
    Throws<InvalidDataException>(() => ParseRelease(url.Replace("v1.3.1", "v1.3.0")).AssetUrl(file), "asset from another release");
    Throws<InvalidDataException>(() => ParseRelease(url.Replace("github.com", "example.org")).AssetUrl(file), "unexpected download host");
    Throws<InvalidDataException>(() => release.Checksum("broken  " + file), "reject malformed checksum");
    Throws<InvalidOperationException>(() => release.Checksum(hash + "  another.exe"), "missing installer checksum");
}

var testKeyboard = new HidCollection(@"\\?\hid#vid_320f&pid_5000&mi_01&col03#test", 0x320F, 0x5000, 0x0105, 1,
    0xFF1C, 0x0092, 64, 64, 0, "RGB Keyboard", "Evision");

// AULA F75 wired table framing and preservation (no hardware I/O).
{
    var config = new byte[128]; config[126] = 0x5A; config[127] = 0xA5; config[10] = 1; config[45] = 0xAB;
    var frame = Relay.Manager.Rgb.Aula.AulaProtocol.Frame(0x84,128,config);
    Check(frame.Length == 520 && frame.Take(8).SequenceEqual(new byte[]{6,0x84,0,0,1,0,128,0}), "AULA config frame header");
    Check(Relay.Manager.Rgb.Aula.AulaProtocol.Decode(frame,0x84,128)!.SequenceEqual(config), "AULA reply round trip");
    Check(Relay.Manager.Rgb.Aula.AulaProtocol.Decode(frame,0x86,128) == null, "AULA rejects wrong command");
    var edited = Relay.Manager.Rgb.Aula.AulaProtocol.EditEffect(config,new LightingState { ModeValue=2,Brightness=9,Speed=4 },6);
    Check(edited[10]==2 && edited[60]==9 && edited[61]==0x46 && edited[45]==0xAB && config[10]==1, "AULA effect preserves unrelated bytes");
    var options=Relay.Manager.Rgb.Aula.AulaProtocol.EditOptions(config,3,0,0,20,true);
    Check(options[18]==3 && options[26]==0 && options[24]==20 && options[15]==1 && options[45]==0xAB,"AULA settings preserve unknown bytes");
    var colors=Relay.Manager.Rgb.Aula.AulaProtocol.Colors(new Dictionary<int,RgbColor>{{8,new RgbColor(1,2,3)}});
    Check(colors[8]==1 && colors[134]==2 && colors[260]==3,"AULA planar RGB encoding");
    Check(Relay.Manager.Rgb.Aula.AulaKeyboard.Slots["Q"]==8 && Relay.Manager.Rgb.Aula.AulaKeyboard.Slots["P"]==62,"AULA physical matrix mapping");
}

// AULA 2.4 GHz framing: no hardware needed. Test ordered/unordered, missing, duplicate and invalid replies.
{
    var config=Enumerable.Range(0,128).Select(i=>(byte)i).ToArray();
    var frames=AulaWirelessProtocol.Frames(0x44,config);
    Check(frames.Length==10 && frames[0][4]==14 && frames[9][4]==2,"AULA wireless 128 bytes in ten chunks");
    Check(frames.All(AulaWirelessProtocol.Valid),"AULA wireless checksums");
    Check(AulaWirelessProtocol.Assemble(frames.Reverse(),0x44,128)!.SequenceEqual(config),"AULA indexed assembly");
    Check(AulaWirelessProtocol.Assemble(frames.Append(frames[3]),0x44,128)!.SequenceEqual(config),"AULA identical duplicate ignored");
    Check(AulaWirelessProtocol.Assemble(frames.Skip(1),0x44,128)==null,"AULA missing packet rejected");
    var conflict=AulaWirelessProtocol.Packet(0x44,10,3,new byte[14]);
    Check(AulaWirelessProtocol.Assemble(frames.Append(conflict),0x44,128)==null,"AULA conflicting duplicate rejected");
    var bad=(byte[])frames[1].Clone(); bad[19]^=1;
    Check(!AulaWirelessProtocol.Valid(bad) && AulaWirelessProtocol.Assemble(frames.Where((_,i)=>i!=1).Append(bad),0x44,128)==null,"AULA checksum failure rejected");
    var valid=new byte[128]; valid[0]=1; valid[10]=2; valid[24]=2; valid[126]=0x5A; valid[127]=0xA5;
    Check(AulaWirelessProtocol.SafeConfig(valid),"AULA validated configuration");
    valid.AsSpan(0,8).CopyTo(valid.AsSpan(13,8));
    Check(!AulaWirelessProtocol.SafeConfig(valid),"AULA shifted config rejected");
    var wireless=new HidCollection("test",0x3554,0xFA09,0,1,0xFF02,2,20,20,0,"2.4G Wireless Receiver","Compx");
    Check(AulaKeyboard.IsWirelessCollection(wireless) && !AulaKeyboard.IsWirelessCollection(wireless with {UsagePage=1}),"AULA exact vendor collection");
}

// ---- framing ------------------------------------------------------------------------------------
{
    var begin = EVisionProtocol.BuildFrame(EVisionProtocol.CmdBeginConfigure);
    Check(begin[0] == 0x04 && begin[1] == 0x01 && begin[2] == 0x00 && begin[3] == 0x01 && begin.Skip(4).All(b => b == 0),
        "begin frame matches the fixed OpenRGB packet 04 01 00 01");
    var caps = EVisionProtocol.BuildFrame(EVisionProtocol.CmdReadCapabilities, 0, default, 7);
    Check(caps[1] == 0x0A && caps[2] == 0 && caps[3] == 0x03 && caps[4] == 7, "capabilities request checksum = 3 + 7");
    var big = EVisionProtocol.BuildFrame(0x06, 0x0141, Enumerable.Repeat((byte)0xFF, 56).ToArray());
    int sum = big.Skip(3).Sum(b => b);
    Check(big[1] == (byte)sum && big[2] == (byte)(sum >> 8) && big[5] == 0x41 && big[6] == 0x01, "16-bit checksum and offset bytes");
    Throws<ArgumentOutOfRangeException>(() => EVisionProtocol.BuildFrame(0x06, 0, new byte[57]), "payload over 56 bytes is rejected");
    Check(EVisionProtocol.ChunkedFrames(0x0B, 0, new byte[378]).Count() == 7, "378 colour bytes → 7 frames of ≤56");
    Check(EVisionProtocol.ChunkedFrames(0x11, 0, new byte[378], EVisionProtocol.LegacyColorChunk).Count() == 7, "legacy 0x36 chunks");
    Check(EVisionProtocol.DeviceSpeed(5) == 0 && EVisionProtocol.DeviceSpeed(0) == 5 && EVisionProtocol.UiSpeed(3) == 2, "speed is inverted");
    Check(EVisionProtocol.SurmountTheme(new RgbColor(255, 0, 0)) == 0 && EVisionProtocol.SurmountTheme(new RgbColor(0, 255, 0)) == 2 &&
          EVisionProtocol.SurmountTheme(new RgbColor(0, 200, 255)) == 3, "surmount themes from hue");
}

// ---- simulated v2 keyboard ------------------------------------------------------------------------
{
    var fake = new FakeV2Keyboard(slots: 126);
    var kb = EVisionKeyboard.ForTest(testKeyboard, fake, legacyAllowed: false);
    Check(kb.Dialect == EVisionDialect.V2 && kb.Confidence == ProtocolConfidence.Verified, "v2 dialect detected by read-only probe");
    Check(fake.WritesBeforeProbeEnded == 0, "probe performed no configuration writes");
    Check(kb.Capabilities.LedSlots == 126 && kb.Capabilities.ProfileCount == 3, "capabilities parsed");
    Check(kb.Name == "eVision keyboard 320F:5000" && kb.Layout == KeyboardLayout.Ansi104, "eVision model and layout");

    var state = new LightingState { ModeValue = 0x05, Brightness = 3, Speed = 4, Color = new RgbColor(255, 32, 64), Direction = RgbDirection.LeftOrUp };
    kb.Apply(state);
    int p = fake.Config[0];
    int baseOff = p * 0x40 + 1;
    Check(fake.Config[baseOff] == 0x05 && fake.Config[baseOff + 1] == 3 && fake.Config[baseOff + 2] == 1, "mode, brightness, inverted speed stored");
    Check(fake.Config[baseOff + 5] == 255 && fake.Config[baseOff + 6] == 32 && fake.Config[baseOff + 7] == 64, "colour stored");
    Check(fake.BeginCount == 1 && fake.EndCount == 1, "writes wrapped in begin/end configure");
    var read = kb.ReadState();
    Check(read != null && read.ModeValue == 0x05 && read.Brightness == 3 && read.Speed == 4 && read.Color == state.Color, "state reads back");

    state.Profile = 2;
    state.ModeValue = 0x06;
    kb.Apply(state);
    Check(fake.Config[0] == 2 && fake.Config[2 * 0x40 + 1] == 0x06, "profile switch writes slot 3");

    var perKey = new Dictionary<int, RgbColor> { [0] = new(1, 2, 3), [125] = new(9, 8, 7) };
    kb.SetPerKey(perKey, state, persist: true);
    Check(fake.Custom[0] == 1 && fake.Custom[125 * 3 + 2] == 7, "custom colour set written");
    Check(fake.Config[2 * 0x40 + 1] == EVisionProtocol.ModeCustom && fake.Config[2 * 0x40 + 1 + 0x19] == 0, "custom mode + colour set selected");

    kb.Identify(42, new RgbColor(255, 255, 255));
    Check(fake.Direct[42 * 3] == 255 && fake.Direct.Where((b, i) => i / 3 != 42).All(b => b == 0), "identify lights exactly one slot");
    kb.EndTemporary();
    Check(fake.EndDirectCount == 1, "end direct mode sent");

    fake.RejectWrites = true;
    Throws<IOException>(() => kb.Apply(state), "a rejected write surfaces as an error");
}

// ---- silent keyboard (legacy / unknown firmware) ----------------------------------------------------
{
    var silent = new SilentKeyboard();
    var kb = EVisionKeyboard.ForTest(testKeyboard, silent, legacyAllowed: false);
    Check(kb.Dialect == EVisionDialect.Legacy && kb.Confidence == ProtocolConfidence.Unverified, "no answer → legacy/unverified");
    Check(silent.Frames.All(f => f[3] == EVisionProtocol.CmdReadCapabilities), "probe only sent read requests");
    int before = silent.Frames.Count;
    Throws<InvalidOperationException>(() => kb.Apply(new LightingState()), "unverified keyboard refuses writes without opt-in");
    Check(silent.Frames.Count == before, "nothing was written");

    var allowed = EVisionKeyboard.ForTest(testKeyboard, silent, legacyAllowed: true);
    silent.Frames.Clear();
    allowed.Apply(new LightingState { ModeValue = 6, Brightness = 4, Speed = 5, Color = new RgbColor(10, 20, 30) });
    var f = silent.Frames.Single();
    Check(f[3] == 0x06 && f[4] == 8 && f[5] == 0 && f[8] == 6 && f[9] == 4 && f[10] == 0 && f[13] == 10 && f[15] == 30,
        "legacy mode packet = parameter 0, 8 bytes");
    Throws<NotSupportedException>(() => allowed.Identify(1, RgbColor.White), "legacy has no live identify");
}

// ---- layouts ---------------------------------------------------------------------------------------
{
    var l = KeyboardLayout.Ansi75;
    Check(l.Keys.Count == 82 && l.Keys.Select(k => k.Code).Distinct().Count() == 82, "75% layout: 82 unique keys");
    Check(Math.Abs(l.Width - 16.25) < 0.01 && Math.Abs(l.Height - 6.25) < 0.01, "75% layout size");
    var esc = l.Keys.First(k => k.Code == "Esc");
    var w = l.Keys.First(k => k.Code == "W");
    Check(KeyboardLayout.DefaultSlot(esc, SlotScheme.RowMajor21) == 0 && KeyboardLayout.DefaultSlot(w, SlotScheme.RowMajor21) == 2 * 21 + 2,
        "row-major default slots");
    Check(KeyboardLayout.DefaultSlot(w, SlotScheme.ColumnMajor6) == 2 * 6 + 2, "column-major default slots");
    var map = l.SlotMap(SlotScheme.ColumnMajor6, new Dictionary<string, int> { ["W"] = 77 });
    Check(map["W"] == 77 && map["Esc"] == 0, "calibration overrides the guess");
    Check(KeyboardLayout.Ansi104.Keys.Count == 104, "full-size layout has 104 keys");
}

// ---- colours -----------------------------------------------------------------------------------------
{
    Check(RgbColor.TryParse("#0f8", out var c) && c == new RgbColor(0, 0xFF, 0x88), "short hex parses");
    Check(!RgbColor.TryParse("#12345", out _), "bad hex rejected");
    var hsv = new RgbColor(30, 144, 255).ToHsv();
    var back = RgbColor.FromHsv(hsv.H, hsv.S, hsv.V);
    Check(Math.Abs(back.R - 30) <= 1 && Math.Abs(back.G - 144) <= 1 && back.B == 255, "HSV round trip");
}

// ---- OpenRGB protocol ------------------------------------------------------------------------------
{
    var blob = OrgbTestSerializer.Controller(3);
    var c = OpenRgbProtocol.ParseController(blob, 3, 0);
    Check(c.Name == "Test Mouse" && c.Vendor == "Acme" && c.Type == 6 && c.Modes.Count == 2 && c.ActiveMode == 1, "controller header parsed");
    Check(c.Modes[1].Name == "Breathing" && c.Modes[1].BrightnessMax == 100 && c.Modes[1].Colors.Count == 1, "mode fields parsed");
    Check(c.Zones.Count == 1 && c.Zones[0].MatrixWidth == 2 && c.LedNames.Count == 2 && c.Colors.Count == 2, "zones, LEDs, colours parsed");
    var v2 = OpenRgbProtocol.ParseController(OrgbTestSerializer.Controller(2), 2, 0);
    Check(v2.Modes[1].Speed == 50 && v2.Modes[1].BrightnessMax == 0, "protocol 2 (no brightness) parsed");

    var payload = OpenRgbProtocol.ModePayload(1, c.Modes[1], 3);
    Check(BinaryPrimitives.ReadUInt32LittleEndian(payload) == payload.Length && BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4)) == 1,
        "mode payload size + index");
    var leds = OpenRgbProtocol.LedsPayload(new uint[] { 0x0000FF, 0x00FF00 });
    Check(leds.Length == 14 && BinaryPrimitives.ReadUInt32LittleEndian(leds) == 14 && leds[4] == 2, "LED payload layout");
    Check(OpenRgbProtocol.ToOrgbColor(new RgbColor(1, 2, 3)) == 0x030201, "OpenRGB colour byte order");

    // Live round trip against a tiny fake SDK server.
    using var server = new FakeOpenRgbServer();
    using var client = OpenRgbClient.TryConnect("127.0.0.1", server.Port, 2000);
    Check(client != null && client!.ProtocolVersion == 3, "client negotiated protocol 3");
    var list = client!.ListControllers();
    Check(list.Count == 1 && list[0].Name == "Test Mouse", "controller list over TCP");
    var dev = new OpenRgbDevice(client, list[0]);
    Check(dev.Kind == RgbDeviceKind.Mouse && dev.Capabilities.PerKey, "OpenRGB device kind and per-LED support");
    dev.Apply(new LightingState { ModeValue = 1, Speed = 100, Brightness = 50, Color = new RgbColor(255, 0, 0) });
    var got = server.WaitFor(OpenRgbProtocol.UpdateMode);
    var mode = OrgbTestSerializer.ParseModePayload(got);
    Check(mode.Index == 1 && mode.Mode.Speed == 100 && mode.Mode.Brightness == 50 && mode.Mode.Colors[0] == 0x0000FF && mode.Mode.ColorMode == 2,
        "UPDATEMODE carries mapped speed, brightness and colour");
    dev.Identify(1, new RgbColor(0, 0, 255));
    var ledPacket = server.WaitFor(OpenRgbProtocol.UpdateLeds);
    Check(BinaryPrimitives.ReadUInt16LittleEndian(ledPacket.AsSpan(4)) == 2 && BinaryPrimitives.ReadUInt32LittleEndian(ledPacket.AsSpan(10)) == 0xFF0000,
        "identify uses Direct + UPDATELEDS");
}

// ==== Compx mice (VXE / ATK Dragonfly R1, Redragon M916 Pro) =========================================
{
    var p = CompxProtocol.Packet(CompxProtocol.Battery);
    Check(p.Length == 17 && p[0] == 0x08 && p[1] == 0x04 && p[16] == unchecked((byte)(0x55 - 0x08 - 0x04)), "Compx battery request matches the battery driver's frame");
    var read = CompxProtocol.Packet(CompxProtocol.ReadFlash, 0x002C, new byte[4]);
    Check(read[3] == 0x00 && read[4] == 0x2C && read[5] == 4 && read[16] == CompxProtocol.HostChecksum(read), "read request: address big-endian, length, checksum");
    Check(CompxProtocol.Rec2(1).SequenceEqual(new byte[] { 1, 0x54 }) && CompxProtocol.Rec2Ok(new byte[] { 1, 0x54 }), "2-byte register record");
    Check(CompxProtocol.Rec4(255, 0, 0)[3] == unchecked((byte)(0x55 - 255)), "4-byte record checksum");
    Check(CompxProtocol.DecodeDpi(CompxProtocol.EncodeDpi(800)) == 800 && CompxProtocol.DecodeDpi(CompxProtocol.EncodeDpi(1600)) == 1600, "DPI round trip below 12800");
    Check(CompxProtocol.DecodeDpi(CompxProtocol.EncodeDpi(18000)) == 18000 && CompxProtocol.EncodeDpi(18000)[2] != 0, "DPI round trip above 12800 uses the high bits");
    Check(CompxProtocol.EncodeDpi(812)[0] == CompxProtocol.EncodeDpi(800)[0], "DPI snaps to 50");

    var fake = new FakeCompxMouse();
    var mouse = new CompxMouse(fake, "compx:3554:F58A", "VXE Dragonfly R1", false, _ => Task.CompletedTask);
    var s = mouse.Read();
    Check(s != null && mouse.Recognized, "recognised layout from a valid flash image");
    Check(s!.Rate == 1000 && s.StageCount == 4 && s.Dpi[1] == 800 && s.Colors[1] == new RgbColor(0, 255, 0), "settings decoded");
    Check(fake.Writes == 0, "reading wrote nothing");
    Check(s.Buttons[3] == ButtonAction.Back && s.Buttons[5] == ButtonAction.DpiCycle, "button records decoded");

    var wanted = s.Clone();
    wanted.Dpi[1] = 1200;
    wanted.Colors[1] = new RgbColor(0, 0, 255);
    wanted.RateCode = 2;
    var (ok, written, _) = mouse.Apply(wanted);
    Check(ok && written == 3, "only the three changed records are written");
    Check(fake.Flash.AsSpan(0x0010, 4).SequenceEqual(CompxProtocol.EncodeDpi(1200)) && fake.Flash[0x0030 + 2] == 255 && fake.Flash[0] == 2, "flash holds the new values");
    Check(fake.Reloads == 1, "sensor reloaded once after writing");
    Check(mouse.Settings!.Dpi[1] == 1200, "settings re-read after saving");

    var bad = new FakeCompxMouse();
    bad.Flash[0x0003] ^= 0xFF;  // break the stage-count checksum
    var unknown = new CompxMouse(bad, "x", "x", false, _ => Task.CompletedTask);
    unknown.Read();
    var (ok2, written2, _) = unknown.Apply(new CompxSettings());
    Check(!unknown.Recognized && !ok2 && written2 == 0 && bad.Writes == 0, "unrecognised layout: nothing is written");
}

// ==== ATK / VXE firmware (VXE R1 SE+ on 373B:1085) =====================================================
{
    Check(CompxProtocol.EncodeDpi(800, CompxDpiCodec.Paw3395Se)![0] == 18 && CompxProtocol.EncodeDpi(1200, CompxDpiCodec.Paw3395Se)![0] == 28,
        "PAW3395SE table matches ATK Hub (800 -> 18, 1200 -> 28)");
    var hi = CompxProtocol.EncodeDpi(18000, CompxDpiCodec.Paw3395Se)!;
    Check(hi[0] == 211 && hi[2] == 0x22 && CompxProtocol.DecodeDpi(hi, CompxDpiCodec.Paw3395Se) == 18000, "PAW3395SE above 10 000 uses the double flag");
    Check(CompxProtocol.SnapDpi(10150, CompxDpiCodec.Paw3395Se) == 10200 && CompxProtocol.EncodeDpi(10200, CompxDpiCodec.Paw3395Se) != null, "100-step above 10 000");
    bool allRoundTrip = true;
    for (int d = 50; d <= 18000; d += 50)
    {
        int snapped = CompxProtocol.SnapDpi(d, CompxDpiCodec.Paw3395Se);
        var e = CompxProtocol.EncodeDpi(snapped, CompxDpiCodec.Paw3395Se);
        if (e == null || CompxProtocol.DecodeDpi(e, CompxDpiCodec.Paw3395Se) != snapped) { allRoundTrip = false; break; }
    }
    Check(allRoundTrip, "every PAW3395SE DPI round-trips");

    var fake = FakeCompxMouse.Atk();
    var mouse = new CompxMouse(fake, "compx:373B:1085", "VXE R1 SE+", false, _ => Task.CompletedTask, CompxLayout.Atk);
    var s = mouse.Read();
    Check(s != null && mouse.Recognized && mouse.DpiCodec == CompxDpiCodec.Paw3395Se, "ATK layout recognised, cid/mid 2,31 -> PAW3395SE");
    Check(s!.Dpi[0] == 800 && s.Dpi[1] == 1200 && s.LiftOff == 1 && s.Debounce == 4 && s.MotionSync == true && s.SleepTime == 60,
        "ATK records decoded (DPI, lift-off, debounce, motion sync, sleep 60 s)");
    Check(s.LightOn == false && s.LightEffect == null && s.SensorMode == 0 && s.LongRange == false, "light off, basic sensor mode, long range off");

    var w = s.Clone();
    w.Dpi[0] = 1600; w.LightOn = true; w.LightEffect = 2; w.LightBrightness = 255; w.LightSpeed = 5;
    w.SleepTime = 300; w.SensorMode = 1; w.LongRange = true; w.Debounce = 2;
    var (ok, written, err) = mouse.Apply(w);
    Check(ok, "ATK apply succeeded " + err);
    Check(fake.Flash[0x000C] == CompxProtocol.EncodeDpi(1600, CompxDpiCodec.Paw3395Se)![0], "DPI written with the sensor's table");
    Check(fake.Flash[0x004C] == 2 && fake.Flash[0x004E] == 255 && fake.Flash[0x0050] == 5 && fake.Flash[0x0052] == 1, "DPI light effect written at 0x4C..0x53");
    Check(fake.Flash[0x00AD] == 30 && fake.Flash[0x00B5] == 1 && fake.Flash[0x00B7] == 30, "sleep 5 min -> 30 at 0xAD and the sensor sleep timer, as ATK Hub does");
    Check(fake.Flash[0x00B9] == 1 && fake.FarMode == 1 && fake.Flash[0x00A9] == 2, "sensor mode, long range and debounce");
    Check(fake.Reloads == 0, "ATK firmware: no reload command (0x0F would switch the profile)");
    Check(mouse.Settings!.LightOn == true && mouse.Settings.LightEffect == 2 && mouse.Settings.SleepTime == 300, "settings re-read after saving");

    var unknownSensor = FakeCompxMouse.Atk();
    unknownSensor.Mid = 200;
    var other = new CompxMouse(unknownSensor, "compx:373B:1085", "x", false, _ => Task.CompletedTask, CompxLayout.Atk);
    var os2 = other.Read()!;
    var w2 = os2.Clone();
    w2.Dpi[0] = 5000;
    other.Apply(w2);
    Check(other.DpiCodec == CompxDpiCodec.Unknown && unknownSensor.Flash.AsSpan(0x000C, 4).SequenceEqual(FakeCompxMouse.Atk().Flash.AsSpan(0x000C, 4)),
        "unknown sensor: DPI is never written");
}

// ==== IGH-5000 headset and diagnostics ===============================================================
{
    var igh = KnownDevices.Match(0x4C4A, 0x4155, "IGH-5000");
    Check(igh != null && igh.Category == "Headset" && igh.Model == "ISY IGH-5000", "IGH-5000 identified by ids + product string");
    Check(KnownDevices.Match(0x4C4A, 0x4155, "USB Audio Device") == null && KnownDevices.Match(0x4C4A, 0x4155, null) == null,
        "another Jieli product with the same ids is not called IGH-5000");
    Check(KnownDevices.Match(0x320F, 0x5000, "IGH-5000") == null && KnownDevices.Match(0x4C4A, 0x4156, "IGH-5000") == null, "other ids never match");
    Check(igh!.BatteryNote.StartsWith("Not reported"), "no battery level is claimed for the IGH-5000 receiver");
    Check(igh.BatteryHours == 33, "IGH-5000 battery life for the estimate: 33 h (2.4 GHz mode, manual)");

    var ids = AudioIds.Parse(@"{1}.USB\VID_4C4A&PID_4155&MI_00\7&2B5C1D3&0&0000");
    Check(ids == (0x4C4A, 0x4155), "USB ids parsed from an audio endpoint instance id");
    Check(AudioIds.Parse(@"{2}.\\?\SWD#MMDEVAPI") == (-1, -1) && AudioIds.Parse(null) == (-1, -1), "no ids: -1");
    Check(AudioIds.Redact(@"{1}.USB\VID_4C4A&PID_4155&MI_00\7&2B5C1D3&0&0000") == @"{1}.USB\VID_4C4A&PID_4155&MI_00\…", "instance id redacted (serial / port removed)");

    var report = new DiagnosticsExport.Report { Version = "2.7.0", CapturedUtc = "2026-11-21T08:00:00Z" };
    report.Devices.Add(new DiagnosticsExport.DeviceReport { Name = "ISY IGH-5000", Vid = "4C4A", Pid = "4155", Battery = new() { Note = igh.BatteryNote } });
    report.HidCollections.Add(new DiagnosticsExport.HidReport("4C4A:4155", 3, "000C", "0001", 3, 0, 0, "IGH-5000", "Jieli Technology", "0100"));
    report.DriverNotes.Add(new DeviceNoteSnapshot { Vid = 0x4C4A, Pid = 0x4155, Device = "IGH-5000", Message = "Battery: not reported." });
    string json = DiagnosticsExport.ToJson(report);
    using var doc = System.Text.Json.JsonDocument.Parse(json);
    var root = doc.RootElement;
    bool hasKeys = new[] { "tool", "formatVersion", "version", "capturedUtc", "devices", "hidCollections", "mice", "audioEndpoints", "driverNotes", "errors", "privacy" }
        .All(k => root.TryGetProperty(k, out _));
    Check(hasKeys && root.GetProperty("formatVersion").GetInt32() == 1, "diagnostics JSON has the documented top-level keys");
    Check(root.GetProperty("hidCollections")[0].GetProperty("vidPid").GetString() == "4C4A:4155" &&
          root.GetProperty("devices")[0].GetProperty("battery").GetProperty("percent").GetInt32() == -1, "device and HID entries serialised");
    Check(!json.Contains("\"path\"", StringComparison.OrdinalIgnoreCase) && !json.Contains("\"serial", StringComparison.OrdinalIgnoreCase),
        "no device path or serial fields in the export");
}

// ==== device events (flyouts) ===========================================================================
{
    var clock = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
    var tracker = new DeviceEventTracker(() => clock);
    BatterySnapshot Snap(bool connected, bool asleep, int pct, bool charging = false, bool present = true) => new()
    {
        Devices = present ? new() { new BatteryDeviceSnapshot { Key = "mouse", LastBatteryUnix = new DateTimeOffset(clock).ToUnixTimeSeconds(), Name = "VXE R1", Kind = "Mouse", Connected = connected, Asleep = asleep, Percent = pct, Charging = charging, Vid = 0x3554, Pid = 0xF58A } } : new(),
    };
    Check(tracker.Update(Snap(true, false, 50), 15).Count == 0, "first snapshot is silent");
    var sleep = tracker.Update(Snap(false, true, -1), 15);
    clock = clock.AddMinutes(10);
    var offline = tracker.Update(Snap(false, false, -1), 15);
    var wake = tracker.Update(Snap(true, false, 49), 15);
    Check(sleep.Count == 0 && offline.Count == 0 && wake.Count == 0, "sleeping / offline mouse: no disconnect or connect flyouts");
    var low = tracker.Update(Snap(true, false, 14), 15);
    var again = tracker.Update(Snap(true, false, 13), 15);
    tracker.Update(Snap(false, true, -1), 15);
    var afterWake = tracker.Update(Snap(true, false, 13), 15);
    Check(low.Count == 1 && low[0].Kind == DeviceEventKind.LowBattery && again.Count == 0 && afterWake.Count == 0, "low battery once, not again after sleep");
    var critical = tracker.Update(Snap(true, false, 5), 15);
    Check(critical.Count == 1 && critical[0].Kind == DeviceEventKind.LowBattery, "one more warning at 5%");
    var charge = tracker.Update(Snap(true, false, 6, charging: true), 15);
    Check(charge.Count == 1 && charge[0].Kind == DeviceEventKind.ChargingStarted, "charging reported");
    tracker.Update(Snap(true, false, 40), 15);
    var lowAgain = tracker.Update(Snap(true, false, 15), 15);
    Check(lowAgain.Count == 1, "warned again after charging");
    var gone = tracker.Update(Snap(true, false, 15, present: false), 15);
    clock = clock.AddSeconds(30);
    var goneLater = tracker.Update(Snap(true, false, 15, present: false), 15);
    Check(gone.Count == 0 && goneLater.Count == 1 && goneLater[0].Kind == DeviceEventKind.Disconnected, "receiver unplugged: disconnected after the grace period");
    var back = tracker.Update(Snap(true, false, 15), 15);
    Check(back.Count == 1 && back[0].Kind == DeviceEventKind.Connected, "and connected when it comes back");

    var smart = new DeviceEventTracker(() => clock);
    var policy = new AlertPolicy(15, Overrides: new Dictionary<string, int> { ["battery:mouse"] = 30 });
    int Warnings(int pct) => smart.Update(Snap(true, false, pct), policy).Count(e => e.Kind == DeviceEventKind.LowBattery);
    Check(Warnings(50) == 0 && Warnings(29) == 1 && Warnings(29) == 0, "custom threshold fires once");
    Check(Warnings(40) == 0 && Warnings(20) == 0 && Warnings(10) == 1 && Warnings(5) == 1, "hysteresis and follow-ups");
    Check(Warnings(41) == 0 && Warnings(4) == 1 && Warnings(3) == 0, "rearmed after recovery, skipped intermediate stages");
    smart.Update(Snap(true, false, 98, true), policy);
    Check(smart.Update(Snap(true, false, 100, true), policy).Single().Kind == DeviceEventKind.Charged &&
          smart.Update(Snap(true, false, 100), policy).Count == 0, "one full notification per charge");
    var bad = Snap(true, false, 2);
    bad.Devices[0].Source = "Estimated usage";
    Check(smart.Update(bad, policy).Count == 0, "skip estimates");
    bad.Devices[0].Source = "";
    bad.Devices[0].LastBatteryUnix -= 600;
    Check(smart.Update(bad, policy).Count == 0, "skip stale readings");
    Check(smart.Update(Snap(true,false,4), policy with { Hidden = new HashSet<string> { "mouse" } }).Count == 0, "hidden devices stay quiet");
    Check(smart.Update(Snap(true,false,4), new AlertPolicy(0)).Count == 0, "disabled threshold");
    var custom = new DeviceEventTracker(() => clock)
    {
        Names = new Dictionary<string, string> { ["battery:mouse"] = "Desk mouse" }
    };
    var quiet = policy with { FollowUp = false };
    custom.Update(Snap(true, false, 60), quiet);
    Check(custom.Update(Snap(true, false, 25), quiet).Single().Name == "Desk mouse", "alerts respect device names");
    Check(custom.Update(Snap(true, false, 5), quiet).Count == 0, "follow-up disabled");
    var missing = Snap(false, false, -1);
    missing.Devices[0].Remembered = true;
    custom.Update(missing, policy);
    clock = clock.AddSeconds(27);
    Check(custom.Update(missing, policy).Single().Kind == DeviceEventKind.Disconnected, "remembered devices disconnect after grace");
    var mutedPolicy = policy with { Hidden = new HashSet<string> { "mouse" } };
    Check(custom.Update(Snap(true, false, 12, true), mutedPolicy).Count == 0, "hidden devices suppress reconnection and charge alerts");
    var wired = new DeviceEventTracker(() => clock);
    var kb = new HidDeviceSnapshot { Name = "USB Keyboard", Vid = 0x320F, Pid = 0x5000, UsagePage = 1, Usage = 6 };
    var bt = new HidDeviceSnapshot { Name = "BT Mouse", Vid = 0x1234, Pid = 1, UsagePage = 1, Usage = 2, Bluetooth = true };
    wired.Update(new BatterySnapshot { HidDevices = new() { kb, bt } }, 15);
    var unplug = wired.Update(new BatterySnapshot(), 15);
    clock = clock.AddSeconds(5);
    var unplugLater = wired.Update(new BatterySnapshot(), 15);
    Check(unplug.Count == 0 && unplugLater.Count == 1 && unplugLater[0].Category == "Keyboard", "wired keyboard unplugged; Bluetooth device ignored");
}

// ==== macro recording ===================================================================================
{
    var events = new List<(int, bool, long)> { (0x41, true, 0), (0x41, true, 30), (0x41, false, 60), (0xA2, true, 300), (0x43, true, 320), (0x43, false, 340), (0xA2, false, 400) };
    var steps = MacroRecording.ToSteps(events, withDelays: true);
    Check(steps[0].Kind == MacroStepKind.KeyPress && steps[0].Key == 0x41, "down+up becomes one key press (auto-repeat dropped)");
    Check(steps.Any(x => x.Kind == MacroStepKind.Delay && x.DelayMs == 240), "pause kept");
    Check(steps.Count(x => x.Kind == MacroStepKind.KeyDown && x.Key == 0xA2) == 1 && steps.Last().Kind == MacroStepKind.KeyUp, "held modifier around a key");
    Check(MacroRecording.ToSteps(events, withDelays: false).All(x => x.Kind != MacroStepKind.Delay), "pauses dropped on request");
    Check(KeyNames.Combo(MacroModifiers.Ctrl | MacroModifiers.Shift, 0x43) == "Ctrl + Shift + C", "shortcut names");
}

Console.WriteLine($"{passed} passed, {failures} failed");
return failures == 0 ? 0 : 1;

// ==== fakes ==============================================================================================

/// <summary>Behaves like eVision v2 firmware: echoes every frame and keeps a config/colour memory.</summary>
sealed class FakeV2Keyboard : IReportTransport
{
    private readonly Queue<byte[]> _replies = new();
    private readonly int _slots;
    public readonly byte[] Config = new byte[0x200];
    public readonly byte[] Custom = new byte[512 * 10];
    public readonly byte[] Direct;
    public int BeginCount, EndCount, EndDirectCount, WritesBeforeProbeEnded;
    public bool RejectWrites;
    private bool _probing = true;

    public FakeV2Keyboard(int slots) { _slots = slots; Direct = new byte[slots * 3]; }
    public int InputLength => 64;
    public int OutputLength => 64;
    public void Flush() => _replies.Clear();
    public void Dispose() { }

    public bool Write(byte[] f, int timeoutMs = 500)
    {
        var r = (byte[])f.Clone();
        byte cmd = f[3];
        int size = f[4], offset = f[5] | f[6] << 8;
        if (cmd == 0x03 || cmd == 0x05) { }
        else if (_probing && cmd != 0x01 && cmd != 0x02) WritesBeforeProbeEnded++;
        if (cmd == 0x05 && offset == 0 && size == 1) _probing = false;
        switch (cmd)
        {
            case 0x01: BeginCount++; break;
            case 0x02: EndCount++; break;
            case 0x03: r[8] = 0xAA; r[9] = 0x55; r[13] = (byte)_slots; r[14] = 2; break;
            case 0x05: Array.Copy(Config, offset, r, 8, size); break;
            case 0x06 when RejectWrites: r[7] = 0x01; break;
            case 0x06: Array.Copy(f, 8, Config, offset, size); break;
            case 0x0B: Array.Copy(f, 8, Custom, offset, size); break;
            case 0x12: Array.Copy(f, 8, Direct, offset, size); break;
            case 0x13: EndDirectCount++; break;
        }
        _replies.Enqueue(new byte[] { 0x04, 0xEE, 0xEE, 0x99 }.Concat(new byte[60]).ToArray()); // unrelated report first
        _replies.Enqueue(r);
        return true;
    }

    public byte[]? Read(int timeoutMs) => _replies.Count > 0 ? _replies.Dequeue() : null;
}

/// <summary>Accepts writes and never answers (legacy firmware, or an endpoint held by another app).</summary>
sealed class SilentKeyboard : IReportTransport
{
    public readonly List<byte[]> Frames = new();
    public int InputLength => 64;
    public int OutputLength => 64;
    public bool Write(byte[] report, int timeoutMs = 500) { Frames.Add(report); return true; }
    public byte[]? Read(int timeoutMs) => null;
    public void Flush() { }
    public void Dispose() { }
}

static class OrgbTestSerializer
{
    static void Str(BinaryWriter w, string s) { var b = Encoding.UTF8.GetBytes(s); w.Write((ushort)(b.Length + 1)); w.Write(b); w.Write((byte)0); }

    static void Mode(BinaryWriter w, uint version, string name, uint flags, uint speed, uint[] colors, uint colorMode)
    {
        Str(w, name); w.Write(0); w.Write(flags); w.Write(0u); w.Write(100u);
        if (version >= 3) { w.Write(0u); w.Write(100u); }
        w.Write((uint)colors.Length); w.Write((uint)colors.Length); w.Write(speed);
        if (version >= 3) w.Write(100u);
        w.Write(0u); w.Write(colorMode); w.Write((ushort)colors.Length);
        foreach (var c in colors) w.Write(c);
    }

    public static byte[] Controller(uint version)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0u);
        w.Write(6); Str(w, "Test Mouse");
        if (version >= 1) Str(w, "Acme");
        Str(w, "desc"); Str(w, "1.0"); Str(w, "SN"); Str(w, "HID: x");
        w.Write((ushort)2); w.Write(1);
        Mode(w, version, "Direct", OrgbMode.HasPerLedColor, 0, Array.Empty<uint>(), 1);
        Mode(w, version, "Breathing", OrgbMode.HasSpeed | OrgbMode.HasBrightness | OrgbMode.HasModeSpecificColor | OrgbMode.HasRandomColor, 50, new uint[] { 0x00FF00 }, 2);
        w.Write((ushort)1); Str(w, "Logo"); w.Write(0); w.Write(2u); w.Write(2u); w.Write(2u);
        w.Write((ushort)16); w.Write(1u); w.Write(2u); w.Write(0u); w.Write(1u);
        w.Write((ushort)2); Str(w, "LED 1"); w.Write(0u); Str(w, "LED 2"); w.Write(1u);
        w.Write((ushort)2); w.Write(0x112233u); w.Write(0x445566u);
        w.Flush();
        var b = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)b.Length);
        return b;
    }

    public static (int Index, OrgbMode Mode) ParseModePayload(byte[] p)
    {
        int index = BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(4));
        // Re-use the controller parser: wrap the mode in a minimal controller with one mode.
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0u); w.Write(0); Str(w, "x"); Str(w, "v"); Str(w, "d"); Str(w, "1"); Str(w, "s"); Str(w, "l");
        w.Write((ushort)1); w.Write(0); w.Write(p, 8, p.Length - 8);
        w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0);
        w.Flush();
        var c = OpenRgbProtocol.ParseController(ms.ToArray(), 3, 0);
        return (index, c.Modes[0]);
    }
}

sealed class FakeOpenRgbServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<(uint Id, byte[] Payload)> _received = new();
    private readonly Thread _thread;
    public int Port { get; }

    public FakeOpenRgbServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _thread = new Thread(Serve) { IsBackground = true };
        _thread.Start();
    }

    private void Serve()
    {
        try
        {
            using var tcp = _listener.AcceptTcpClient();
            var s = tcp.GetStream();
            var header = new byte[16];
            while (true)
            {
                if (!ReadAll(s, header)) return;
                uint dev = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                var payload = new byte[BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12))];
                if (!ReadAll(s, payload)) return;
                lock (_received) { _received.Add((id, payload)); Monitor.PulseAll(_received); }
                switch (id)
                {
                    case OpenRgbProtocol.RequestProtocolVersion: Reply(s, 0, id, BitConverter.GetBytes(5u)); break;
                    case OpenRgbProtocol.RequestControllerCount:
                        Reply(s, 0, OpenRgbProtocol.DeviceListUpdated, Array.Empty<byte>()); // notification first
                        Reply(s, 0, id, BitConverter.GetBytes(1u)); break;
                    case OpenRgbProtocol.RequestControllerData:
                        Reply(s, dev, id, OrgbTestSerializer.Controller(BinaryPrimitives.ReadUInt32LittleEndian(payload))); break;
                }
            }
        }
        catch (Exception) { }
    }

    private static void Reply(NetworkStream s, uint dev, uint id, byte[] payload)
    {
        s.Write(OpenRgbProtocol.Header(dev, id, payload.Length));
        s.Write(payload);
    }

    private static bool ReadAll(NetworkStream s, byte[] buf)
    {
        int done = 0;
        while (done < buf.Length) { int n = s.Read(buf, done, buf.Length - done); if (n <= 0) return false; done += n; }
        return true;
    }

    public byte[] WaitFor(uint id)
    {
        lock (_received)
        {
            var until = DateTime.UtcNow.AddSeconds(3);
            while (true)
            {
                var hit = _received.FindLast(r => r.Id == id);
                if (hit.Payload != null) return hit.Payload;
                if (DateTime.UtcNow > until) return Array.Empty<byte>();
                Monitor.Wait(_received, 200);
            }
        }
    }

    public void Dispose() => _listener.Stop();
}

/// <summary>A Compx mouse: answers flash reads/writes like the firmware (with an unsolicited status report thrown in).</summary>
sealed class FakeCompxMouse : IReportTransport
{
    public readonly byte[] Flash = new byte[0x200];
    private readonly Queue<byte[]> _replies = new();
    public int Writes, Reloads, Cid = 2, Mid = 31, FarMode;

    /// <summary>ATK / VXE firmware image (VXE R1 SE+: PAW3395SE, light effect at 0x4C, function records at 0xA9).</summary>
    public static FakeCompxMouse Atk()
    {
        var f = new FakeCompxMouse();
        void Put(int addr, byte[] rec) => rec.CopyTo(f.Flash, addr);
        Put(0x000A, CompxProtocol.Rec2(1));                                    // 1 mm
        int[] dpi = { 800, 1200, 3200, 3200, 3200, 3200, 3200, 3200 };
        for (int i = 0; i < 8; i++) Put(0x000C + i * 4, CompxProtocol.EncodeDpi(dpi[i], CompxDpiCodec.Paw3395Se)!);
        Put(0x004C, new byte[] { 0, 0 });                                      // ATK Hub left the effect record blank (light off)
        Put(0x004E, CompxProtocol.Rec2(16)); Put(0x0050, CompxProtocol.Rec2(3)); Put(0x0052, CompxProtocol.Rec2(0));
        Put(0x00A9, CompxProtocol.Rec2(4)); Put(0x00AB, CompxProtocol.Rec2(1)); Put(0x00AD, CompxProtocol.Rec2(6));
        Put(0x00AF, CompxProtocol.Rec2(1)); Put(0x00B1, CompxProtocol.Rec2(1));
        Put(0x00B5, CompxProtocol.Rec2(0)); Put(0x00B7, CompxProtocol.Rec2(6)); Put(0x00B9, CompxProtocol.Rec2(0));
        return f;
    }

    public FakeCompxMouse()
    {
        void Put(int addr, byte[] rec) => rec.CopyTo(Flash, addr);
        Put(0x0000, CompxProtocol.Rec2(1));      // 1000 Hz
        Put(0x0002, CompxProtocol.Rec2(4));      // 4 stages
        Put(0x0004, CompxProtocol.Rec2(1));      // stage 2 active
        Put(0x000A, CompxProtocol.Rec2(0));      // 1 mm
        int[] dpi = { 400, 800, 1600, 3200, 800, 800, 800, 800 };
        for (int i = 0; i < 8; i++) Put(0x000C + i * 4, CompxProtocol.EncodeDpi(dpi[i]));
        var colors = new[] { (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 0), (255, 0, 255), (0, 255, 255), (255, 255, 255), (255, 128, 0) };
        for (int i = 0; i < 8; i++) Put(0x002C + i * 4, CompxProtocol.Rec4(colors[i].Item1, colors[i].Item2, colors[i].Item3));
        Put(0x004C, CompxProtocol.Rec2(4));
        for (int a = 0x004E; a <= 0x005A; a += 2) Put(a, CompxProtocol.Rec2(0));
        var buttons = ButtonAction.Defaults;
        for (int i = 0; i < 6; i++) Put(0x0060 + i * 4, CompxProtocol.Rec4(buttons[i].Kind, buttons[i].Param1, buttons[i].Param2));
    }

    public int InputLength => 17;
    public int OutputLength => 17;

    public bool Write(byte[] r, int timeoutMs = 500)
    {
        if (r[16] != CompxProtocol.HostChecksum(r)) return true;  // ignored by the firmware
        int addr = (r[3] << 8) | r[4], len = r[5];
        _replies.Enqueue(Frame(0x0A, 0, new byte[] { 0x40 }));  // unsolicited "battery changed"
        switch (r[1])
        {
            case CompxProtocol.ReadFlash:
                _replies.Enqueue(Frame(0x08, addr, Flash.AsSpan(addr, len).ToArray()));
                break;
            case CompxProtocol.WriteFlash:
                Writes++;
                r.AsSpan(6, len).CopyTo(Flash.AsSpan(addr));
                _replies.Enqueue(Frame(0x07, addr, Array.Empty<byte>()));
                break;
            case CompxProtocol.ReloadConfig:
                Reloads++;
                break;
            case CompxProtocol.GetCidMid:
                _replies.Enqueue(Frame(0x10, 0, new byte[] { (byte)Cid, (byte)Mid }));
                break;
            case CompxProtocol.GetFarDistance:
                _replies.Enqueue(Frame(0x17, 0, new byte[] { (byte)FarMode }));
                break;
            case CompxProtocol.SetFarDistance:
                FarMode = r[6];
                _replies.Enqueue(Frame(0x16, 0, Array.Empty<byte>()));
                break;
        }
        return true;
    }

    private static byte[] Frame(byte cmd, int addr, byte[] data)
    {
        var f = new byte[17];
        f[0] = 0x08; f[1] = cmd; f[3] = (byte)(addr >> 8); f[4] = (byte)addr; f[5] = (byte)data.Length;
        data.CopyTo(f, 6);
        f[16] = CompxProtocol.HostChecksum(f);
        return f;
    }

    public byte[]? Read(int timeoutMs) => _replies.Count > 0 ? _replies.Dequeue() : null;
    public void Flush() => _replies.Clear();
    public void Dispose() { }
}
