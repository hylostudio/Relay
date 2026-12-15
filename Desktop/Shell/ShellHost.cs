using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Relay.Desktop.Services;
using Relay.Desktop.Services.Macros;
using Relay.Desktop.Views;
using Wpf.Ui.Controls;
using MenuItem = Wpf.Ui.Controls.MenuItem;

namespace Relay.Desktop.Shell;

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

    private readonly List<(EventWaitHandle Handle, RegisteredWaitHandle Wait)> _events = new();
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(45) };
    private TrayIcon? _tray;
    private QuickPanel? _panel;
    private BatteryPanel? _battery;
    private MixerWindow? _mixer;
    private Shortcuts? _shortcuts;

    public void ToggleMixer()
    {
        _panel?.HidePanel();
        (_mixer ??= new MixerWindow()).Toggle();
    }

    public static void ToggleMute(bool microphone)
    {
        string label = Loc.T(microphone ? "Microphone" : "Headset / output");
        string result = Loc.T("Unavailable");
        try
        {
            var device = Services.Audio.CoreAudio.Endpoint(microphone);
            if (device != null)
            {
                label = device.Name;
                bool before = device.Muted;
                device.Muted = !before;
                result = device.Muted == before ? Loc.T("Could not change mute") : Loc.T(before ? "Unmuted" : "Muted");
            }
        }
        catch (Exception ex) { Log.Error(label, ex); }
        Flyouts.FlyoutService.Instance.Show(microphone ? SymbolRegular.Mic24 : SymbolRegular.Speaker224, label, result, null, null);
    }

    public static ShellHost Instance { get; } = new();

    public static readonly (string Flag, string Event, Action Run)[] WidgetCommands =
    [
        ("--mute-mic", MicEvent, () => ToggleMute(true)),
        ("--mute-output", OutputEvent, () => ToggleMute(false)),
        ("--audio-menu", @"Local\RelayManagerAudioMenu", () => Instance.ShowAudioMenu()),
        ("--louder", @"Local\RelayManagerLouder", () => ChangeVolume(.02f)),
        ("--quieter", @"Local\RelayManagerQuieter", () => ChangeVolume(-.02f))
    ];

    private static void ChangeVolume(float step)
    {
        try
        {
            var output = Services.Audio.CoreAudio.Endpoint(false);
            if (output == null) return;
            output.Volume += step;
            Flyouts.FlyoutService.Instance.Show(SymbolRegular.Speaker224, output.Name, $"{output.Volume:P0}", null, null);
        }
        catch (Exception ex) { Log.Error("Adjust output", ex); }
    }

    private void ShowAudioMenu()
    {
        var menu = new ContextMenu { MinWidth = 250 };
        var settings = AppState.Current.Settings;
        var mixer = Item("Open app volumes", SymbolRegular.Speaker224, ToggleMixer);
        mixer.InputGestureText = settings.Shortcuts.GetValueOrDefault("Volume mixer", "");
        menu.Items.Add(mixer);
        menu.Items.Add(new Separator());
        var remember = Item("Remember app volumes", SymbolRegular.MusicNote224,
            () => Services.Audio.VolumeMemory.SetEnabled(!settings.RememberVolumes));
        remember.IsCheckable = true;
        remember.IsChecked = settings.RememberVolumes;
        menu.Items.Add(remember);
        menu.Items.Add(Item("Keyboard shortcuts", SymbolRegular.Keyboard24, () => ShowRelay(SettingsPage.ShortcutPage())));
        menu.Items.Add(Item("Audio settings", SymbolRegular.Settings24, () => ShowRelay(SettingsPage.AudioPage())));
        menu.Items.Add(Item("Battery hub", SymbolRegular.Settings24, () => ShowRelay(typeof(TaskbarPage))));
        _tray?.ActivateHost();
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    public const string MicEvent = @"Local\RelayManagerMuteMic";
    public const string OutputEvent = @"Local\RelayManagerMuteOutput";
    public const string MixerEventName = "Local\\RelayManagerMixer";
    public const string BatteryEventName = "Local\\RelayManagerBattery";
    public void ToggleBattery() { _panel?.HidePanel(); (_battery ??= new BatteryPanel()).Toggle(); }
    private bool _trimmed;


    private readonly Services.Audio.CoreAudio.Watcher _volume = new();

    public void RefreshOutput()
    {
        try
        {
            _volume.Reattach();
            ReadVolume();
        }
        catch (Exception ex) { Log.Error("Output device", ex); MonitorBridge.OutputChanged(-2); }
    }

    private static void ReadVolume()
    {
        var device = Services.Audio.CoreAudio.Endpoint(false);
        MonitorBridge.OutputChanged(device == null ? -2 : device.Muted ? -1 : (int)Math.Round(device.Volume * 100));
    }

    private void MonitorReady()
    {
        MonitorBridge.Ready();
        _volume.VolumeChanged += (value, muted, _) =>
            MonitorBridge.OutputChanged(muted ? -1 : (int)Math.Round(value * 100));
        _volume.DeviceChanged += () => Application.Current?.Dispatcher.BeginInvoke(RefreshOutput);
        try { _volume.Start(); ReadVolume(); }
        catch (Exception ex) { Log.Error("Watch output", ex); MonitorBridge.OutputChanged(-2); }
    }

    public void Start()
    {
        Services.Audio.VolumeMemory.Configure(AppState.Current.Settings.RememberVolumes);
        _shortcuts = new Shortcuts();
        _tray = new TrayIcon();
        _tray.Click += (_, _) => TogglePanel();
        // A double click opens Relay itself (the first click of it may have opened the quick panel).
        _tray.DoubleClick += (_, _) =>
        {
            _panel?.HidePanel();
            ShowRelay(null);
        };
        _tray.ContextMenu += (_, _) => ShowTrayMenu();
        AppState.Current.DevicesUpdated += (_, _) => UpdateToolTip();
        UpdateToolTip();

        Listen(ShowEventName, () => { _panel?.HidePanel(); ShowRelay(null); });
        Listen(@"Local\RelayExit", () => Application.Current.Shutdown());
        Listen(@"Local\RelayAudioReady", MonitorReady);
        Listen(BatteryEventName, ToggleBattery);
        Listen(MixerEventName, ToggleMixer);
        foreach (var command in WidgetCommands) Listen(command.Event, command.Run);
        AppState.Current.SnapshotRead += (_, _) => BatteryHistory.Record(AppState.Current.Devices);
        BatteryHistory.Record(AppState.Current.Devices);
        Listen(FlyoutEventName, () => TogglePanel());
        Listen(FlyoutShowEventName, ShowPanel);
        Listen(CleanTempEventName, () => _ = SystemActions.CleanTempAsync());
        Listen(CleanMemoryEventName, () => _ = SystemActions.FreeMemoryAsync());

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

    public void ShowRelay(Type? page)
    {
        if (Application.Current.MainWindow is not MainWindow window) return;
        window.ShowRelay(page);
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

        var devices = AppState.Current.PanelBatteries().Take(8).ToList();
        foreach (var d in devices)
        {
            string id = d.Id;
            var item = Item(d.Name, Enum.TryParse(d.Icon, out SymbolRegular icon) ? icon : SymbolRegular.Apps24, () =>
            {
                DevicesPage.PendingSelection = id;
                ShowRelay(typeof(DevicesPage));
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
        var mixer = Item("App volumes", SymbolRegular.Speaker224, ToggleMixer);
        mixer.InputGestureText = AppState.Current.Settings.Shortcuts.GetValueOrDefault("Volume mixer", "");
        menu.Items.Add(mixer);
        menu.Items.Add(Item("Audio settings", SymbolRegular.Settings24, () => ShowRelay(SettingsPage.AudioPage())));
        menu.Items.Add(Item("Toggle microphone mute", SymbolRegular.Mic24, () => ToggleMute(true)));
        menu.Items.Add(Item("Toggle headset / output mute", SymbolRegular.Headset24, () => ToggleMute(false)));
        menu.Items.Add(Item("Battery panel", SymbolRegular.Battery024, ToggleBattery));
        menu.Items.Add(Item("Warn when…", SymbolRegular.BatteryWarning24, () => ShowRelay(typeof(FlyoutsPage))));
        menu.Items.Add(Item("Check for updates", SymbolRegular.ArrowSync24, () => _ = UpdateService.Check(true)));
        menu.Items.Add(new Separator());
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
        menu.Items.Add(Item("Open Relay", SymbolRegular.Home24, () => ShowRelay(null)));
        if (MacroEngine.Instance.RunningCount > 0)
            menu.Items.Add(Item("Stop running macros", SymbolRegular.Stop24, MacroEngine.Instance.StopAll));
        menu.Items.Add(Item("Mouse settings", SymbolRegular.CursorClick24, () => ShowRelay(DeviceSettingsPage.PrepareMouse())));
        menu.Items.Add(Item("System tools", SymbolRegular.Toolbox24, () => ShowRelay(typeof(SystemPage))));
        menu.Items.Add(Item("Settings", SymbolRegular.Settings24, () => ShowRelay(typeof(SettingsPage))));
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
        _battery?.Close();
        _mixer?.Close();
        Services.Audio.VolumeMemory.Stop();
        _volume.Dispose();
        _shortcuts?.Dispose();
        _tray?.Dispose();
        _tray = null;
    }
}
