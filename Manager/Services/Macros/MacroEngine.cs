using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Relay.Manager.Services.Macros;

/// <summary>
/// Runs Relay macros: watches the keyboard and the mouse's extra buttons with low-level hooks on a
/// thread of their own (so a busy window never makes typing lag), and plays macros on worker threads.
/// Input that a macro (or any other program) synthesises never starts a macro. The hooks are only
/// installed while at least one macro is enabled, or while recording.
/// </summary>
public sealed class MacroEngine : IDisposable
{
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const int WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C;
    private const uint LLKHF_INJECTED = 0x10, LLMHF_INJECTED = 0x1, WM_QUIT = 0x12;

    private readonly HookProc _keyboardProc, _mouseProc;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();
    private readonly HashSet<int> _triggerKeysDown = new();
    private readonly HashSet<MacroMouseButton> _triggerButtonsDown = new();
    private volatile Macro[] _macros = Array.Empty<Macro>();
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _keyboardHook, _mouseHook;
    private volatile bool _recording;
    private readonly List<(int Vk, bool Down, long Ms)> _recorded = new();
    private readonly Stopwatch _recordClock = new();

    public static MacroEngine Instance { get; } = new();

    private MacroEngine()
    {
        _keyboardProc = KeyboardHook;
        _mouseProc = MouseHook;
    }

    /// <summary>Raised (on a worker thread) when a macro starts or stops.</summary>
    public event EventHandler? RunningChanged;

    public bool IsRunning(Guid id) => _running.ContainsKey(id);
    public int RunningCount => _running.Count;

    /// <summary>Takes the current macro list (call after every edit).</summary>
    public void Load(IEnumerable<Macro> macros, bool enabled)
    {
        _macros = enabled ? macros.Where(m => m.Enabled && m.HasTrigger && m.Steps.Count > 0).Select(m => m.Clone()).ToArray() : Array.Empty<Macro>();
        foreach (var id in _running.Keys.Where(id => _macros.All(m => m.Id != id)).ToList()) Stop(id);
        UpdateHooks();
    }

    private void UpdateHooks()
    {
        bool want = _macros.Length > 0 || _recording;
        if (want && _thread == null)
        {
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() => HookThread(ready)) { IsBackground = true, Name = "Relay input hooks", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            ready.Wait(2000);
        }
        else if (!want && _thread != null)
        {
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
            _thread = null;
        }
    }

    private void HookThread(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        IntPtr module = GetModuleHandle(null);
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero) Log.Info($"Macro hooks: keyboard {_keyboardHook != IntPtr.Zero}, mouse {_mouseHook != IntPtr.Zero}");
        ready.Set();
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        _keyboardHook = _mouseHook = IntPtr.Zero;
    }

    // ---- hooks (must return quickly: Windows drops slow low-level hooks) --------------------

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0) return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        if ((k.flags & LLKHF_INJECTED) != 0) return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        int msg = (int)wParam;
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN, up = msg is WM_KEYUP or WM_SYSKEYUP;
        int vk = (int)k.vkCode;

        if (_recording)
        {
            lock (_recorded) _recorded.Add((vk, down, _recordClock.ElapsedMilliseconds));
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (down)
        {
            var held = InputSimulator.HeldModifiers();
            var macro = _macros.FirstOrDefault(m => m.TriggerKind == MacroTriggerKind.Hotkey && m.TriggerKey == vk && Strip(held, vk) == m.TriggerModifiers);
            if (macro != null)
            {
                bool repeat = !_triggerKeysDown.Add(vk);   // auto-repeat while held: start only once
                if (!repeat) Trigger(macro, pressed: true);
                if (macro.BlockTrigger) return 1;
            }
        }
        else if (up && _triggerKeysDown.Remove(vk))
        {
            var macro = _macros.FirstOrDefault(m => m.TriggerKind == MacroTriggerKind.Hotkey && m.TriggerKey == vk);
            if (macro != null)
            {
                Trigger(macro, pressed: false);
                if (macro.BlockTrigger) return 1;
            }
        }
        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    /// <summary>The trigger key itself being a modifier (Ctrl as a trigger) does not count as "held".</summary>
    private static MacroModifiers Strip(MacroModifiers held, int vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => held & ~MacroModifiers.Ctrl,
        0x12 or 0xA4 or 0xA5 => held & ~MacroModifiers.Alt,
        0x10 or 0xA0 or 0xA1 => held & ~MacroModifiers.Shift,
        0x5B or 0x5C => held & ~MacroModifiers.Win,
        _ => held,
    };

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || _recording) return CallNextHookEx(_mouseHook, code, wParam, lParam);
        int msg = (int)wParam;
        if (msg is not (WM_XBUTTONDOWN or WM_XBUTTONUP or WM_MBUTTONDOWN or WM_MBUTTONUP)) return CallNextHookEx(_mouseHook, code, wParam, lParam);
        var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
        if ((m.flags & LLMHF_INJECTED) != 0) return CallNextHookEx(_mouseHook, code, wParam, lParam);
        MacroMouseButton button = msg is WM_MBUTTONDOWN or WM_MBUTTONUP ? MacroMouseButton.Middle
            : (m.mouseData >> 16) == 1 ? MacroMouseButton.Back : MacroMouseButton.Forward;
        bool down = msg is WM_XBUTTONDOWN or WM_MBUTTONDOWN;

        if (down)
        {
            var held = InputSimulator.HeldModifiers();
            var macro = _macros.FirstOrDefault(x => x.TriggerKind == MacroTriggerKind.MouseButton && x.TriggerButton == button && x.TriggerModifiers == held);
            if (macro == null) return CallNextHookEx(_mouseHook, code, wParam, lParam);
            _triggerButtonsDown.Add(button);
            Trigger(macro, pressed: true);
            return macro.BlockTrigger ? 1 : CallNextHookEx(_mouseHook, code, wParam, lParam);
        }
        if (_triggerButtonsDown.Remove(button))
        {
            var macro = _macros.FirstOrDefault(x => x.TriggerKind == MacroTriggerKind.MouseButton && x.TriggerButton == button);
            if (macro != null)
            {
                Trigger(macro, pressed: false);
                if (macro.BlockTrigger) return 1;
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    // ---- playback -----------------------------------------------------------------------------

    private void Trigger(Macro macro, bool pressed)
    {
        switch (macro.Repeat)
        {
            case MacroRepeat.WhileHeld:
                if (pressed) Start(macro); else Stop(macro.Id);
                break;
            case MacroRepeat.Toggle:
                if (!pressed) break;
                if (IsRunning(macro.Id)) Stop(macro.Id); else Start(macro);
                break;
            default:
                if (pressed && !IsRunning(macro.Id)) Start(macro);
                break;
        }
    }

    /// <summary>Plays a macro now (also used by the Test button).</summary>
    public void Start(Macro macro)
    {
        var cts = new CancellationTokenSource();
        if (!_running.TryAdd(macro.Id, cts)) { cts.Dispose(); return; }
        var copy = macro.Clone();
        RunningChanged?.Invoke(this, EventArgs.Empty);
        Task.Run(() =>
        {
            var pressedKeys = new HashSet<int>();
            var pressedButtons = new HashSet<MacroClickButton>();
            try
            {
                if (copy.TriggerKind == MacroTriggerKind.Hotkey && copy.TriggerModifiers != MacroModifiers.None) InputSimulator.ReleaseHeldModifiers();
                int rounds = copy.Repeat switch { MacroRepeat.Once => 1, MacroRepeat.Times => Math.Clamp(copy.RepeatCount, 1, 1000), _ => int.MaxValue };
                for (int i = 0; i < rounds && !cts.IsCancellationRequested; i++)
                {
                    foreach (var step in copy.Steps)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        Play(step, cts.Token, pressedKeys, pressedButtons);
                    }
                    if (i + 1 < rounds) Wait(Math.Max(copy.Repeat is MacroRepeat.WhileHeld or MacroRepeat.Toggle ? 10 : 0, copy.RepeatDelayMs), cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Error("Macro " + copy.Name, ex); }
            finally
            {
                // Never leave a key or button stuck down.
                foreach (int vk in pressedKeys) InputSimulator.KeyUp(vk);
                foreach (var b in pressedButtons) InputSimulator.MouseButton(b, false);
                if (_running.TryRemove(copy.Id, out var c)) c.Dispose();
                RunningChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private static void Play(MacroStep s, CancellationToken token, HashSet<int> keys, HashSet<MacroClickButton> buttons)
    {
        switch (s.Kind)
        {
            case MacroStepKind.KeyPress:
                InputSimulator.Press(s.Key, s.Modifiers);
                break;
            case MacroStepKind.KeyDown:
                InputSimulator.KeyDown(s.Key);
                keys.Add(s.Key);
                break;
            case MacroStepKind.KeyUp:
                InputSimulator.KeyUp(s.Key);
                keys.Remove(s.Key);
                break;
            case MacroStepKind.Text:
                InputSimulator.Type(s.Text, token);
                break;
            case MacroStepKind.Delay:
                Wait(s.DelayMs, token);
                break;
            case MacroStepKind.MouseClick:
                InputSimulator.MouseButton(s.Button, null);
                break;
            case MacroStepKind.MouseDown:
                InputSimulator.MouseButton(s.Button, true);
                buttons.Add(s.Button);
                break;
            case MacroStepKind.MouseUp:
                InputSimulator.MouseButton(s.Button, false);
                buttons.Remove(s.Button);
                break;
            case MacroStepKind.Scroll:
                InputSimulator.Scroll(s.Amount);
                break;
            case MacroStepKind.Launch:
                if (!string.IsNullOrWhiteSpace(s.Text))
                    Process.Start(new ProcessStartInfo(Environment.ExpandEnvironmentVariables(s.Text.Trim())) { UseShellExecute = true });
                break;
        }
    }

    private static void Wait(int ms, CancellationToken token)
    {
        if (ms <= 0) return;
        token.WaitHandle.WaitOne(Math.Min(ms, 600_000));
        token.ThrowIfCancellationRequested();
    }

    public void Stop(Guid id)
    {
        if (_running.TryGetValue(id, out var cts)) cts.Cancel();
    }

    public void StopAll()
    {
        foreach (var cts in _running.Values) cts.Cancel();
    }

    // ---- recording ------------------------------------------------------------------------------

    public bool Recording => _recording;

    public void StartRecording()
    {
        lock (_recorded) _recorded.Clear();
        _recordClock.Restart();
        _recording = true;
        UpdateHooks();
    }

    /// <summary>Stops recording and turns what was typed into steps (key presses, holds and pauses).</summary>
    public List<MacroStep> StopRecording(bool withDelays)
    {
        _recording = false;
        _recordClock.Stop();
        List<(int Vk, bool Down, long Ms)> events;
        lock (_recorded) events = _recorded.ToList();
        UpdateHooks();
        return MacroRecording.ToSteps(events, withDelays);
    }

    public void Dispose()
    {
        StopAll();
        _macros = Array.Empty<Macro>();
        _recording = false;
        UpdateHooks();
    }
}
