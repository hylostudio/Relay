using Microsoft.Win32.SafeHandles;
using Relay.Manager.Rgb.Hid;
using Relay.Manager.Rgb.Layouts;

namespace Relay.Manager.Rgb.Aula;

public sealed class AulaKeyboard : IRgbDevice
{
    private readonly SafeFileHandle? _handle;
    private readonly AulaWirelessTransport? _wireless;
    public bool Wireless => _wireless != null;
    private int PaletteLength => Wireless ? 490 : 512;
    public HidCollection Collection { get; }
    public string Id => Wireless ? "aula:f75:3554:FA09" : "aula:f75:258A:010C";
    public string Name => Wireless ? "AULA F75 (2.4 GHz, experimental)" : "AULA F75 (wired, experimental)";
    public string Vendor => "AULA";
    public RgbDeviceKind Kind => RgbDeviceKind.Keyboard;
    public string Source => Wireless ? "Native · AULA 2.4 GHz HID" : "Native · AULA wired HID";
    // Shared VID/PID and firmware differences: always require explicit opt-in.
    public ProtocolConfidence Confidence => ProtocolConfidence.Unverified;
    public string Diagnostics => Collection + (Wireless ? " · shared receiver ID; experimental 2.4 GHz table protocol" : " · wired feature protocol") + "; read-back required";
    public KeyboardLayout? Layout => F75Layout;
    public RgbCapabilities Capabilities { get; } = new() { BrightnessMax = 9, SpeedMax = 4, PerKey = true, CanReadState = true, LedSlots = 126, LiveDirect = false };
    private const RgbModeFlags Common = RgbModeFlags.Brightness | RgbModeFlags.Persistent | RgbModeFlags.ModeColor;
    public IReadOnlyList<RgbMode> Modes { get; } = new[] {
        new RgbMode(1,"Static","Steady colour",Common), new RgbMode(2,"Breathing","Pulsing colour",Common|RgbModeFlags.Speed),
        new RgbMode(3,"Spectrum","Multicolour breathing",RgbModeFlags.Brightness|RgbModeFlags.Speed|RgbModeFlags.Persistent),
        new RgbMode(4,"Row ripple","Reactive row",Common|RgbModeFlags.Speed),new RgbMode(5,"Raindrops","Falling lights",Common|RgbModeFlags.Speed),
        new RgbMode(6,"Wave","Moving wave",Common|RgbModeFlags.Speed),new RgbMode(7,"Ripple","Reactive ripple",Common|RgbModeFlags.Speed),
        new RgbMode(8,"Twinkle","Random keys",Common|RgbModeFlags.Speed),new RgbMode(10,"Snake","Moving snake",Common|RgbModeFlags.Speed),
        new RgbMode(11,"Stream","Moving stream",Common|RgbModeFlags.Speed),new RgbMode(12,"Reactive","Pressed keys light up",Common|RgbModeFlags.Speed),
        new RgbMode(13,"Center wave","Center outward",Common|RgbModeFlags.Speed),new RgbMode(15,"Rainbow wheel","Rainbow",RgbModeFlags.Brightness|RgbModeFlags.Speed|RgbModeFlags.Persistent),
        new RgbMode(16,"Waterfall","Rainbow waterfall",RgbModeFlags.Brightness|RgbModeFlags.Speed|RgbModeFlags.Persistent),new RgbMode(17,"Flicker","Fast flicker",Common|RgbModeFlags.Speed),
        new RgbMode(32,"Custom","Individual keys",RgbModeFlags.PerKey|RgbModeFlags.Persistent) };
    private AulaKeyboard(HidCollection c, SafeFileHandle handle) { Collection = c; _handle = handle; }
    private AulaKeyboard(HidCollection c, AulaWirelessTransport wireless) { Collection=c; _wireless=wireless; }
    public static bool IsWirelessCollection(HidCollection c) => c.Vid==0x3554 && c.Pid==0xFA09 && c.Interface==1 && c.UsagePage==0xFF02 && c.Usage==2 && c.InputLength==20 && c.OutputLength==20;
    public static AulaKeyboard? Open(HidCollection c)
    {
        if (IsWirelessCollection(c)) {
            var channel=HidChannel.Open(c); if(channel==null) return null;
            var candidate=new AulaKeyboard(c,new AulaWirelessTransport(channel));
            try { AulaWirelessTransport.Exclusive(()=> { candidate._wireless!.RequireF75(); return candidate.Config(); }); return candidate; }
            catch { candidate.Dispose(); return null; }
        }
        if (c.Vid != 0x258A || c.Pid != 0x010C || c.UsagePage != 0xFF00 || c.FeatureLength != 520) return null;
        // Product IDs are shared; do not even probe an explicitly different product.
        if (!c.Product.Contains("F75",StringComparison.OrdinalIgnoreCase)) return null;
        if (c.Product.Contains("MAX",StringComparison.OrdinalIgnoreCase) || c.Product.Contains("F87",StringComparison.OrdinalIgnoreCase) || c.Product.Contains("F99",StringComparison.OrdinalIgnoreCase)) return null;
        var h = HidNative.CreateFile(c.Path,HidNative.GENERIC_READ|HidNative.GENERIC_WRITE,HidNative.FILE_SHARE_READ|HidNative.FILE_SHARE_WRITE,IntPtr.Zero,HidNative.OPEN_EXISTING,0,IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); return null; }
        var kb = new AulaKeyboard(c,h);
        try { kb.Config(); return kb; } catch { kb.Dispose(); return null; }
    }
    private byte[] Read(byte command, int len)
    {
        if (_wireless != null) return _wireless.Read(command switch { 0x84=>0x44, 0x8A=>0x49, 0x86=>0x42, _=>throw new NotSupportedException() },len);
        var frame = AulaProtocol.Frame(command,len);
        if (!HidNative.HidD_SetFeature(_handle!,frame,frame.Length)) throw new IOException("AULA request failed. Close AULA Hub and reconnect by cable.");
        Thread.Sleep(35);
        var reply = new byte[AulaProtocol.ReportSize]; reply[0] = 6;
        if (!HidNative.HidD_GetFeature(_handle!,reply,reply.Length)) throw new IOException("AULA read failed.");
        return AulaProtocol.Decode(reply,command,len) ?? throw new IOException("Unexpected AULA reply; no changes sent.");
    }
    private byte[] Config() { var b = Read(0x84,128); return (Wireless ? AulaWirelessProtocol.SafeConfig(b) : AulaProtocol.ValidConfig(b)) ? b : throw new IOException("Unknown AULA configuration signature."); }
    private void WriteChecked(byte command, byte read, byte[] data)
    {
        if (_wireless != null) {
            byte wc=command switch { 4=>4, 0x0A=>9, 0x06=>2, _=>throw new NotSupportedException() };
            byte rc=(byte)(wc|0x40);
            var current=_wireless.StableRead(rc,data.Length);
            if(wc==4) {
                if(!AulaWirelessProtocol.SafeConfig(current)) throw new IOException("Invalid current wireless configuration; no write sent.");
                // Only known settings may differ. Never copy a changed unknown byte back into flash.
                var allowed=new HashSet<int>{10,15,18,24,26,27};
                foreach(var effect in AulaProtocol.Effects) { int i=AulaProtocol.EffectOffset(effect); allowed.Add(i); allowed.Add(i+1); }
                if(Enumerable.Range(0,data.Length).Any(i=>!allowed.Contains(i)&&data[i]!=current[i]))
                    throw new IOException("Unknown config bytes changed; no write sent.");
            }
            if(wc==9 && (!current.AsSpan(483).SequenceEqual(data.AsSpan(483)) || Enumerable.Range(0,483).Count(i=>current[i]!=data[i])>3))
                throw new IOException("Unexpected palette changes; no write sent.");
            if(wc==2 && Enumerable.Range(0,126).Where(i=>!Slots.Values.Contains(i)).Any(i=>current[i]!=data[i]||current[i+126]!=data[i+126]||current[i+252]!=data[i+252]))
                throw new IOException("Unmapped LED data changed; no write sent.");
            if(current.SequenceEqual(data)) return;
            _wireless.WriteChecked(wc,rc,data); return;
        }
        var frame = AulaProtocol.Frame(command,data.Length,data);
        if (!HidNative.HidD_SetFeature(_handle!,frame,frame.Length)) throw new IOException("AULA write failed. Stop and reconnect; no retry was sent.");
        Thread.Sleep(500);
        if (!Read(read,data.Length).SequenceEqual(data)) throw new IOException("AULA read-back differs. Stop and inspect the keyboard; no retry was sent.");
    }
    private void WriteConfig(byte[] b) { if (!AulaProtocol.ValidConfig(b)) throw new IOException("Invalid AULA config"); WriteChecked(4,0x84,b); }
    public LightingState? ReadState()
    {
        var b = Config(); int effect=b[10];
        if (effect==32) return new LightingState { ModeValue=32, Brightness=9, Speed=2 };
        if (!AulaProtocol.Effects.Contains(effect)) return null;
        int o=AulaProtocol.EffectOffset(effect), slot=b[o+1]&15; var color=RgbColor.White;
        if (slot<7 && effect<23) { var p=Read(0x8A,PaletteLength); int i=effect*21+slot*3; color=new(p[i],p[i+1],p[i+2]); }
        return new LightingState { ModeValue=effect,Brightness=Math.Clamp((int)b[o],0,9),Speed=Math.Clamp(b[o+1]>>4,0,4),Color=color,RandomColor=slot==7 };
    }
    private byte[] ConfigForWrite() {
        _wireless?.RequireF75();
        var b=Config();
        if(Wireless && !Config().SequenceEqual(b)) throw new IOException("AULA configuration changed during read; no write sent.");
        return b;
    }
    public void Apply(LightingState s)
    {
        var cfg=ConfigForWrite(); int offset=AulaProtocol.EffectOffset(s.ModeValue);
        var mode=Modes.First(m=>m.Value==s.ModeValue); int slot=cfg[offset+1]&15; if(slot>7) slot=6;
        if(mode.Has(RgbModeFlags.ModeColor)) {
            var p=_wireless?.StableRead(0x49,PaletteLength) ?? Read(0x8A,PaletteLength); if(!Wireless && (p[506]!=0x5A||p[507]!=0xA5)) throw new IOException("Unknown palette signature; no write sent.");
            slot=s.RandomColor ? 7 : 6;
            if (!s.RandomColor) {
                // Prefer an existing palette entry instead of rewriting the full palette for standard colors.
                int matched=Enumerable.Range(0,7).FirstOrDefault(n=> { int j=s.ModeValue*21+n*3; return p[j]==s.Color.R && p[j+1]==s.Color.G && p[j+2]==s.Color.B; },-1);
                if(matched>=0) slot=matched;
                else { int i=s.ModeValue*21+6*3; p[i]=s.Color.R;p[i+1]=s.Color.G;p[i+2]=s.Color.B; WriteChecked(0x0A,0x8A,p); }
            }
        }
        WriteConfig(AulaProtocol.EditEffect(cfg,s,slot));
    }
    public void SetPerKey(IReadOnlyDictionary<int,RgbColor> colors,LightingState state,bool persist)
    {
        if(!persist) throw new NotSupportedException("AULA temporary hardware previews are disabled; use the on-screen preview.");
        var cfg=ConfigForWrite(); var table=_wireless?.StableRead(0x42,378) ?? Read(0x86,378);
        var desired=AulaProtocol.Colors(colors);
        // Change only known physical keys; retain matrix padding and unmapped LEDs.
        foreach(int slot in Slots.Values.Distinct()) { table[slot]=desired[slot]; table[slot+126]=desired[slot+126]; table[slot+252]=desired[slot+252]; }
        WriteChecked(0x06,0x86,table); cfg[10]=32; WriteConfig(cfg);
    }
    public Dictionary<string,RgbColor> ReadColors()
    {
        var b=Read(0x86,378);
        return Slots.ToDictionary(k=>k.Key,k=>new RgbColor(b[k.Value],b[k.Value+126],b[k.Value+252]));
    }
    public int[] ReadOptions() { var b=Config(); return new[]{(int)b[18],b[26],b[27],b[24],b[15]}; }
    public void ApplyOptions(int side,int knob,int os,int sleep,bool locked) => WriteConfig(AulaProtocol.EditOptions(ConfigForWrite(),side,knob,os,sleep,locked));
    public void Identify(int ledSlot,RgbColor color) => throw new NotSupportedException("AULA has a fixed matrix; calibration is not needed.");
    public void EndTemporary() { }
    public void Dispose() { _wireless?.Dispose(); _handle?.Dispose(); }
    // Matrix indices from the OEM F75 ANSI matrix, independently documented by aula-f75-hub.
    public static readonly IReadOnlyDictionary<string,int> Slots = BuildSlots();
    private static Dictionary<string,int> BuildSlots()
    {
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        void Row(string codes,int[] slots) { var keys=codes.Split(' '); for(int i=0;i<keys.Length;i++) result[keys[i]]=slots[i]; }
        Row("Esc F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12",new[]{0,12,18,24,30,36,42,48,54,60,66,72,78});
        Row("Grave D1 D2 D3 D4 D5 D6 D7 D8 D9 D0 Minus Equal Backspace Delete",new[]{1,7,13,19,25,31,37,43,49,55,61,67,73,79,85});
        Row("Tab Q W E R T Y U I O P LBracket RBracket Backslash PageUp",new[]{2,8,14,20,26,32,38,44,50,56,62,68,74,80,86});
        Row("CapsLock A S D F G H J K L Semicolon Quote Enter PageDown",new[]{3,9,15,21,27,33,39,45,51,57,63,69,81,87});
        Row("LShift Z X C V B N M Comma Period Slash RShift Up End",new[]{4,10,16,22,28,34,40,46,52,58,64,70,82,88});
        Row("LCtrl LWin LAlt Space RAlt Fn Left Down Right",new[]{5,11,17,35,53,59,77,83,89});
        return result;
    }
    private static KeyboardLayout F75Layout { get; } = new("AULA F75 ANSI",KeyboardLayout.Ansi75.Keys.Where(k=>Slots.ContainsKey(k.Code)).Select(k=>k.Code=="Delete"?k with {Y=1.25,Row=1}:k).ToList());
}
