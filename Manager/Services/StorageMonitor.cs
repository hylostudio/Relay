using System.Windows.Threading;
using Relay.Manager.Flyouts;
using Relay.Manager.Models;
using Wpf.Ui.Controls;

namespace Relay.Manager.Services;

/// <summary>
/// Warns with a flyout when a drive passes its capacity threshold (per drive, configurable on the
/// System page). Checks every five minutes; a warning repeats only after the snooze time or after
/// the drive dropped below the threshold and crossed it again.
/// </summary>
public sealed class StorageMonitor
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    private bool _busy;

    public static StorageMonitor Instance { get; } = new();

    public IReadOnlyList<DriveStatus> Drives { get; private set; } = Array.Empty<DriveStatus>();
    public DateTime LastChecked { get; private set; } = DateTime.MinValue;
    public TimeSpan Age => DateTime.UtcNow - LastChecked;
    public event EventHandler? Updated;

    public void Start()
    {
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
        // First check shortly after start-up, out of the way of the window opening.
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        first.Tick += async (_, _) => { first.Stop(); await CheckAsync(); };
        first.Start();
    }

    public static DriveWarning SettingFor(ManagerSettings s, string root)
    {
        if (!s.Drives.TryGetValue(root, out var w))
        {
            w = new DriveWarning { ThresholdPercent = s.StorageThresholdPercent };
            s.Drives[root] = w;
        }
        return w;
    }

    public async Task CheckAsync(bool notify = true)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            Drives = await Task.Run(DriveTools.Read);
            LastChecked = DateTime.UtcNow;
            Updated?.Invoke(this, EventArgs.Empty);
            if (!notify) return;
            var s = AppState.Current.Settings;
            if (!s.StorageWarnings) return;
            bool changed = false;
            foreach (var d in Drives)
            {
                var w = SettingFor(s, d.Root);
                if (!w.Enabled) continue;
                if (d.Percent >= w.ThresholdPercent)
                {
                    bool snoozed = w.LastWarnedUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(Math.Clamp(s.StorageSnoozeHours, 1, 72));
                    if (snoozed) continue;
                    FlyoutService.Instance.Show(SymbolRegular.HardDrive24, $"{d.Title} is almost full",
                        $"{d.Summary} · warning at {w.ThresholdPercent}%", $"{d.Percent}%", d.Fraction, durationMs: 7000);
                    w.LastWarnedUtc = DateTime.UtcNow;
                    changed = true;
                }
                else if (w.LastWarnedUtc != null && d.Percent < w.ThresholdPercent - 2)
                {
                    w.LastWarnedUtc = null;  // dropped below again: warn on the next crossing
                    changed = true;
                }
            }
            if (changed) AppState.Current.Save();
        }
        catch (Exception) { /* a drive disappearing mid-check is not worth a crash */ }
        finally
        {
            _busy = false;
        }
    }
}
