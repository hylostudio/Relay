using Microsoft.Win32.SafeHandles;

namespace Relay.Manager.Rgb.Hid;

/// <summary>Report-level transport. Abstracted so protocol code can be tested without hardware.</summary>
public interface IReportTransport : IDisposable
{
    int InputLength { get; }
    int OutputLength { get; }
    /// <summary>Sends one output report; <paramref name="report"/>[0] is the report id.</summary>
    bool Write(byte[] report, int timeoutMs = 500);
    /// <summary>Returns one input report (report id first) or null on timeout.</summary>
    byte[]? Read(int timeoutMs);
    /// <summary>Discards input reports that were queued before a request.</summary>
    void Flush();
}

/// <summary>Overlapped read/write access to one HID collection, with timeouts on every call.</summary>
public sealed class HidChannel : IReportTransport
{
    private readonly SafeFileHandle _handle;
    private readonly FileStream _stream;

    private HidChannel(SafeFileHandle handle, int inLen, int outLen)
    {
        _handle = handle;
        _stream = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: true);
        InputLength = inLen;
        OutputLength = outLen;
    }

    public int InputLength { get; }
    public int OutputLength { get; }

    public static HidChannel? Open(HidCollection c)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var h = HidNative.CreateFile(c.Path, HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING,
            HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid)
        {
            h.Dispose();
            return null;
        }
        return new HidChannel(h, c.InputLength, c.OutputLength);
    }

    public bool Write(byte[] report, int timeoutMs = 500)
    {
        if (OutputLength <= 0) return false;
        var buffer = new byte[OutputLength];
        Array.Copy(report, buffer, Math.Min(report.Length, buffer.Length));
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            _stream.WriteAsync(buffer, 0, buffer.Length, cts.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (IOException) { return false; }
    }

    public byte[]? Read(int timeoutMs)
    {
        if (InputLength <= 0) return null;
        var buffer = new byte[InputLength];
        using var cts = new CancellationTokenSource(Math.Max(1, timeoutMs));
        try
        {
            int n = _stream.ReadAsync(buffer, 0, buffer.Length, cts.Token).GetAwaiter().GetResult();
            if (n <= 0) return null;
            if (n < buffer.Length) Array.Resize(ref buffer, n);
            return buffer;
        }
        catch (OperationCanceledException) { return null; }
        catch (IOException) { return null; }
    }

    public void Flush()
    {
        if (OperatingSystem.IsWindows()) HidNative.HidD_FlushQueue(_handle);
    }

    public void Dispose()
    {
        _stream.Dispose();
        _handle.Dispose();
    }
}
