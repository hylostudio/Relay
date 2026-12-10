namespace Relay.Manager.Rgb;

public enum KeyboardSupport
{
    /// <summary>Relay drives it itself (effects, colours, per-key, profiles).</summary>
    Native,
    /// <summary>Not built in yet; OpenRGB already drives it, so it works through the OpenRGB bridge.</summary>
    ViaOpenRgb,
    /// <summary>Recognised; only the battery is read (lighting needs the cable / is not supported yet).</summary>
    BatteryOnly,
}

/// <summary>A keyboard family Relay recognises, and how its lighting can be controlled.</summary>
public sealed record KeyboardFamily(string Name, ushort Vid, ushort[] Pids, KeyboardSupport Support, string Hint);

/// <summary>
/// The keyboards Relay knows about. Built-in drivers register here; families that are recognised but
/// not built in yet (AULA, LEOBOG, Redragon on the Sinowealth 010C platform) point to OpenRGB, which
/// already drives them, so they can be added as native drivers later without changing the pages.
/// </summary>
public static class KeyboardCatalog
{
    public static IReadOnlyList<KeyboardFamily> Families { get; } = new List<KeyboardFamily>
    {
        new("eVision keyboards", EVision.EVisionModels.EVisionVid, Array.Empty<ushort>(), KeyboardSupport.Native,
            "Effects, colours, brightness, speed, per-key colours and on-board profiles, built in."),
        new("AULA F75 / F99 / F87 Pro (wired)", 0x258A, new ushort[] { 0x010C }, KeyboardSupport.Native,
            "Native experimental F75 wired control (explicit AULA product identity required); other models are not enabled."),
        new("AULA F75 wireless receiver", 0x3554, new ushort[] { 0xFA09 }, KeyboardSupport.Native,
            "Experimental 2.4 GHz control after model and config validation; other models sharing this receiver ID are battery-only."),
    };

    /// <summary>Recognised keyboards that are present but not controlled natively (for a hint on the Lighting page).</summary>
    public static List<KeyboardFamily> PresentButNotNative(IEnumerable<(int Vid, int Pid)> present)
    {
        var set = present.ToHashSet();
        return Families.Where(f => f.Support != KeyboardSupport.Native && f.Pids.Any(p => set.Contains((f.Vid, p)))).ToList();
    }
}
