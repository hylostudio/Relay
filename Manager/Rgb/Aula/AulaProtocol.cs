namespace Relay.Manager.Rgb.Aula;

// Wired F75 transport; protocol facts from aula-f75-hub/docs/protocol.md (wired section).
// Never use these commands on the 2.4 GHz receiver or a different keyboard.
public static class AulaProtocol
{
    public const int ReportSize = 520, ConfigSize = 128, ColorSize = 378, PaletteSize = 512;
    public static byte[] Frame(byte command, int length, byte[]? data = null)
    {
        if (length is < 1 or > 512 || (data != null && data.Length != length)) throw new ArgumentException("Invalid AULA table length");
        var b = new byte[ReportSize];
        b[0] = 6; b[1] = command; b[4] = 1; b[6] = (byte)(length & 255); b[7] = (byte)(length >> 8);
        if (data != null) data.CopyTo(b, 8);
        return b;
    }
    public static byte[]? Decode(byte[] frame, byte command, int length)
    {
        if (frame.Length != ReportSize || length is < 1 or > 512) return null;
        var header = Frame(command, length);
        if (!frame.AsSpan(0, 8).SequenceEqual(header.AsSpan(0, 8))) return null;
        return frame.AsSpan(8, length).ToArray();
    }
    public static bool ValidConfig(byte[] b) => b.Length == ConfigSize && b[126] == 0x5A && b[127] == 0xA5 && b[10] <= 34;
    public static readonly int[] Effects = { 1, 2, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13, 15, 16, 17 };
    public static int EffectOffset(int effect) => Effects.Contains(effect) ? 58 + 2 * (effect - 1) : throw new ArgumentException("Unsupported AULA effect");
    public static byte[] EditEffect(byte[] original, LightingState state, int colorSlot)
    {
        if (!ValidConfig(original) || colorSlot is < 0 or > 7) throw new ArgumentException("Invalid AULA config");
        var b = (byte[])original.Clone();
        int offset = EffectOffset(state.ModeValue);
        b[10] = (byte)state.ModeValue;
        b[offset] = (byte)Math.Clamp(state.Brightness, 0, 9);
        b[offset + 1] = (byte)((Math.Clamp(state.Speed, 0, 4) << 4) | colorSlot);
        return b;
    }
    public static byte[] EditOptions(byte[] original, int side, int knob, int os, int sleep, bool winLock)
    {
        if (!ValidConfig(original) || side is < 0 or > 3 || knob is < 0 or > 1 || os is < 0 or > 2 || sleep is < 2 or > 40)
            throw new ArgumentException("Invalid AULA settings (sleep 1–20 minutes)");
        var b = (byte[])original.Clone(); b[18] = (byte)side; b[26] = (byte)knob; b[27] = (byte)os; b[24] = (byte)sleep; b[15] = winLock ? (byte)1 : (byte)0;
        return b;
    }
    public static byte[] Colors(IReadOnlyDictionary<int, RgbColor> colors)
    {
        var b = new byte[ColorSize];
        foreach (var (i,c) in colors) { if (i < 0 || i >= 126) throw new ArgumentOutOfRangeException(nameof(colors)); b[i] = c.R; b[i+126] = c.G; b[i+252] = c.B; }
        return b;
    }
}
