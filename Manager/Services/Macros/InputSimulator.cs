using System.Runtime.InteropServices;

namespace Relay.Manager.Services.Macros;

/// <summary>Synthesises keyboard and mouse input with SendInput. Everything it sends carries <see cref="Signature"/>.</summary>
public static class InputSimulator
{
    /// <summary>dwExtraInfo of our own input, so the macro hooks never react to what a macro types.</summary>
    public static readonly IntPtr Signature = new(0x50455249);

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4, KEYEVENTF_SCANCODE = 0x8;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10,
                       MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40, MOUSEEVENTF_XDOWN = 0x80, MOUSEEVENTF_XUP = 0x100,
                       MOUSEEVENTF_WHEEL = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private static bool Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;

    /// <summary>Keys that live on the extended (E0) scan-code page.</summary>
    private static bool IsExtended(int vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2C or 0x2D or 0x2E
        or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5;

    private static INPUT Key(int vk, bool up)
    {
        uint scan = MapVirtualKey((uint)vk, 0);   // MAPVK_VK_TO_VSC
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        if (IsExtended(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        // Games read scan codes; keys without one (media keys) go by virtual-key code only.
        if (scan != 0 && vk is not (>= 0xA6 and <= 0xB7)) flags |= KEYEVENTF_SCANCODE;
        return new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)scan, dwFlags = flags, dwExtraInfo = Signature } } };
    }

    public static void KeyDown(int vk) => Send(Key(vk, false));
    public static void KeyUp(int vk) => Send(Key(vk, true));

    public static void Press(int vk, MacroModifiers mods)
    {
        var list = new List<INPUT>();
        var held = ModifierKeys(mods);
        foreach (int m in held) list.Add(Key(m, false));
        list.Add(Key(vk, false));
        list.Add(Key(vk, true));
        foreach (int m in held.AsEnumerable().Reverse()) list.Add(Key(m, true));
        Send(list.ToArray());
    }

    public static int[] ModifierKeys(MacroModifiers m)
    {
        var keys = new List<int>();
        if (m.HasFlag(MacroModifiers.Ctrl)) keys.Add(0xA2);
        if (m.HasFlag(MacroModifiers.Alt)) keys.Add(0xA4);
        if (m.HasFlag(MacroModifiers.Shift)) keys.Add(0xA0);
        if (m.HasFlag(MacroModifiers.Win)) keys.Add(0x5B);
        return keys.ToArray();
    }

    /// <summary>Types text as Unicode characters, independent of the keyboard layout.</summary>
    public static void Type(string text, CancellationToken token)
    {
        foreach (char ch in text.Replace("\r\n", "\n"))
        {
            token.ThrowIfCancellationRequested();
            if (ch == '\n') { Press(0x0D, MacroModifiers.None); continue; }
            if (ch == '\t') { Press(0x09, MacroModifiers.None); continue; }
            Send(Unicode(ch, false), Unicode(ch, true));
            Thread.Sleep(2);
        }
    }

    private static INPUT Unicode(char ch, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0), dwExtraInfo = Signature } },
    };

    private static INPUT Mouse(uint flags, uint data = 0) =>
        new() { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = Signature } } };

    public static void MouseButton(MacroClickButton b, bool? down)
    {
        (uint dn, uint upf, uint data) = b switch
        {
            MacroClickButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 0u),
            MacroClickButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 0u),
            MacroClickButton.Back => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, 1u),
            MacroClickButton.Forward => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, 2u),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0u),
        };
        if (down == true) Send(Mouse(dn, data));
        else if (down == false) Send(Mouse(upf, data));
        else Send(Mouse(dn, data), Mouse(upf, data));
    }

    public static void Scroll(int notches) => Send(Mouse(MOUSEEVENTF_WHEEL, unchecked((uint)(notches * 120))));

    /// <summary>The modifiers physically held right now.</summary>
    public static MacroModifiers HeldModifiers()
    {
        var m = MacroModifiers.None;
        if (Down(0x11)) m |= MacroModifiers.Ctrl;
        if (Down(0x12)) m |= MacroModifiers.Alt;
        if (Down(0x10)) m |= MacroModifiers.Shift;
        if (Down(0x5B) || Down(0x5C)) m |= MacroModifiers.Win;
        return m;
    }

    public static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Lets go of modifiers the user still holds from the trigger (Ctrl+Alt+F1), so the macro's own keys
    /// are not combined with them. A dummy key first keeps a lone Alt release from opening a menu bar.
    /// </summary>
    public static void ReleaseHeldModifiers()
    {
        var list = new List<INPUT>();
        if (Down(0x12)) { list.Add(Key(0xFF, false)); list.Add(Key(0xFF, true)); }
        foreach (int vk in new[] { 0xA2, 0xA3, 0xA4, 0xA5, 0xA0, 0xA1, 0x5B, 0x5C })
            if (Down(vk)) list.Add(Key(vk, true));
        if (list.Count > 0) Send(list.ToArray());
    }
}
