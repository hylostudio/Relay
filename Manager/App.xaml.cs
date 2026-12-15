using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Relay.Manager.Flyouts;
using Relay.Manager.Rgb;
using Relay.Manager.Services;
using Relay.Manager.Shell;
using Relay.Manager.Views;

namespace Relay.Manager;

public partial class App : Application
{
    private const string InstanceMutexName = "Local\\RelayManager";

    private Mutex? _instanceMutex;
    private static (string Title, string Text)? _pendingNotice;
    private static DateTime _lastErrorAt = DateTime.MinValue, _errorWindowStart = DateTime.MinValue;
    private static string _lastError = "";
    private static int _errorsInWindow;

    /// <summary>Page requested on the command line (--page lighting), shown when the window first opens.</summary>
    public static Type? StartPage { get; internal set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string[] args = e.Args;
        bool Has(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

        // Elevated helper for the deep memory clean (started with "runas"): do the work and leave, no UI.
        if (Has("--memory-purge"))
        {
            int code = 1;
            try { code = MemoryTools.PurgeInThisProcess(); }
            catch (Exception ex) { Log.Error("Memory purge", ex); }
            Environment.ExitCode = code;
            Shutdown(code);
            return;
        }

        // Diagnostics export without UI: Relay.exe --diagnostics [file.json]
        int diag = Array.FindIndex(args, a => a.Equals("--diagnostics", StringComparison.OrdinalIgnoreCase));
        if (diag >= 0)
        {
            string target = diag + 1 < args.Length && !args[diag + 1].StartsWith("--")
                ? args[diag + 1]
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"Relay-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            int code = 1;
            try
            {
                AppState.Current.Load();
                AppState.Current.Reload();
                var report = DiagnosticsExport.Build(AppState.Current.Devices.ToList(), rescanMice: true);
                System.IO.File.WriteAllText(target, DiagnosticsExport.ToJson(report));
                Log.Info("Diagnostics written to " + target);
                code = 0;
            }
            catch (Exception ex) { Log.Error("Diagnostics export", ex); }
            Environment.ExitCode = code;
            Shutdown(code);
            return;
        }

        var widget = ShellHost.WidgetCommands.FirstOrDefault(command => Has(command.Flag));
        bool battery = Has("--battery"), mixer = Has("--mixer");
        bool flyout = Has("--flyout"), cleanTemp = Has("--clean-temp"), cleanMemory = Has("--clean-memory");
        bool background = Has("--background") || widget.Run != null || mixer || battery || flyout || cleanTemp || cleanMemory;
        StartPage = ParsePage(args);

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out bool createdNew);
        if (!createdNew && Has("--restart"))
        {
            // Restarted from Settings (new language): wait for the old instance to finish exiting.
            for (int i = 0; i < 40 && !createdNew; i++)
            {
                try { createdNew = _instanceMutex.WaitOne(250); }
                catch (AbandonedMutexException) { createdNew = true; }
            }
        }
        if (!createdNew)
        {
            // Already running (maybe only in the tray): hand the request over and leave.
            if (widget.Run != null) ShellHost.Signal(widget.Event);
            else if (mixer) ShellHost.Signal(ShellHost.MixerEventName);
            else if (battery) ShellHost.Signal(ShellHost.BatteryEventName);
            else if (flyout) ShellHost.Signal(ShellHost.FlyoutEventName);
            else if (cleanTemp) ShellHost.Signal(ShellHost.CleanTempEventName);
            else if (cleanMemory) ShellHost.Signal(ShellHost.CleanMemoryEventName);
            else if (!background) ShellHost.Signal(ShellHost.ShowEventName);
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => { if (ev.ExceptionObject is Exception ex) Log.Error("Unhandled", ex); };
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Unobserved task", ev.Exception); ev.SetObserved(); };

        try
        {
            StartApp(battery, flyout, cleanTemp, cleanMemory, background);
            if (widget.Run != null) Dispatcher.BeginInvoke(widget.Run);
            else if (mixer) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ShellHost.Instance.ToggleMixer);
        }
        catch (Exception ex)
        {
            // Say why instead of vanishing (the log keeps the details).
            Log.Error("Start-up", ex);
            MessageBox.Show($"Relay could not start: {ex.GetBaseException().Message}\n\nDetails are in {Log.FilePath}",
                "Relay", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void StartApp(bool battery, bool flyout, bool cleanTemp, bool cleanMemory, bool background)
    {
        var state = AppState.Current;
        state.Load();
        Loc.Init(state.Settings.Language);
        ThemeService.Apply(state.Settings);
        state.StartWatching();
        FlyoutService.Instance.Start();
        Services.Macros.MacroEngine.Instance.Load(state.Settings.Macros, state.Settings.MacrosEnabled);
        ApplyBackgroundDefault(state);

        var window = new MainWindow();
        MainWindow = window;
        ShellHost.Instance.Start();
        UpdateService.Schedule(checkNow: true);
        if (!background) window.Show();
        else
        {
            string? problem = MonitorBridge.EnsureMonitorStarted();
            if (problem != null) Log.Info(problem);
        }

        if (battery) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ShellHost.Instance.ToggleBattery);
        if (flyout) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ShellHost.Instance.ShowPanel);
        if (cleanTemp) _ = SystemActions.CleanTempAsync();
        if (cleanMemory) _ = SystemActions.FreeMemoryAsync();

        _ = StartLightingAsync(state);
        state.DevicesUpdated += (_, _) => RescanLightingIfHardwareChanged(state);
        // Media sessions and the storage watch start once the window is up, so start-up stays quick.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            TaskbarMediaHost.Instance.Start();
            StorageMonitor.Instance.Start();
        });
    }

    /// <summary>
    /// The quick panel, the taskbar music card, flyouts and disk warnings need Relay in the tray.
    /// When the battery monitor already starts with Windows, the app is added to sign-in once (with a notice).
    /// </summary>
    private static void ApplyBackgroundDefault(AppState state)
    {
        var s = state.Settings;
        if (s.BackgroundDefaultApplied) return;
        s.BackgroundDefaultApplied = true;
        try
        {
            if (StartupManager.ManagerEnabled) s.RunInBackground = true;
            else if (StartupManager.MonitorEnabled)
            {
                StartupManager.SetManager(true);
                s.RunInBackground = true;
                _pendingNotice = ("Relay now starts in the tray",
                    "So the quick panel, the music card and disk warnings work after a restart. You can turn this off in Settings.");
            }
            else s.RunInBackground = false;
        }
        catch (Exception ex)
        {
            Log.Error("Sign-in entry", ex);
        }
        state.Save();
    }

    /// <summary>Shows a notice that was queued before the window existed.</summary>
    public static void ShowPendingNotice()
    {
        if (_pendingNotice is not { } n) return;
        _pendingNotice = null;
        AppState.Current.Notify(n.Title, n.Text);
    }

    private static string _lightingSignature = "";

    /// <summary>Hot-plug: re-detect lighting devices when the set of eVision lighting endpoints changes.</summary>
    private static void RescanLightingIfHardwareChanged(AppState state)
    {
        var endpoints = state.Snapshot?.HidDevices
            .Where(h => (Rgb.EVision.EVisionModels.Vendors.Contains((ushort)h.Vid) && h.UsagePage == Rgb.EVision.EVisionModels.VendorUsagePage) || (h.Vid == 0x258A && h.Pid == 0x010C && h.UsagePage == 0xFF00 && h.FeatureLength == 520))
            .Select(h => $"{h.Vid:X4}:{h.Pid:X4}:{h.Interface}:{h.Usage:X4}")
            .OrderBy(x => x) ?? Enumerable.Empty<string>();
        string signature = string.Join("|", endpoints);
        if (signature == _lightingSignature) return;
        bool first = _lightingSignature.Length == 0 && signature.Length == 0;
        _lightingSignature = signature;
        if (!first) _ = RgbService.Instance.RefreshAsync(state.Settings.Lighting);
    }

    private static async Task StartLightingAsync(AppState state)
    {
        try
        {
            await RgbService.Instance.RefreshAsync(state.Settings.Lighting);
            if (!state.Settings.Lighting.RestoreOnStart) return;
            foreach (var device in RgbService.Instance.Devices)
            {
                if (device is Rgb.Aula.AulaKeyboard) continue; // no automatic experimental writes
                if (!state.Settings.Lighting.Saved.TryGetValue(device.Id, out var saved)) continue;
                if (device.Confidence == ProtocolConfidence.Unverified && !state.Settings.Lighting.ExperimentalDevices.Contains(device.Id)) continue;
                try
                {
                    await RgbService.Instance.RunAsync(device, d =>
                    {
                        var st = saved.ToState();
                        if (saved.PerKeyActive && saved.PerKey.Count > 0)
                        {
                            state.Settings.Lighting.Calibrations.TryGetValue(d.Id, out var calibration);
                            d.SetPerKey(RgbService.ToSlots(d, saved.PerKeyColors(), calibration), st, persist: d.Confidence != ProtocolConfidence.External);
                        }
                        else d.Apply(st);
                    });
                }
                catch (Exception ex) { Log.Error("Restore lighting: " + device.Name, ex); }
            }
        }
        catch (Exception ex) { Log.Error("Lighting start-up", ex); }
    }

    private static Type? ParsePage(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
        string? name = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        return name?.ToLowerInvariant() switch
        {
            "home" => typeof(HomePage),
            "devices" => typeof(DevicesPage),
            "lighting" => DeviceSettingsPage.Prepare(null, "lighting"),
            "mouse" => DeviceSettingsPage.Prepare(null, "mouse"),
            "macros" => typeof(MacrosPage),
            "system" => typeof(SystemPage),
            "panel" => typeof(PanelPage),
            "taskbar" or "battery-hub" => typeof(TaskbarPage),
            "audio" => SettingsPage.AudioPage(),
            "shortcuts" => SettingsPage.ShortcutPage(),
            "flyouts" => typeof(FlyoutsPage),
            "settings" => typeof(SettingsPage),
            "diagnostics" => typeof(DiagnosticsPage),
            _ => null,
        };
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the app (and its tray icon) alive. A repeating error (for example one thrown on every
        // layout pass) is logged a few times and shown once, instead of flooding the window.
        e.Handled = true;
        var now = DateTime.UtcNow;
        if (now - _errorWindowStart > TimeSpan.FromSeconds(10)) { _errorWindowStart = now; _errorsInWindow = 0; }
        _errorsInWindow++;
        if (_errorsInWindow <= 5) Log.Error("UI", e.Exception);
        string message = e.Exception.GetBaseException().Message;
        bool repeat = message == _lastError && now - _lastErrorAt < TimeSpan.FromMinutes(5);
        if (repeat || _errorsInWindow > 3) return;
        _lastError = message;
        _lastErrorAt = now;
        AppState.Current.Notify("Something went wrong", message + " Details are in manager.log (Settings › Data).", isError: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        MonitorBridge.Stop();
        try
        {
            if (PowerTools.KeepAwake) PowerTools.SetKeepAwake(false);
            TaskbarMediaHost.Instance.Shutdown();
            Services.Macros.MacroEngine.Instance.Dispose();
            Mice.MouseService.Instance.Dispose();
            ShellHost.Instance.Dispose();
            FlyoutService.Instance.Dispose();
            RgbService.Instance.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Exit", ex);
        }
        try { _instanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }
}
