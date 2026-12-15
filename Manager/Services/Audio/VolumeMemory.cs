using System.Windows.Threading;

namespace Relay.Manager.Services.Audio;

internal static class VolumeMemory
{
    private static readonly DispatcherTimer Poll = new() { Interval = TimeSpan.FromSeconds(4) };
    private static readonly DispatcherTimer Save = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private static HashSet<(string, int)> _seen = new();

    static VolumeMemory()
    {
        Poll.Tick += (_, _) => Restore();
        Save.Tick += (_, _) => Flush();
    }

    public static void SetEnabled(bool enabled)
    {
        AppState.Current.Settings.RememberVolumes = enabled;
        Configure(enabled);
        AppState.Current.Save();
    }

    public static void Configure(bool enabled)
    {
        Poll.Stop();
        _seen.Clear();
        if (!enabled) return;
        Restore();
        Poll.Start();
    }

    public static void Remember(AppVolume app)
    {
        var settings = AppState.Current.Settings;
        if (!settings.RememberVolumes || app.ExePath == null) return;
        settings.AppVolumes[app.Key] = app.Volume;
        Save.Stop();
        Save.Start();
    }

    // Only restore when a process first appears. Leave subsequent Windows volume edits alone.
    private static void Restore()
    {
        var levels = AppState.Current.Settings.AppVolumes;
        if (levels.Count == 0) return;
        try
        {
            var current = new HashSet<(string, int)>();
            foreach (var app in CoreAudio.Read().Apps)
            {
                var id = (app.Key, app.ProcessId);
                current.Add(id);
                if (!_seen.Contains(id) && levels.TryGetValue(app.Key, out float value))
                    app.Volume = value;
            }
            _seen = current;
        }
        catch (Exception ex) { Log.Error("Restore app volumes", ex); }
    }

    private static void Flush()
    {
        if (!Save.IsEnabled) return;
        Save.Stop();
        AppState.Current.Save();
    }

    public static void Stop() { Poll.Stop(); Flush(); }
}
