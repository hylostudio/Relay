using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Relay.Manager.Services.Macros;
using Relay.Manager.Shell;
using Relay.Manager.Views;

namespace Relay.Manager.Services;

internal sealed class Shortcuts : IDisposable
{
    internal static readonly (string Name, Action Run)[] Commands =
    [
        ("Quick panel", () => ShellHost.Instance.TogglePanel()),
        ("Volume mixer", () => ShellHost.Instance.ToggleMixer()),
        ("Mute microphone", () => ShellHost.ToggleMute(true)),
        ("Mute headset / output", () => ShellHost.ToggleMute(false)),
        ("Battery panel", () => ShellHost.Instance.ToggleBattery()),
        ("Refresh devices", () => _ = AppState.Current.RefreshNowAsync()),
        ("Open Relay", () => ShellHost.Instance.ShowManager(typeof(HomePage)))
    ];

    private const int BaseId = 0x2100;
    private readonly HwndSource _source;
    private readonly HashSet<int> _registered = new();
    public static Shortcuts? Current { get; private set; }

    public Shortcuts()
    {
        Current = this;
        _source = new HwndSource(new HwndSourceParameters("Relay shortcuts") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0 });
        _source.AddHook(Receive);
        for (int i = 0; i < Commands.Length; i++)
        {
            string key = Commands[i].Name;
            if (AppState.Current.Settings.Shortcuts.TryGetValue(key, out string? text) && !TrySet(i, text))
                Log.Info("Shortcut unavailable: " + key);
        }
    }

    private IntPtr Receive(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (message != 0x0312) return IntPtr.Zero;
        int index = (int)wp - BaseId;
        if (_registered.Contains(index))
        {
            handled = true;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Commands[index].Run);
        }
        return IntPtr.Zero;
    }

    public bool Active(int index) => _registered.Contains(index);

    public bool TrySet(int index, string text)
    {
        var settings = AppState.Current.Settings;
        string previous = settings.Shortcuts.GetValueOrDefault(Commands[index].Name, "");
        if (_registered.Remove(index)) UnregisterHotKey(_source.Handle, BaseId + index);
        if (text.Length == 0) return true;
        if (Register(index, text)) return true;
        if (previous.Length > 0) Register(index, previous);
        return false;
    }

    private bool Register(int index, string text)
    {
        try
        {
            if (new KeyGestureConverter().ConvertFromInvariantString(text) is not KeyGesture gesture ||
                gesture.Modifiers == ModifierKeys.None || gesture.Key is Key.None or Key.F12) return false;
            int vk = KeyInterop.VirtualKeyFromKey(gesture.Key);
            var settings = AppState.Current.Settings;
            var mods = (MacroModifiers)0;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) mods |= MacroModifiers.Ctrl;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= MacroModifiers.Alt;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= MacroModifiers.Win;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= MacroModifiers.Shift;
            if (settings.MacrosEnabled && settings.Macros.Any(m => m.Enabled && m.TriggerKind == MacroTriggerKind.Hotkey &&
                m.TriggerKey == vk && m.TriggerModifiers == mods)) return false;
            if (!RegisterHotKey(_source.Handle, BaseId + index, (uint)gesture.Modifiers | 0x4000, (uint)vk)) return false;
            _registered.Add(index);
            return true;
        }
        catch (Exception ex) { Log.Error("Shortcut", ex); return false; }
    }

    public void Dispose()
    {
        foreach (int i in _registered) UnregisterHotKey(_source.Handle, BaseId + i);
        _source.Dispose();
        Current = null;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
