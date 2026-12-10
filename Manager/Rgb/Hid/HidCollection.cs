using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Relay.Manager.Rgb.Hid;

/// <summary>One HID top-level collection (one Windows device interface path).</summary>
public sealed record HidCollection(
    string Path, ushort Vid, ushort Pid, ushort Version, int Interface,
    ushort UsagePage, ushort Usage, int InputLength, int OutputLength, int FeatureLength,
    string Product, string Manufacturer)
{
    public string Identity => $"{Vid:X4}:{Pid:X4}";

    public override string ToString() =>
        $"{Identity} rev {Version:X4} · interface {Interface} · usage {UsagePage:X4}/{Usage:X4} · " +
        $"IN {InputLength} / OUT {OutputLength} / FEATURE {FeatureLength}";

    /// <summary>
    /// Lists HID collections whose vendor id is in <paramref name="vendorFilter"/> (all when null).
    /// Opening a collection with zero access rights is enough for attributes and capabilities and
    /// works even for keyboards and mice that Windows holds exclusively.
    /// </summary>
    public static List<HidCollection> Enumerate(IReadOnlyCollection<ushort>? vendorFilter = null, bool readStrings = true)
    {
        var result = new List<HidCollection>();
        if (!OperatingSystem.IsWindows()) return result;
        HidNative.HidD_GetHidGuid(out Guid hidGuid);
        IntPtr set = HidNative.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
            HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
        try
        {
            var ifData = new HidNative.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>() };
            for (int i = 0; HidNative.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref ifData); i++)
            {
                string? path = InterfacePath(set, ref ifData);
                if (path == null) continue;
                var c = Describe(path, vendorFilter, readStrings);
                if (c != null) result.Add(c);
            }
        }
        finally
        {
            HidNative.SetupDiDestroyDeviceInfoList(set);
        }
        return result;
    }

    private static string? InterfacePath(IntPtr set, ref HidNative.SP_DEVICE_INTERFACE_DATA ifData)
    {
        HidNative.SetupDiGetDeviceInterfaceDetail(set, ref ifData, IntPtr.Zero, 0, out int required, IntPtr.Zero);
        if (required <= 0) return null;
        IntPtr buffer = Marshal.AllocHGlobal(required);
        try
        {
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
            if (!HidNative.SetupDiGetDeviceInterfaceDetail(set, ref ifData, buffer, required, out _, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static HidCollection? Describe(string path, IReadOnlyCollection<ushort>? vendorFilter, bool readStrings)
    {
        using SafeFileHandle h = HidNative.CreateFile(path, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var attributes = new HidNative.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
        if (!HidNative.HidD_GetAttributes(h, ref attributes)) return null;
        if (vendorFilter != null && !vendorFilter.Contains(attributes.VendorID)) return null;

        var caps = new HidNative.HIDP_CAPS { Reserved = new ushort[17] };
        if (HidNative.HidD_GetPreparsedData(h, out IntPtr pp))
        {
            HidNative.HidP_GetCaps(pp, ref caps);
            HidNative.HidD_FreePreparsedData(pp);
        }

        string product = "", manufacturer = "";
        if (readStrings)
        {
            var buf = new char[128];
            if (HidNative.HidD_GetProductString(h, buf, buf.Length * 2)) product = Clean(buf);
            Array.Clear(buf);
            if (HidNative.HidD_GetManufacturerString(h, buf, buf.Length * 2)) manufacturer = Clean(buf);
        }

        return new HidCollection(path, attributes.VendorID, attributes.ProductID, attributes.VersionNumber,
            InterfaceFromPath(path), caps.UsagePage, caps.Usage, caps.InputReportByteLength,
            caps.OutputReportByteLength, caps.FeatureReportByteLength, product, manufacturer);
    }

    private static string Clean(char[] buffer)
    {
        int n = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, n < 0 ? buffer.Length : n).Trim();
    }

    /// <summary>USB interface number from the "&amp;mi_xx" part of the path, -1 when absent.</summary>
    public static int InterfaceFromPath(string path)
    {
        int i = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        if (i < 0 || i + 6 > path.Length) return -1;
        return int.TryParse(path.AsSpan(i + 4, 2), System.Globalization.NumberStyles.HexNumber, null, out int v) ? v : -1;
    }
}
