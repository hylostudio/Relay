using Relay.Manager.Rgb.Hid;
using Relay.Manager.Rgb.Layouts;

namespace Relay.Manager.Rgb.EVision;

/// <summary>A keyboard model built on the eVision controller family.</summary>
public sealed record EVisionModel(ushort Vid, ushort Pid, string Name, string Vendor, KeyboardLayout Layout, bool OpenRgbListed);

public static class EVisionModels
{
    public const ushort EVisionVid = 0x320F;
    public const ushort SonixVid = 0x0C45;
    public const ushort SpcGearVid = 0x3299;
    public const ushort VendorUsagePage = 0xFF1C;
    public const ushort RgbUsage = 0x0092;

    public static readonly ushort[] Vendors = { EVisionVid, SonixVid, SpcGearVid };

    /// <summary>Known products. Unknown PIDs on the same vendor usage page are still offered as "eVision-compatible".</summary>
    public static IReadOnlyList<EVisionModel> Known { get; } = new List<EVisionModel>
    {
        new(EVisionVid, 0x5123, "SKY81 keyboard", "MageGee", KeyboardLayout.Ansi75, false),
        new(EVisionVid, 0x5000, "eVision keyboard 320F:5000", "eVision", KeyboardLayout.Ansi104, true),
        new(EVisionVid, 0x502A, "eVision keyboard 320F:502A", "eVision", KeyboardLayout.Ansi104, true),
        new(EVisionVid, 0x505B, "eVision keyboard 320F:505B", "eVision", KeyboardLayout.Ansi104, true),
        new(EVisionVid, 0x5064, "eVision keyboard 320F:5064", "eVision", KeyboardLayout.Ansi104, true),
        new(EVisionVid, 0x5078, "eVision keyboard 320F:5078", "eVision", KeyboardLayout.Ansi104, true),
        new(EVisionVid, 0x5084, "eVision keyboard 320F:5084", "eVision", KeyboardLayout.Ansi104, true),
        new(EVisionVid, 0x5041, "BYGG CSB/ICL01", "eVision", KeyboardLayout.Ansi104, true),
        new(SpcGearVid, 0x0012, "Endorfy Omnis", "Endorfy", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x5004, "eVision keyboard 0C45:5004", "eVision", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x5104, "eVision keyboard 0C45:5104", "eVision", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x5204, "eVision keyboard 0C45:5204", "eVision", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x652F, "eVision keyboard 0C45:652F", "eVision", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x7672, "eVision keyboard 0C45:7672", "eVision", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x7698, "eVision keyboard 0C45:7698", "eVision", KeyboardLayout.Ansi104, true),
        new(SonixVid, 0x8520, "eVision keyboard 0C45:8520", "eVision", KeyboardLayout.Ansi104, true),
    };

    public static EVisionModel? Find(ushort vid, ushort pid) => Known.FirstOrDefault(m => m.Vid == vid && m.Pid == pid);

    /// <summary>
    /// Picks the lighting endpoint among a device's HID collections: the vendor page FF1C collection
    /// that can carry 64-byte reports both ways, preferring usage 0x92 and USB interface 1.
    /// Every candidate is reported so the diagnostics can explain the choice.
    /// </summary>
    public static IEnumerable<IGrouping<string, HidCollection>> Candidates(IEnumerable<HidCollection> all) =>
        all.Where(c => Vendors.Contains(c.Vid) && c.UsagePage == VendorUsagePage &&
                       c.OutputLength >= EVisionProtocol.FrameLength && c.InputLength >= EVisionProtocol.FrameLength)
           .GroupBy(c => c.Identity);

    public static HidCollection Best(IEnumerable<HidCollection> group) =>
        group.OrderByDescending(c => c.Usage == RgbUsage)
             .ThenByDescending(c => c.Interface == 1)
             .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
             .First();
}
