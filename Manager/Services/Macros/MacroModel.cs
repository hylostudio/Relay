namespace Relay.Manager.Services.Macros;

public enum MacroTriggerKind { Hotkey, MouseButton }

/// <summary>Mouse buttons a macro can start from (left and right are never taken).</summary>
public enum MacroMouseButton { Back, Forward, Middle }

[Flags]
public enum MacroModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

public enum MacroRepeat { Once, Times, WhileHeld, Toggle }

public enum MacroStepKind { KeyPress, KeyDown, KeyUp, Text, Delay, MouseClick, MouseDown, MouseUp, Scroll, Launch }

public enum MacroClickButton { Left, Right, Middle, Back, Forward }

public sealed class MacroStep
{
    public MacroStepKind Kind { get; set; }
    /// <summary>Windows virtual-key code (KeyPress / KeyDown / KeyUp).</summary>
    public int Key { get; set; }
    /// <summary>Modifiers held around a KeyPress (Ctrl+C is one step).</summary>
    public MacroModifiers Modifiers { get; set; }
    public string Text { get; set; } = "";
    public int DelayMs { get; set; }
    public MacroClickButton Button { get; set; }
    /// <summary>Scroll notches (positive = up).</summary>
    public int Amount { get; set; }

    public MacroStep Clone() => (MacroStep)MemberwiseClone();

    public string Describe() => Kind switch
    {
        MacroStepKind.KeyPress => "Press " + KeyNames.Combo(Modifiers, Key),
        MacroStepKind.KeyDown => "Hold " + KeyNames.Name(Key),
        MacroStepKind.KeyUp => "Release " + KeyNames.Name(Key),
        MacroStepKind.Text => $"Type “{(Text.Length > 40 ? Text[..40] + "…" : Text)}”",
        MacroStepKind.Delay => $"Wait {DelayMs} ms",
        MacroStepKind.MouseClick => $"Click {Button.ToString().ToLowerInvariant()}",
        MacroStepKind.MouseDown => $"Hold {Button.ToString().ToLowerInvariant()} mouse button",
        MacroStepKind.MouseUp => $"Release {Button.ToString().ToLowerInvariant()} mouse button",
        MacroStepKind.Scroll => Amount >= 0 ? $"Scroll up {Amount}" : $"Scroll down {-Amount}",
        MacroStepKind.Launch => "Open " + Text,
        _ => Kind.ToString(),
    };
}

public sealed class Macro
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New macro";
    public bool Enabled { get; set; } = true;
    public MacroTriggerKind TriggerKind { get; set; } = MacroTriggerKind.Hotkey;
    public int TriggerKey { get; set; }
    public MacroModifiers TriggerModifiers { get; set; }
    public MacroMouseButton TriggerButton { get; set; } = MacroMouseButton.Forward;
    /// <summary>Keep the trigger from reaching the app (the side button no longer goes "forward").</summary>
    public bool BlockTrigger { get; set; } = true;
    public MacroRepeat Repeat { get; set; } = MacroRepeat.Once;
    public int RepeatCount { get; set; } = 2;
    /// <summary>Pause between repetitions.</summary>
    public int RepeatDelayMs { get; set; } = 30;
    public List<MacroStep> Steps { get; set; } = new();

    public bool HasTrigger => TriggerKind == MacroTriggerKind.MouseButton || TriggerKey != 0;

    public string TriggerText => TriggerKind == MacroTriggerKind.MouseButton
        ? TriggerButton switch { MacroMouseButton.Back => "Mouse back button", MacroMouseButton.Forward => "Mouse forward button", _ => "Wheel click" }
            + (TriggerModifiers != MacroModifiers.None ? " + " + KeyNames.Modifiers(TriggerModifiers) : "")
        : TriggerKey == 0 ? "No shortcut yet" : KeyNames.Combo(TriggerModifiers, TriggerKey);

    public string RepeatText => Repeat switch
    {
        MacroRepeat.Times => $"{RepeatCount}×",
        MacroRepeat.WhileHeld => "while held",
        MacroRepeat.Toggle => "on / off",
        _ => "once",
    };

    public Macro Clone()
    {
        var m = (Macro)MemberwiseClone();
        m.Steps = Steps.Select(s => s.Clone()).ToList();
        return m;
    }
}

/// <summary>Readable names for virtual-key codes.</summary>
public static class KeyNames
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x14] = "Caps Lock", [0x1B] = "Esc",
        [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down", [0x23] = "End", [0x24] = "Home", [0x25] = "Left",
        [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete",
        [0x5B] = "Win", [0x5C] = "Win", [0x5D] = "Menu", [0x6A] = "Num *", [0x6B] = "Num +", [0x6D] = "Num -", [0x6E] = "Num .",
        [0x6F] = "Num /", [0x90] = "Num Lock", [0x91] = "Scroll Lock", [0xA0] = "Shift", [0xA1] = "Right Shift", [0xA2] = "Ctrl",
        [0xA3] = "Right Ctrl", [0xA4] = "Alt", [0xA5] = "Right Alt", [0x10] = "Shift", [0x11] = "Ctrl", [0x12] = "Alt",
        [0xAD] = "Mute", [0xAE] = "Volume down", [0xAF] = "Volume up", [0xB0] = "Next track", [0xB1] = "Previous track",
        [0xB2] = "Stop", [0xB3] = "Play / pause", [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".",
        [0xBF] = "/", [0xC0] = "`", [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
    };

    public static string Name(int vk)
    {
        if (Names.TryGetValue(vk, out var n)) return n;
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return "Num " + (vk - 0x60);
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        return $"Key 0x{vk:X2}";
    }

    public static string Modifiers(MacroModifiers m)
    {
        var parts = new List<string>();
        if (m.HasFlag(MacroModifiers.Ctrl)) parts.Add("Ctrl");
        if (m.HasFlag(MacroModifiers.Alt)) parts.Add("Alt");
        if (m.HasFlag(MacroModifiers.Shift)) parts.Add("Shift");
        if (m.HasFlag(MacroModifiers.Win)) parts.Add("Win");
        return string.Join(" + ", parts);
    }

    public static string Combo(MacroModifiers m, int vk) =>
        m == MacroModifiers.None ? Name(vk) : Modifiers(m) + " + " + Name(vk);

    public static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;

    /// <summary>Media keys (and the volume keys) for the "Media key" step.</summary>
    public static IReadOnlyList<(string Name, int Key)> MediaKeys { get; } = new List<(string, int)>
    {
        ("Play / pause", 0xB3), ("Next track", 0xB0), ("Previous track", 0xB1), ("Stop", 0xB2),
        ("Volume up", 0xAF), ("Volume down", 0xAE), ("Mute", 0xAD),
    };
}

/// <summary>Turns recorded key events into macro steps.</summary>
public static class MacroRecording
{
    /// <summary>Pure conversion, covered by tests: auto-repeats are dropped, down+up pairs become key presses.</summary>
    public static List<MacroStep> ToSteps(IReadOnlyList<(int Vk, bool Down, long Ms)> events, bool withDelays)
    {
        // Drop auto-repeats (a held key repeats its "down") and releases of keys pressed before recording.
        var clean = new List<(int Vk, bool Down, long Ms)>();
        var held = new HashSet<int>();
        foreach (var e in events)
        {
            if (e.Down ? held.Add(e.Vk) : held.Remove(e.Vk)) clean.Add(e);
        }
        events = clean;
        var steps = new List<MacroStep>();
        var down = new HashSet<int>();
        long last = events.Count > 0 ? events[0].Ms : 0;
        for (int i = 0; i < events.Count; i++)
        {
            var (vk, isDown, ms) = events[i];
            if (isDown && !down.Add(vk)) continue;     // auto-repeat
            if (!isDown && !down.Remove(vk)) continue; // release of a key pressed before recording started
            long gap = ms - last;
            last = ms;
            if (withDelays && gap >= 15 && steps.Count > 0) steps.Add(new MacroStep { Kind = MacroStepKind.Delay, DelayMs = (int)Math.Min(gap, 60_000) });
            if (isDown && i + 1 < events.Count && events[i + 1].Vk == vk && !events[i + 1].Down && !KeyNames.IsModifier(vk))
            {
                steps.Add(new MacroStep { Kind = MacroStepKind.KeyPress, Key = vk });
                down.Remove(vk);
                last = events[i + 1].Ms;
                i++;
                continue;
            }
            steps.Add(new MacroStep { Kind = isDown ? MacroStepKind.KeyDown : MacroStepKind.KeyUp, Key = vk });
        }
        foreach (int vk in down) steps.Add(new MacroStep { Kind = MacroStepKind.KeyUp, Key = vk });  // still held at the end
        return steps;
    }

}
