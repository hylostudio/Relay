using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace Relay.Manager.Flyouts;

/// <summary>
/// Low-level keyboard hook for Caps / Num / Scroll Lock flyouts. The callback only looks at the
/// virtual-key code and queues work on the dispatcher, so it returns immediately and never delays
/// typing. It is installed only while lock-key flyouts are turned on.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYUP = 0x0101, WM_SYSKEYUP = 0x0105;
    private delegate IntPtr LowLevelProc(int code, IntPtr wParam, IntPtr lParam);
    private readonly LowLevelProc _proc;     // kept alive for the lifetime of the hook
    private IntPtr _hook;

    public event Action<Key>? LockKeyReleased;

    public KeyboardHook()
    {
        _proc = Callback;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module?.ModuleName), 0);
    }

    public bool Installed => _hook != IntPtr.Zero;

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == WM_KEYUP || wParam == WM_SYSKEYUP))
        {
            int vk = Marshal.ReadInt32(lParam);
            Key? key = vk switch { 0x14 => Key.CapsLock, 0x90 => Key.NumLock, 0x91 => Key.Scroll, _ => null };
            if (key.HasValue) Application.Current?.Dispatcher.BeginInvoke(() => LockKeyReleased?.Invoke(key.Value));
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
