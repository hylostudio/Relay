using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Relay.Manager.Shell;

/// <summary>
/// The notification-area icon, talking to Shell_NotifyIcon directly (no WinForms): click, context
/// menu, double click, and re-adding itself when Explorer restarts. Also owns the hidden window the
/// Fluent context menu needs to close properly when you click elsewhere.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 21; // WM_APP + 21
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_SHOWTIP = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const int WM_CONTEXTMENU = 0x007B, WM_LBUTTONDBLCLK = 0x0203, NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401;
    private const int SM_CXSMICON = 49;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern IntPtr CreateIconFromResourceEx(IntPtr bits, uint size, bool icon, uint version, int cx, int cy, uint flags);

    private readonly HwndSource _host;
    private readonly uint _taskbarCreated;
    private IntPtr _icon;
    private string _tip = "Relay";
    private bool _added;
    private DateTime _ignoreSelectUntil;

    /// <summary>Single click (or Enter on the icon).</summary>
    public event EventHandler? Click;
    /// <summary>Right click or the context-menu key.</summary>
    public event EventHandler? ContextMenu;
    public event EventHandler? DoubleClick;

    public TrayIcon()
    {
        var p = new HwndSourceParameters("RelayTrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = 0x00000080,          // WS_EX_TOOLWINDOW
        };
        _host = new HwndSource(p);
        _host.AddHook(WndProc);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _icon = LoadAppIcon();
        Add();
    }

    /// <summary>The hidden window to bring to the foreground before opening a menu from the tray.</summary>
    public IntPtr Handle => _host.Handle;

    public string ToolTip
    {
        get => _tip;
        set
        {
            string v = string.IsNullOrWhiteSpace(value) ? "Relay" : value;
            if (v.Length > 127) v = v[..124] + "...";
            if (v == _tip) return;
            _tip = v;
            if (_added) Call(NIM_MODIFY, NIF_TIP | NIF_SHOWTIP);
        }
    }

    public void ActivateHost() => SetForegroundWindow(_host.Handle);

    private void Add()
    {
        _added = Call(NIM_ADD, NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        if (!_added) return;
        var data = Data(0);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    private NOTIFYICONDATAW Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _host.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private bool Call(uint message, uint flags)
    {
        var data = Data(flags);
        return Shell_NotifyIconW(message, ref data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            int evt = (int)((long)lParam & 0xFFFF);
            switch (evt)
            {
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    if (DateTime.UtcNow >= _ignoreSelectUntil) Click?.Invoke(this, EventArgs.Empty);
                    break;
                case WM_CONTEXTMENU:
                    ContextMenu?.Invoke(this, EventArgs.Empty);
                    break;
                case WM_LBUTTONDBLCLK:
                    // The second click of a double click also reports NIN_SELECT; ignore it.
                    _ignoreSelectUntil = DateTime.UtcNow.AddMilliseconds(600);
                    DoubleClick?.Invoke(this, EventArgs.Empty);
                    break;
            }
            handled = true;
        }
        else if (_taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            // Explorer restarted: the old icon is gone, add it again.
            _added = false;
            Add();
        }
        return IntPtr.Zero;
    }

    private static IntPtr LoadAppIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (info == null) return IntPtr.Zero;
            using var stream = info.Stream;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            int size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem());
            return IconFromIco(buffer.ToArray(), size <= 0 ? 16 : size);
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>Picks the best image from an .ico file (smallest one at least <paramref name="size"/> wide) as an HICON.</summary>
    internal static IntPtr IconFromIco(byte[] ico, int size)
    {
        if (ico.Length < 6 || BitConverter.ToUInt16(ico, 2) != 1) return IntPtr.Zero;
        int count = BitConverter.ToUInt16(ico, 4);
        int best = -1, bestWidth = 0;
        for (int i = 0; i < count; i++)
        {
            int o = 6 + i * 16;
            if (o + 16 > ico.Length) break;
            int w = ico[o] == 0 ? 256 : ico[o];
            bool take = best < 0 || (bestWidth < size ? w > bestWidth : w >= size && w < bestWidth);
            if (take) { best = i; bestWidth = w; }
        }
        if (best < 0) return IntPtr.Zero;
        int entry = 6 + best * 16;
        int bytes = BitConverter.ToInt32(ico, entry + 8);
        int offset = BitConverter.ToInt32(ico, entry + 12);
        if (bytes <= 0 || offset < 0 || (long)offset + bytes > ico.Length) return IntPtr.Zero;
        var pin = GCHandle.Alloc(ico, GCHandleType.Pinned);
        try
        {
            return CreateIconFromResourceEx(pin.AddrOfPinnedObject() + offset, (uint)bytes, true, 0x00030000, size, size, 0);
        }
        finally
        {
            pin.Free();
        }
    }

    public void Dispose()
    {
        if (_added) Call(NIM_DELETE, 0);
        _added = false;
        _host.RemoveHook(WndProc);
        _host.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }
}
