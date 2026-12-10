using Relay.Manager.Rgb;
using Relay.Manager.Rgb.EVision;

namespace Relay.Manager.Services;

/// <summary>Lighting operations shared by the Home and Lighting pages.</summary>
public static class LightingActions
{
    public static bool CanWrite(IRgbDevice d) =>
        d.Confidence != ProtocolConfidence.Unverified ||
        AppState.Current.Settings.Lighting.ExperimentalDevices.Contains(d.Id);

    /// <summary>The device's "one colour everywhere" effect.</summary>
    public static RgbMode? StaticMode(IRgbDevice d) =>
        d.Modes.FirstOrDefault(m => m.Name.Equals("Static", StringComparison.OrdinalIgnoreCase) && m.Has(RgbModeFlags.ModeColor))
        ?? d.Modes.FirstOrDefault(m => m.Name.Equals("Direct", StringComparison.OrdinalIgnoreCase))
        ?? d.Modes.FirstOrDefault(m => m.Has(RgbModeFlags.ModeColor));

    public static LightingState CurrentOrDefault(IRgbDevice d)
    {
        var saved = AppState.Current.Settings.Lighting.Saved;
        if (saved.TryGetValue(d.Id, out var s)) return s.ToState();
        return new LightingState
        {
            ModeValue = StaticMode(d)?.Value ?? d.Modes.FirstOrDefault()?.Value ?? 0,
            Brightness = d.Capabilities.BrightnessMax,
            Speed = d.Capabilities.SpeedMax / 2,
        };
    }

    public static void Remember(IRgbDevice d, LightingState state, IReadOnlyDictionary<string, RgbColor>? perKey = null, bool perKeyActive = false)
    {
        var settings = AppState.Current.Settings.Lighting;
        if (!perKeyActive && perKey == null && settings.Saved.TryGetValue(d.Id, out var old))
            perKey = old.PerKeyColors(); // keep the per-key drawing for later even when another effect is active
        settings.Saved[d.Id] = SavedLighting.From(state, perKey, perKeyActive);
        AppState.Current.Save();
    }

    /// <summary>Sets one colour on every writable lighting device.</summary>
    public static async Task<int> QuickColorAllAsync(RgbColor color)
    {
        int ok = 0;
        foreach (var d in RgbService.Instance.Devices.Where(CanWrite).ToList())
        {
            var mode = StaticMode(d);
            if (mode == null) continue;
            var state = CurrentOrDefault(d);
            state.ModeValue = mode.Value;
            state.Color = color;
            state.RandomColor = false;
            if (state.Brightness <= 0) state.Brightness = d.Capabilities.BrightnessMax;
            try
            {
                await RgbService.Instance.RunAsync(d, x => x.Apply(state));
                Remember(d, state);
                ok++;
            }
            catch (Exception ex)
            {
                AppState.Current.Notify(d.Name, ex.Message, isError: true);
            }
        }
        return ok;
    }

    public static string ConfidenceText(IRgbDevice d) => d.Confidence switch
    {
        ProtocolConfidence.Verified => "Verified — the keyboard answered the safe detection probe",
        ProtocolConfidence.External => "Controlled through OpenRGB",
        _ => CanWrite(d) ? "Experimental control enabled" : "Detected — control not verified yet",
    };

    public static bool IsEVision(IRgbDevice d) => d is EVisionKeyboard;
}
