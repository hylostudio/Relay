namespace Relay.Manager.Rgb;

/// <summary>
/// One controllable lighting device. Implementations do their I/O on the calling (background)
/// thread; <see cref="RgbService"/> serialises access and never calls them on the UI thread.
/// </summary>
public interface IRgbDevice : IDisposable
{
    /// <summary>Stable across restarts (used as the key for saved lighting).</summary>
    string Id { get; }
    string Name { get; }
    string Vendor { get; }
    RgbDeviceKind Kind { get; }
    /// <summary>Short provenance, e.g. "Native · eVision v2" or "OpenRGB SDK".</summary>
    string Source { get; }
    ProtocolConfidence Confidence { get; }
    IReadOnlyList<RgbMode> Modes { get; }
    RgbCapabilities Capabilities { get; }
    /// <summary>Physical layout for per-key editing, when known.</summary>
    Layouts.KeyboardLayout? Layout { get; }
    /// <summary>Human readable diagnostics (identity, report sizes, probe replies).</summary>
    string Diagnostics { get; }

    /// <summary>Reads the current effect from the device; null when the device cannot report it.</summary>
    LightingState? ReadState();
    void Apply(LightingState state);
    /// <summary>Per-key colours indexed by device LED slot. <paramref name="persist"/> stores them on the device.</summary>
    void SetPerKey(IReadOnlyDictionary<int, RgbColor> colors, LightingState state, bool persist);
    /// <summary>Lights exactly one LED slot (temporary) so the user can find which key it is.</summary>
    void Identify(int ledSlot, RgbColor color);
    /// <summary>Leaves temporary direct/identify mode and returns to the stored effect.</summary>
    void EndTemporary();
}
