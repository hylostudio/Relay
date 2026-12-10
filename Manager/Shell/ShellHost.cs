using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Relay.Manager.Services;
using Relay.Manager.Services.Audio;
using Relay.Manager.Services.Macros;
using Relay.Manager.Views;
using Wpf.Ui.Controls;
using MenuItem = Wpf.Ui.Controls.MenuItem;

namespace Relay.Manager.Shell;

/// <summary>
/// Everything that lives outside the main window: the tray icon and its Fluent menu, the quick
/// panel, the taskbar music card, and the named events the native monitor uses to reach the app.
/// </summary>
public sealed class ShellHost : IDisposable
{
    public const string ShowEventName = "Local\\RelayManagerShow";
    public const string FlyoutEventName = "Local\\RelayManagerFlyout";
    public const string FlyoutShowEventName = "Local\\RelayManagerFlyoutShow";
    public const string CleanTempEventName = "Local\\RelayManagerCleanTemp";
    public const string CleanMemoryEventName = "Local\\RelayManagerCleanMemory";
    public const string MixerEventName = "Local\\RelayManagerMixer";

    private readonly List<(EventWaitHandle Handle, RegisteredWaitHandle Wait)> _events = new();
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(45) };
    private TrayIcon? _tray;
    private QuickPanel? _panel;
    private BatteryPanel? _battery;
    public const string BatteryEventName = "Local\\RelayManagerBattery";
    public void ToggleBattery() { _panel?.HidePanel(); (_battery ??= new BatteryPanel()).Toggle(); }
    private VolumeFlyout? _mixer;
    private bool _trimmed;

    public static ShellHost Instance { get; } = new();

    public void Start()
    {
        _tray = new TrayIcon();
        _tray.Click += (_, _) => TogglePanel();
        // A double click opens Relay itself (the first click of it may have opened the quick panel).
        _tray.DoubleClick += (_, _) =>
        {
            _panel?.HidePanel();
            ShowManager(null);
        };
        _tray.ContextMenu += (_, _) => ShowTrayMenu();
        AppState.Current.DevicesUpdated += (_, _) => UpdateToolTip();
        UpdateToolTip();

        Listen(ShowEventName, () => { _panel?.HidePanel(); ShowManager(null); });
        Listen(BatteryEventName, ToggleBattery);
        AppState.Current.SnapshotRead += (_, _) => BatteryHistory.Record(AppState.Current.Devices);
        BatteryHistory.Record(AppState.Current.Devices);
        Listen(FlyoutEventName, () => TogglePanel());
        Listen(FlyoutShowEventName, ShowPanel);
        Listen(CleanTempEventName, () => _ = SystemActions.CleanTempAsync());
        Listen(CleanMemoryEventName, () => _ = SystemActions.FreeMemoryAsync());
        Listen(MixerEventName, ToggleMixer);
        StartVolumeWatcher();

        // While Relay only sits in the tray, give its memory back to Windows.
        _idle.Tick += (_, _) => TrimWhenIdle();
        _idle.Start();
    }

    private void Listen(string name, Action action)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        var wait = ThreadPool.RegisterWaitForSingleObject(handle,
            (_, _) => Application.Current?.Dispatcher.BeginInvoke(action), null, Timeout.Infinite, executeOnlyOnce: false);
        _events.Add((handle, wait));
    }

    /// <summary>Wakes an already running Relay (used by a second instance to forward its command).</summary>
    public static bool Signal(string name)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(name);
            return handle.Set();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Opens or closes the quick panel; with <paramref name="anchor"/> it opens above that screen rectangle.</summary>
    public void TogglePanel(Native.RECT? anchor = null)
    {
        _panel ??= new QuickPanel();
        _panel.Toggle(anchor);
        _trimmed = false;
    }

    public void ShowPanel()
    {
        _panel ??= new QuickPanel();
        _panel.ShowPanel();
        _trimmed = false;
    }

    /// <summary>The volume flyout with the app sliders open (the separate mixer window is gone).</summary>
    public void ShowMixer()
    {
        _panel?.HidePanel();
        _mixer ??= new VolumeFlyout();
        PreviewVolumeFlyout();
        _trimmed = false;
    }

    public void ToggleMixer()
    {
        _mixer ??= new VolumeFlyout();
        if (_mixer.IsShown) _mixer.HideFlyout();
        else PreviewVolumeFlyout();
        _trimmed = false;
    }

    // ---- volume flyout ------------------------------------------------------------------------------

    private CoreAudio.Watcher? _volume;
    private float _pendingVolume;
    private bool _pendingMuted;
    private int _volumePosted;

    private void StartVolumeWatcher()
    {
        try
        {
            _volume = new CoreAudio.Watcher();
            _volume.VolumeChanged += (volume, muted, external) =>
            {
                if (!external) return;
                _pendingVolume = volume;
                _pendingMuted = muted;
                // Holding a volume key fires dozens of these; post one update at a time to the UI thread.
                if (Interlocked.Exchange(ref _volumePosted, 1) == 0)
                    Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Input, ShowVolumeOsd);
            };
            _volume.DeviceChanged += () => Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try { _volume?.Reattach(); } catch (Exception ex) { Log.Error("Volume watcher", ex); }
                _mixer?.OnDeviceChanged();
            });
            _volume.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Volume watcher", ex);
        }
    }

    private void ShowVolumeOsd()
    {
        Interlocked.Exchange(ref _volumePosted, 0);
        var s = AppState.Current.Settings;
        bool mixerOpen = _mixer?.IsShown == true;   // an open flyout follows the change even with the setting off
        if (!s.VolumeFlyout && !mixerOpen) return;
        if (!mixerOpen)
        {
            if (s.FlyoutsHideInFullscreen)
            {
                IntPtr taskbar = Native.FindWindow("Shell_TrayWnd", null);
                if (taskbar != IntPtr.Zero && Native.FullscreenOn(taskbar, IntPtr.Zero)) return;
            }
            if (Native.TaskSwitcherActive()) return;
        }
        try
        {
            _mixer ??= new VolumeFlyout();
            _mixer.ShowOsd(_pendingVolume, _pendingMuted);
            _trimmed = false;
        }
        catch (Exception ex)
        {
            Log.Error("Volume flyout", ex);
        }
    }

    /// <summary>Shows the volume flyout with the current volume (the Try it button).</summary>
    public void PreviewVolumeFlyout()
    {
        try
        {
            var (device, _) = CoreAudio.Read(withApps: false);
            if (device == null) { AppState.Current.Notify("Volume", "No playback device"); return; }
            _mixer ??= new VolumeFlyout();
            _mixer.ShowOsd(device.Volume, device.Muted);
        }
        catch (Exception ex)
        {
            Log.Error("Volume flyout preview", ex);
        }
    }

    /// <summary>Settings changed: undo hiding the Windows indicator when that option was switched off.</summary>
    public void ApplyVolumeSettings()
    {
        var s = AppState.Current.Settings;
        if (!s.VolumeFlyout) NativeVolumeOsd.Restore();
    }

    public void ShowManager(Type? page)
    {
        if (Application.Current.MainWindow is not MainWindow window) return;
        window.ShowManager(page);
        _trimmed = false;
    }

    private void UpdateToolTip()
    {
        if (_tray == null) return;
        _tray.ToolTip = "Relay";
    }

    // ---- the Fluent tray menu ----------------------------------------------------------------

    private void ShowTrayMenu()
    {
        _panel?.HidePanel();
        var menu = new ContextMenu { MinWidth = 280 };

        var devices = AppState.Current.Devices.Where(d => d.IsBatteryMonitored && d.Connected).Take(6).ToList();
        foreach (var d in devices)
        {
            string id = d.Id;
            var item = Item(d.Name, Enum.TryParse(d.Icon, out SymbolRegular icon) ? icon : SymbolRegular.Apps24, () =>
            {
                DevicesPage.PendingSelection = id;
                ShowManager(typeof(DevicesPage));
            });
            item.InputGestureText = d.Charging ? $"{d.BatteryText} · charging" : d.Asleep ? $"{d.BatteryText} · asleep" : d.BatteryText;
            menu.Items.Add(item);
        }
        if (devices.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No wireless devices reporting a battery", IsEnabled = false, Icon = new SymbolIcon(SymbolRegular.Battery024) });
        // Usage-time estimates (receivers without a battery report): one click after charging.
        foreach (var est in BatteryEstimates.All().Where(c => c.Enabled))
        {
            var e2 = est;
            menu.Items.Add(Item(Loc.F("{0}: fully charged", string.IsNullOrWhiteSpace(e2.Name) ? $"{e2.Vid:X4}:{e2.Pid:X4}" : e2.Name), SymbolRegular.BatteryCharge24, () =>
            {
                BatteryEstimates.MarkCharged(e2.Vid, e2.Pid);
                _ = AppState.Current.RefreshNowAsync();
            }));
        }
        menu.Items.Add(new Separator());

        var media = MediaService.Instance.Current;
        if (media != null)
        {
            var play = Item(Shorten($"{media.Title} – {media.Subtitle}", 46), media.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24,
                () => _ = MediaService.Instance.PlayPauseAsync());
            play.InputGestureText = media.IsPlaying ? "Pause" : "Play";
            menu.Items.Add(play);
            if (media.CanNext) menu.Items.Add(Item("Next track", SymbolRegular.Next24, () => _ = MediaService.Instance.NextAsync()));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(Item("Quick panel", SymbolRegular.GridDots24, ShowPanel));
        var temp = Item("Clean temporary files", SymbolRegular.Broom24, () => _ = SystemActions.CleanTempAsync());
        temp.IsEnabled = !SystemActions.TempBusy;
        if (TempTools.LastScan is { Bytes: > 0 } scan) temp.InputGestureText = Format.Bytes(scan.Bytes);
        menu.Items.Add(temp);
        var memory = Item("Free up memory", SymbolRegular.DeveloperBoard24, () => _ = SystemActions.FreeMemoryAsync());
        memory.IsEnabled = !SystemActions.MemoryBusy;
        memory.InputGestureText = $"{MemoryTools.Read().Percent}% in use";
        menu.Items.Add(memory);
        var awake = Item("Keep awake", SymbolRegular.DrinkCoffee24, () => PowerTools.SetKeepAwake(!PowerTools.KeepAwake));
        awake.InputGestureText = PowerTools.KeepAwake ? "On" : "Off";
        menu.Items.Add(awake);
        menu.Items.Add(Item("Refresh devices", SymbolRegular.ArrowSync24, () => _ = AppState.Current.RefreshNowAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Open Relay", SymbolRegular.Home24, () => ShowManager(null)));
        if (MacroEngine.Instance.RunningCount > 0)
            menu.Items.Add(Item("Stop running macros", SymbolRegular.Stop24, MacroEngine.Instance.StopAll));
        menu.Items.Add(Item("Mouse settings", SymbolRegular.CursorClick24, () => ShowManager(DeviceSettingsPage.PrepareMouse())));
        menu.Items.Add(Item("System tools", SymbolRegular.Toolbox24, () => ShowManager(typeof(SystemPage))));
        menu.Items.Add(Item("Settings", SymbolRegular.Settings24, () => ShowManager(typeof(SettingsPage))));
        menu.Items.Add(Item("Exit", SymbolRegular.Power24, () => (Application.Current.MainWindow as MainWindow)?.ExitManager()));

        // Without making our (hidden) window the foreground one first, the menu would not close
        // when you click somewhere else, and could open behind the taskbar.
        _tray?.ActivateHost();
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, SymbolRegular icon, Action action)
    {
        var item = new MenuItem { Header = header, Icon = new SymbolIcon(icon) };
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { Log.Error("Tray menu: " + header, ex); }
        };
        return item;
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // ---- background footprint ------------------------------------------------------------------

    private void TrimWhenIdle()
    {
        bool anyVisible = Application.Current.Windows.OfType<Window>().Any(w => w.IsVisible && w is not TaskbarMediaWindow && w is not Flyouts.FlyoutWindow);
        if (anyVisible) { _trimmed = false; return; }
        if (_trimmed) return;
        _trimmed = true;
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
        Native.EmptyWorkingSet(Native.GetCurrentProcess());
    }

    public void Dispose()
    {
        _idle.Stop();
        foreach (var (handle, wait) in _events)
        {
            wait.Unregister(null);
            handle.Dispose();
        }
        _events.Clear();
        _panel?.Close();
        _panel = null;
        _volume?.Dispose();
        _volume = null;
        NativeVolumeOsd.Restore();
        _battery?.Close();
        _mixer?.Close();
        _mixer = null;
        _tray?.Dispose();
        _tray = null;
    }
}
