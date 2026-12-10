using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Relay.Manager.Models;

namespace Relay.Manager.Services;

public static class Format
{
    public static string Bytes(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (Math.Abs(bytes) >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return i == 0 ? $"{bytes:0} {units[i]}" : bytes >= 100 ? $"{bytes:0} {units[i]}" : $"{bytes:0.0} {units[i]}";
    }
}

public sealed record MemorySnapshot(ulong Total, ulong Available)
{
    public ulong Used => Total > Available ? Total - Available : 0;
    public double Fraction => Total == 0 ? 0 : (double)Used / Total;
    public int Percent => (int)Math.Round(Fraction * 100);
    public string Summary => $"{Format.Bytes(Used)} of {Format.Bytes(Total)} in use ({Percent}%)";
}

public sealed record MemoryCleanResult(long FreedBytes, int Processes, bool Deep, string Note)
{
    public string Summary => FreedBytes > 0
        ? $"Freed {Format.Bytes(FreedBytes)}{(Deep ? " (deep clean)" : "")}"
        : "Memory was already in good shape";
}

/// <summary>
/// RAM clean-up in the style of memory cleaners: trims the working sets of running apps (no admin
/// needed) and, when allowed, purges the standby list through a short-lived elevated helper.
/// Windows refills these pages as apps need them; this only makes free memory available right now.
/// </summary>
public static class MemoryTools
{
    public static MemorySnapshot Read()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        return Native.GlobalMemoryStatusEx(ref m) ? new MemorySnapshot(m.ullTotalPhys, m.ullAvailPhys) : new MemorySnapshot(0, 0);
    }

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Empties the working set of every process this user may touch.</summary>
    public static Task<MemoryCleanResult> TrimAsync() => Task.Run(() =>
    {
        var before = Read();
        int trimmed = 0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id is 0 or 4) continue;
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_QUOTA, false, p.Id);
                if (h == IntPtr.Zero) continue;
                if (Native.EmptyWorkingSet(h)) trimmed++;
                Native.CloseHandle(h);
            }
        }
        Thread.Sleep(400); // let the memory manager move the pages before measuring
        var after = Read();
        long freed = (long)after.Available - (long)before.Available;
        return new MemoryCleanResult(Math.Max(0, freed), trimmed, false, $"{trimmed} apps trimmed");
    });

    /// <summary>Trim, then (if <paramref name="deep"/>) run the elevated standby-list purge. A declined UAC prompt is fine.</summary>
    public static async Task<MemoryCleanResult> CleanAsync(bool deep)
    {
        var before = Read();
        var trim = await TrimAsync();
        if (!deep) return trim;
        bool ran = await RunElevatedPurgeAsync();
        if (!ran) return trim with { Note = trim.Note + " · deep clean skipped (administrator permission not given)" };
        await Task.Delay(300);
        var after = Read();
        long freed = (long)after.Available - (long)before.Available;
        return new MemoryCleanResult(Math.Max(0, freed), trim.Processes, true, trim.Note + " · standby list purged");
    }

    private static async Task<bool> RunElevatedPurgeAsync()
    {
        if (IsElevated) return await Task.Run(PurgeInThisProcess) == 0;
        try
        {
            string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Relay.exe");
            using var p = Process.Start(new ProcessStartInfo(exe, "--memory-purge") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }  // UAC prompt declined
    }

    /// <summary>Runs inside the elevated helper (<c>Relay.exe --memory-purge</c>). Returns 0 on success.</summary>
    public static int PurgeInThisProcess()
    {
        Native.EnablePrivilege("SeProfileSingleProcessPrivilege");
        Native.EnablePrivilege("SeIncreaseQuotaPrivilege");
        int ok = 0;
        foreach (int command in new[] { Native.MemoryEmptyWorkingSets, Native.MemoryFlushModifiedList, Native.MemoryPurgeStandbyList })
        {
            int c = command;
            if (Native.NtSetSystemInformation(Native.SystemMemoryListInformation, ref c, sizeof(int)) == 0) ok++;
        }
        Native.SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0);  // flush the system file cache working set
        return ok > 0 ? 0 : 1;
    }
}

public sealed record TempScan(long Bytes, int Files, long RecycleBytes, long RecycleItems, DateTime At)
{
    public string Summary => $"{Format.Bytes(Bytes)} in {Files:N0} files" + (RecycleItems > 0 ? $" · Recycle Bin {Format.Bytes(RecycleBytes)}" : "");
}

public sealed record TempCleanResult(long FreedBytes, int Deleted, int Skipped, bool RecycleEmptied)
{
    public string Summary => $"Freed {Format.Bytes(FreedBytes)} · {Deleted:N0} files removed" +
                             (Skipped > 0 ? $" · {Skipped:N0} in use or protected" : "") + (RecycleEmptied ? " · Recycle Bin emptied" : "");
}

/// <summary>Removes old files from the temp folders. Files in use or protected are skipped; links are never followed.</summary>
public static class TempTools
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,  // never walk into junctions / symbolic links
        ReturnSpecialDirectories = false,
    };

    public static TempScan? LastScan { get; private set; }

    public static IReadOnlyList<string> Roots(ManagerSettings s)
    {
        var roots = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            string full = Path.GetFullPath(p).TrimEnd('\\');
            // Never treat a drive root or the Windows / profile folders themselves as "temp".
            if (full.Length <= 3 || !Directory.Exists(full)) return;
            if (!full.EndsWith("Temp", StringComparison.OrdinalIgnoreCase) && !full.EndsWith("Tmp", StringComparison.OrdinalIgnoreCase)) return;
            if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase)) roots.Add(full);
        }
        Add(Path.GetTempPath());
        Add(Environment.GetEnvironmentVariable("TEMP"));
        if (s.TempIncludeWindowsTemp) Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));
        return roots;
    }

    private static bool Old(FileInfo f, DateTime cutoff) => f.LastWriteTimeUtc < cutoff && f.CreationTimeUtc < cutoff;

    public static Task<TempScan> ScanAsync(ManagerSettings s, CancellationToken ct = default) => Task.Run(() =>
    {
        DateTime cutoff = s.TempOnlyOld ? DateTime.UtcNow.AddHours(-Math.Clamp(s.TempMinimumAgeHours, 1, 720)) : DateTime.MaxValue;
        long bytes = 0;
        int files = 0;
        foreach (var root in Roots(s))
        {
            foreach (var path in SafeEnumerate(root))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var f = new FileInfo(path);
                    if (!Old(f, cutoff)) continue;
                    bytes += f.Length;
                    files++;
                }
                catch (Exception) { }
            }
        }
        var (rb, ri) = RecycleBin.Query();
        var scan = new TempScan(bytes, files, rb, ri, DateTime.Now);
        LastScan = scan;
        return scan;
    }, ct);

    public static Task<TempCleanResult> CleanAsync(ManagerSettings s, CancellationToken ct = default) => Task.Run(() =>
    {
        DateTime cutoff = s.TempOnlyOld ? DateTime.UtcNow.AddHours(-Math.Clamp(s.TempMinimumAgeHours, 1, 720)) : DateTime.MaxValue;
        long freed = 0;
        int deleted = 0, skipped = 0;
        foreach (var root in Roots(s))
        {
            foreach (var path in SafeEnumerate(root).ToList())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var f = new FileInfo(path);
                    if (!Old(f, cutoff)) continue;
                    long len = f.Length;
                    if (f.IsReadOnly) f.IsReadOnly = false;
                    f.Delete();
                    freed += len;
                    deleted++;
                }
                catch (Exception) { skipped++; }
            }
            // Remove folders that are now empty (deepest first); folders still in use simply stay.
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root, "*", Options).OrderByDescending(d => d.Length).ToList())
                {
                    try
                    {
                        var di = new DirectoryInfo(dir);
                        if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (!di.EnumerateFileSystemInfos().Any() && di.LastWriteTimeUtc < cutoff) di.Delete(false);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }
        bool recycled = false;
        if (s.TempIncludeRecycleBin)
        {
            var (rb, ri) = RecycleBin.Query();
            if (ri > 0 && RecycleBin.Empty()) { freed += rb; recycled = true; }
        }
        LastScan = null;
        return new TempCleanResult(freed, deleted, skipped, recycled);
    }, ct);

    private static IEnumerable<string> SafeEnumerate(string root)
    {
        try { return Directory.EnumerateFiles(root, "*", Options); }
        catch (Exception) { return Array.Empty<string>(); }
    }
}

public static class RecycleBin
{
    public static (long Bytes, long Items) Query()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    public static bool Empty() =>
        Native.SHEmptyRecycleBin(IntPtr.Zero, null, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND) == 0;
}

public sealed record DriveStatus(string Root, string Letter, string Label, long Total, long Free, bool Removable)
{
    public long Used => Total - Free;
    public double Fraction => Total <= 0 ? 0 : (double)Used / Total;
    public int Percent => (int)Math.Round(Fraction * 100);
    public string Title => string.IsNullOrWhiteSpace(Label) ? $"{(Removable ? "Removable disk" : "Local disk")} ({Letter})" : $"{Label} ({Letter})";
    public string Summary => $"{Format.Bytes(Free)} free of {Format.Bytes(Total)}";
}

public static class DriveTools
{
    public static List<DriveStatus> Read()
    {
        var list = new List<DriveStatus>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable) || d.TotalSize <= 0) continue;
                string label = "";
                try { label = d.VolumeLabel; } catch (Exception) { }
                list.Add(new DriveStatus(d.RootDirectory.FullName, d.Name.TrimEnd('\\'), label, d.TotalSize, d.TotalFreeSpace, d.DriveType == DriveType.Removable));
            }
            catch (Exception) { /* drive vanished or not accessible */ }
        }
        return list;
    }
}
