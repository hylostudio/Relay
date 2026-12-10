using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Relay.Manager.Services;

/// <summary>Small Windows fixes and shortcuts for the System page (each logs its outcome).</summary>
public static class QuickFixes
{
    /// <summary>Size and item count of the Recycle Bin on all drives.</summary>
    public static (long Bytes, long Items) RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    /// <summary>Empties the Recycle Bin of all drives (permanent; the caller confirms first).</summary>
    public static bool EmptyRecycleBin()
    {
        // SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND: the page asked already.
        int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
        Log.Info($"Empty Recycle Bin: 0x{hr:X8}");
        return hr == 0 || hr == unchecked((int)0x8000FFFF);  // E_UNEXPECTED: it was already empty
    }

    public static bool FlushDns()
    {
        bool ok = DnsFlushResolverCache();
        Log.Info("Flush DNS cache: " + (ok ? "done" : "failed"));
        return ok;
    }

    /// <summary>Clears the clipboard and Windows' clipboard history (Win+V).</summary>
    public static bool ClearClipboard()
    {
        bool ok = true;
        try { System.Windows.Clipboard.Clear(); }
        catch (Exception ex) { ok = false; Log.Error("Clear clipboard", ex); }
        try { ok &= Windows.ApplicationModel.DataTransfer.Clipboard.ClearHistory(); }
        catch (Exception ex) { Log.Error("Clear clipboard history", ex); }
        return ok;
    }

    /// <summary>Restarts the Windows Audio service (crackling, a missing headset, no sound). Asks for admin rights.</summary>
    public static async Task<bool> RestartAudioAsync()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("powershell.exe",
                "-NoProfile -WindowStyle Hidden -Command \"Restart-Service -Name Audiosrv -Force\"")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p == null) return false;
            await p.WaitForExitAsync();
            Log.Info($"Restart Windows Audio: exit {p.ExitCode}");
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("Restart Windows Audio: cancelled at the admin prompt");
            return false;
        }
    }

    public static void Lock() => LockWorkStation();

    public static void Sleep() => SetSuspendState(false, false, false);

    public static void OpenSettings(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open " + uri, ex); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
    [DllImport("dnsapi.dll")] private static extern bool DnsFlushResolverCache();
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvent);
}
