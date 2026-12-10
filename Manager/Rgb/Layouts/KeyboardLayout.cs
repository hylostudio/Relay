namespace Relay.Manager.Rgb.Layouts;

/// <summary>One physical key. Positions and sizes are in key units (1u = one alphanumeric key).</summary>
public sealed record KeyDef(string Code, string Label, double X, double Y, double W, double H, int Row, int Col);

/// <summary>How the firmware numbers its LED slots when nothing better is known.</summary>
public enum SlotScheme
{
    /// <summary>slot = row * 21 + column (legacy eVision firmware).</summary>
    RowMajor21,
    /// <summary>slot = column * 6 + row (eVision v2 firmware).</summary>
    ColumnMajor6,
}

public sealed class KeyboardLayout
{
    public KeyboardLayout(string name, IReadOnlyList<KeyDef> keys)
    {
        Name = name;
        Keys = keys;
        Width = keys.Max(k => k.X + k.W);
        Height = keys.Max(k => k.Y + k.H);
    }

    public string Name { get; }
    public IReadOnlyList<KeyDef> Keys { get; }
    public double Width { get; }
    public double Height { get; }

    public static int DefaultSlot(KeyDef key, SlotScheme scheme) => scheme switch
    {
        SlotScheme.ColumnMajor6 => key.Col * 6 + key.Row,
        _ => key.Row * 21 + key.Col,
    };

    /// <summary>Key code → LED slot: the user's calibration first, then the scheme's guess.</summary>
    public Dictionary<string, int> SlotMap(SlotScheme scheme, IReadOnlyDictionary<string, int>? calibration)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var k in Keys)
            map[k.Code] = calibration != null && calibration.TryGetValue(k.Code, out int s) ? s : DefaultSlot(k, scheme);
        return map;
    }

    // ---- built-in layouts ------------------------------------------------------------------------

    private sealed class Builder
    {
        private readonly List<KeyDef> _keys = new();
        private int _row;
        private int _col;
        private double _x;
        private double _y;

        public Builder Row(double y)
        {
            if (_keys.Count > 0) _row++;
            _col = 0;
            _x = 0;
            _y = y;
            return this;
        }

        public Builder Gap(double units)
        {
            _x += units;
            return this;
        }

        public Builder Key(string code, string label, double w = 1, double h = 1)
        {
            _keys.Add(new KeyDef(code, label, _x, _y, w, h, _row, _col));
            _x += w;
            _col++;
            return this;
        }

        public Builder At(double x)
        {
            _x = x;
            return this;
        }

        public IReadOnlyList<KeyDef> Build() => _keys;
    }

    /// <summary>
    /// 75% ANSI layout used by the MageGee SKY81 family (function row with Delete, navigation column
    /// on the right, arrow cluster). The LED order is not documented by MageGee; use the calibration
    /// tool on the Lighting page when the default guess lights the wrong key.
    /// </summary>
    public static KeyboardLayout Ansi75 { get; } = new("75% ANSI (SKY81)", new Builder()
        .Row(0).Key("Esc", "Esc").Gap(0.25).Key("F1", "F1").Key("F2", "F2").Key("F3", "F3").Key("F4", "F4").Gap(0.25)
            .Key("F5", "F5").Key("F6", "F6").Key("F7", "F7").Key("F8", "F8").Gap(0.25)
            .Key("F9", "F9").Key("F10", "F10").Key("F11", "F11").Key("F12", "F12").At(15.25).Key("Delete", "Del")
        .Row(1.25).Key("Grave", "`").Key("D1", "1").Key("D2", "2").Key("D3", "3").Key("D4", "4").Key("D5", "5")
            .Key("D6", "6").Key("D7", "7").Key("D8", "8").Key("D9", "9").Key("D0", "0").Key("Minus", "-").Key("Equal", "=")
            .Key("Backspace", "Backspace", 2).At(15.25).Key("Home", "Home")
        .Row(2.25).Key("Tab", "Tab", 1.5).Key("Q", "Q").Key("W", "W").Key("E", "E").Key("R", "R").Key("T", "T")
            .Key("Y", "Y").Key("U", "U").Key("I", "I").Key("O", "O").Key("P", "P").Key("LBracket", "[").Key("RBracket", "]")
            .Key("Backslash", "\\", 1.5).At(15.25).Key("PageUp", "PgUp")
        .Row(3.25).Key("CapsLock", "Caps", 1.75).Key("A", "A").Key("S", "S").Key("D", "D").Key("F", "F").Key("G", "G")
            .Key("H", "H").Key("J", "J").Key("K", "K").Key("L", "L").Key("Semicolon", ";").Key("Quote", "'")
            .Key("Enter", "Enter", 2.25).At(15.25).Key("PageDown", "PgDn")
        .Row(4.25).Key("LShift", "Shift", 2.25).Key("Z", "Z").Key("X", "X").Key("C", "C").Key("V", "V").Key("B", "B")
            .Key("N", "N").Key("M", "M").Key("Comma", ",").Key("Period", ".").Key("Slash", "/")
            .Key("RShift", "Shift", 1.75).At(14.25).Key("Up", "↑").Key("End", "End")
        .Row(5.25).Key("LCtrl", "Ctrl", 1.25).Key("LWin", "Win", 1.25).Key("LAlt", "Alt", 1.25).Key("Space", "", 6.25)
            .Key("RAlt", "Alt").Key("Fn", "Fn").Key("RCtrl", "Ctrl").At(13.25).Key("Left", "←").Key("Down", "↓").Key("Right", "→")
        .Build());

    /// <summary>Full-size ANSI layout for other eVision boards.</summary>
    public static KeyboardLayout Ansi104 { get; } = new("Full-size ANSI", new Builder()
        .Row(0).Key("Esc", "Esc").Gap(1).Key("F1", "F1").Key("F2", "F2").Key("F3", "F3").Key("F4", "F4").Gap(0.5)
            .Key("F5", "F5").Key("F6", "F6").Key("F7", "F7").Key("F8", "F8").Gap(0.5)
            .Key("F9", "F9").Key("F10", "F10").Key("F11", "F11").Key("F12", "F12").Gap(0.25)
            .Key("PrintScreen", "PrtSc").Key("ScrollLock", "ScrLk").Key("Pause", "Pause")
        .Row(1.25).Key("Grave", "`").Key("D1", "1").Key("D2", "2").Key("D3", "3").Key("D4", "4").Key("D5", "5")
            .Key("D6", "6").Key("D7", "7").Key("D8", "8").Key("D9", "9").Key("D0", "0").Key("Minus", "-").Key("Equal", "=")
            .Key("Backspace", "Backspace", 2).Gap(0.25).Key("Insert", "Ins").Key("Home", "Home").Key("PageUp", "PgUp").Gap(0.25)
            .Key("NumLock", "Num").Key("NumDivide", "/").Key("NumMultiply", "*").Key("NumMinus", "-")
        .Row(2.25).Key("Tab", "Tab", 1.5).Key("Q", "Q").Key("W", "W").Key("E", "E").Key("R", "R").Key("T", "T")
            .Key("Y", "Y").Key("U", "U").Key("I", "I").Key("O", "O").Key("P", "P").Key("LBracket", "[").Key("RBracket", "]")
            .Key("Backslash", "\\", 1.5).Gap(0.25).Key("Delete", "Del").Key("End", "End").Key("PageDown", "PgDn").Gap(0.25)
            .Key("Num7", "7").Key("Num8", "8").Key("Num9", "9").Key("NumPlus", "+", 1, 2)
        .Row(3.25).Key("CapsLock", "Caps", 1.75).Key("A", "A").Key("S", "S").Key("D", "D").Key("F", "F").Key("G", "G")
            .Key("H", "H").Key("J", "J").Key("K", "K").Key("L", "L").Key("Semicolon", ";").Key("Quote", "'")
            .Key("Enter", "Enter", 2.25).At(18.5).Key("Num4", "4").Key("Num5", "5").Key("Num6", "6")
        .Row(4.25).Key("LShift", "Shift", 2.25).Key("Z", "Z").Key("X", "X").Key("C", "C").Key("V", "V").Key("B", "B")
            .Key("N", "N").Key("M", "M").Key("Comma", ",").Key("Period", ".").Key("Slash", "/")
            .Key("RShift", "Shift", 2.75).At(16.25).Key("Up", "↑").At(18.5).Key("Num1", "1").Key("Num2", "2").Key("Num3", "3")
            .Key("NumEnter", "Ent", 1, 2)
        .Row(5.25).Key("LCtrl", "Ctrl", 1.25).Key("LWin", "Win", 1.25).Key("LAlt", "Alt", 1.25).Key("Space", "", 6.25)
            .Key("RAlt", "Alt", 1.25).Key("Fn", "Fn", 1.25).Key("Menu", "Menu", 1.25).Key("RCtrl", "Ctrl", 1.25).Gap(0.25)
            .Key("Left", "←").Key("Down", "↓").Key("Right", "→").Gap(0.25).Key("Num0", "0", 2).Key("NumDecimal", ".")
        .Build());
}
