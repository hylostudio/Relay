using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Relay.Manager.Models;
using Relay.Manager.Rgb;
using Relay.Manager.Rgb.EVision;
using Wpf.Ui;

namespace Relay.Manager.Services;

/// <summary>
/// Shared state for every page: settings, the device inventory built from the monitor's snapshot,
/// and the shell services (snackbar, dialogs, navigation). Lives on the UI thread.
/// </summary>
public sealed class AppState
{
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _debounce;
    private DispatcherTimer? _fallbackTimer;

    public static AppState Current { get; } = new();

    public ManagerSettings Settings { get; private set; } = new();
    public ObservableCollection<DeviceEntry> Devices { get; } = new();
    public BatterySnapshot? Snapshot { get; private set; }
    public DateTimeOffset? Updated { get; private set; }

    public SnackbarService Snackbar { get; } = new();
    public ContentDialogService Dialogs { get; } = new();

    /// <summary>Raised on the UI thread after <see cref="Devices"/> was rebuilt (only when something changed).</summary>
    public event EventHandler? DevicesUpdated;
    /// <summary>Raised after every read of devices.json, also when nothing changed (for "updated at" lines).</summary>
    public event EventHandler? SnapshotRead;
    private string _signature = "";
    /// <summary>Raised when the shell should show another page (type of the page).</summary>
    public event EventHandler<Type>? NavigationRequested;
    /// <summary>Device connected / disconnected / charging / low battery, for flyouts.</summary>
    public event EventHandler<DeviceEvent>? DeviceEventRaised;

    public void Load()
    {
        Settings = SettingsStore.Load();
    }

    public void Save()
    {
        try { SettingsStore.Save(Settings); }
        catch (Exception ex) { Notify("Settings were not saved", ex.Message, isError: true); }
    }

    public void Navigate(Type pageType) => NavigationRequested?.Invoke(this, pageType);

    public void Notify(string title, string message, bool isError = false)
    {
        try
        {
            Snackbar.Show(title, message,
                isError ? Wpf.Ui.Controls.ControlAppearance.Danger : Wpf.Ui.Controls.ControlAppearance.Secondary,
                new Wpf.Ui.Controls.SymbolIcon { Symbol = isError ? Wpf.Ui.Controls.SymbolRegular.ErrorCircle24 : Wpf.Ui.Controls.SymbolRegular.CheckmarkCircle24 },
                TimeSpan.FromSeconds(isError ? 6 : 3));
        }
        catch (InvalidOperationException) { /* presenter not ready (window hidden) */ }
    }

    /// <summary>Watches devices.json so the UI updates as soon as the monitor writes a new snapshot.</summary>
    public void StartWatching()
    {
        Directory.CreateDirectory(SettingsStore.DataDirectory);
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Reload(); };
        _watcher = new FileSystemWatcher(SettingsStore.DataDirectory, "devices.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler kick = (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
        _watcher.Changed += kick;
        _watcher.Created += kick;
        _watcher.Renamed += (s, e) => kick(s, e);

        _fallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.RefreshSeconds, 5, 60)) };
        _fallbackTimer.Tick += (_, _) => Reload();
        _fallbackTimer.Start();
        Reload();
    }

    public void UpdateRefreshInterval()
    {
        if (_fallbackTimer != null) _fallbackTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.RefreshSeconds, 5, 60));
    }

    public async Task RefreshNowAsync()
    {
        MonitorBridge.RequestRefresh();
        await Task.Delay(2500);
        Reload();
    }

    /// <summary>Rebuilds the inventory from devices.json plus the user's own device library.</summary>
    public void Reload()
    {
        var snapshot = SettingsStore.LoadSnapshot();
        Snapshot = snapshot;
        Updated = snapshot != null && DateTimeOffset.TryParse(snapshot.Updated, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var u) ? u : null;

        var discovered = new List<DeviceEntry>();
        if (snapshot != null)
        {
            DetectEvents(snapshot);
            foreach (var battery in snapshot.Devices)
            {
                var entry = new DeviceEntry
                {
                    Id = "battery:" + battery.Key,
                    HardwareKey = battery.Key,
                    Name = string.IsNullOrWhiteSpace(battery.Name) ? "Wireless device" : battery.Name,
                    Category = battery.Kind,
                    Connection = string.IsNullOrWhiteSpace(battery.Via) ? "Wireless / unknown" : battery.Via,
                    Percent = battery.Percent,
                    LastKnownPercent = battery.LastKnownPercent,
                    Charging = battery.Charging,
                    Asleep = battery.Asleep,
                    Connected = battery.Connected,
                    Millivolts = battery.Millivolts,
                    Vid = battery.Vid,
                    Pid = battery.Pid,
                    Detail = battery.Detail,
                    LevelText = battery.LevelText,
                    IsBatteryMonitored = true,
                    BatterySource = string.IsNullOrWhiteSpace(battery.Source) ? "Vendor protocol (Relay driver)" : battery.Source,
                    BatteryUpdated = battery.LastBatteryUnix > 0 && battery.LastBatteryUnix <= 253402300799L ? DateTimeOffset.FromUnixTimeSeconds(battery.LastBatteryUnix) : battery.Percent >= 0 && !battery.Asleep ? Updated : null,
                    Status = !battery.Connected ? "Disconnected" : battery.Asleep ? "Asleep" : battery.Charging ? "Charging" : "Connected",
                };
                entry.BatteryText = battery.Percent >= 0
                    ? (string.IsNullOrWhiteSpace(battery.LevelText) ? $"{battery.Percent}%" : battery.LevelText)
                    : battery.LastKnownPercent >= 0 ? $"{(battery.Source.StartsWith("Estimated") ? "~" : "")}{battery.LastKnownPercent}% (last known)" : "—";
                entry.Subtitle = $"{entry.Category} · {entry.Connection}";
                discovered.Add(entry);
            }

            var groups = new Dictionary<string, DeviceEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var hid in snapshot.HidDevices)
            {
                string productName = string.IsNullOrWhiteSpace(hid.Name) ? $"HID {hid.Vid:X4}:{hid.Pid:X4}" : hid.Name;
                // Group by VID:PID so one keyboard with five collections is one device in the list.
                string groupKey = $"{hid.Vid:X4}:{hid.Pid:X4}";
                if (!groups.TryGetValue(groupKey, out var entry))
                {
                    // One physical device: the battery entry of the same receiver / cable (same ids), else the same name.
                    entry = discovered.FirstOrDefault(d => d.IsBatteryMonitored && d.Vid == hid.Vid && d.Pid == hid.Pid && hid.Vid != 0)
                            ?? discovered.FirstOrDefault(d => d.IsBatteryMonitored &&
                                string.Equals(d.Name, productName, StringComparison.OrdinalIgnoreCase))!;
                    var known = KnownDevices.Match(hid.Vid, hid.Pid, hid.Name);
                    if (entry == null)
                    {
                        var model = EVisionModels.Find((ushort)hid.Vid, (ushort)hid.Pid);
                        string category = known?.Category ?? GuessCategory(hid.UsagePage, hid.Usage, productName);
                        string connection = known?.Connection ?? "USB / HID";
                        entry = new DeviceEntry
                        {
                            Id = "hid:" + groupKey,
                            Name = known?.Model ?? model?.Name ?? productName,
                            Category = category,
                            Connection = connection,
                            Status = "Connected",
                            BatteryText = known != null ? "Not reported" : "—",
                            BatteryNote = known?.BatteryNote ?? "",
                            HardwareKey = $"VID {hid.Vid:X4} · PID {hid.Pid:X4}",
                            Subtitle = $"{category} · {connection}",
                        };
                        discovered.Add(entry);
                    }
                    if (string.IsNullOrWhiteSpace(entry.ProductString)) entry.ProductString = hid.Name;
                    entry.Vid = hid.Vid;
                    entry.Pid = hid.Pid;
                    if (!string.IsNullOrWhiteSpace(hid.Manufacturer)) entry.Manufacturer = hid.Manufacturer;
                    entry.InterfaceNumber = hid.Interface;
                    groups[groupKey] = entry;
                }

                entry.CollectionCount++;
                // Category from the strongest top-level collection (keyboard beats consumer control etc.).
                string better = GuessCategory(hid.UsagePage, hid.Usage, productName);
                if (KnownDevices.Match(hid.Vid, hid.Pid, hid.Name) != null) better = entry.Category;
                if (entry.Category is "Other" or "Device" && better != "Other") { entry.Category = better; entry.Subtitle = $"{better} · {entry.Connection}"; }
                if (EVisionModels.Vendors.Contains((ushort)hid.Vid) && hid.UsagePage == EVisionModels.VendorUsagePage &&
                    hid.OutputLength >= 64)
                {
                    entry.HasEVisionLightingCollection = true;
                    entry.InterfaceNumber = hid.Interface;
                    if (entry.Category is "Other" or "Device") { entry.Category = "Keyboard"; entry.Subtitle = "Keyboard · USB / HID"; }
                }
                string collection = $"Interface {hid.Interface} · usage {hid.UsagePage:X4}/{hid.Usage:X4} · IN {hid.InputLength} / OUT {hid.OutputLength} / FEATURE {hid.FeatureLength}";
                entry.CollectionDetails = string.IsNullOrEmpty(entry.CollectionDetails) ? collection : entry.CollectionDetails + Environment.NewLine + collection;
                if (entry.HardwareKey.Length == 0) entry.HardwareKey = $"VID {hid.Vid:X4} · PID {hid.Pid:X4}";
            }
        }

        if (snapshot != null)
        {
            // Driver notes go to the device they describe (same USB ids).
            foreach (var note in snapshot.Diagnostics)
            {
                if (string.IsNullOrWhiteSpace(note.Message)) continue;
                foreach (var d in discovered.Where(d => d.Vid == note.Vid && d.Pid == note.Pid && note.Vid != 0))
                    if (!d.DriverNotes.Contains(note.Message)) d.DriverNotes.Add(note.Message);
            }
        }

        foreach (var custom in Settings.CustomDevices)
        {
            discovered.Add(new DeviceEntry
            {
                Id = "custom:" + custom.Id,
                Name = custom.Name,
                Category = custom.Category,
                Connection = custom.Connection,
                Subtitle = $"{custom.Category} · Added by you",
                Status = "Added manually",
                BatteryText = "—",
                IsCustom = true,
                Notes = custom.Notes,
            });
        }

        discovered.RemoveAll(d => Settings.Forgotten.Contains(d.Id));
        foreach (var d in discovered)
            if (Settings.DeviceNames.TryGetValue(d.Id, out var alias))
                d.Name = alias;

        // The monitor rewrites devices.json on every poll; rebuild the lists only when a device changed,
        // so open pages are not re-rendered (and do not flicker or lag) every few seconds.
        var sig = new System.Text.StringBuilder();
        foreach (var d in discovered)
            sig.Append(d.Id).Append('|').Append(d.Name).Append('|').Append(d.Category).Append('|').Append(d.Status).Append('|')
               .Append(d.BatteryText).Append('|').Append(d.Percent).Append('|').Append(d.LastKnownPercent).Append('|')
               .Append(d.Charging).Append(d.Asleep).Append(d.Connected).Append('|').Append(d.CollectionCount).Append('|')
               .Append(d.HasEVisionLightingCollection).Append('|').Append(d.Notes).Append('|').Append(d.DriverNotes.Count).Append('|').Append(d.BatterySource).Append('\n');
        string signature = sig.ToString();
        if (signature == _signature && Devices.Count == discovered.Count)
        {
            // Refresh diagnostic metadata without resetting the device list on each poll.
            foreach (var old in Devices)
            {
                var fresh = discovered.FirstOrDefault(d => d.Id == old.Id);
                if (fresh == null) continue;
                old.BatteryUpdated = fresh.BatteryUpdated;
                old.Detail = fresh.Detail;
                old.Millivolts = fresh.Millivolts;
                old.DriverNotes = fresh.DriverNotes;
            }
            SnapshotRead?.Invoke(this, EventArgs.Empty);
            return;
        }
        _signature = signature;

        Devices.Clear();
        foreach (var d in discovered
                     .OrderByDescending(d => d.IsBatteryMonitored)
                     .ThenByDescending(d => d.HasLighting)
                     .ThenBy(d => d.IsCustom)
                     .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            Devices.Add(d);
        DevicesUpdated?.Invoke(this, EventArgs.Empty);
        SnapshotRead?.Invoke(this, EventArgs.Empty);
    }

    private readonly DeviceEventTracker _events = new();
    private System.Windows.Threading.DispatcherTimer? _eventRecheck;

    private void DetectEvents(BatterySnapshot snapshot)
    {
        _events.RadioOfflineIsDisconnect = Settings.WirelessOfflineFlyouts;
        var policy = new AlertPolicy(Settings.LowBatteryPercent, Settings.SmartAlerts, Settings.WarnAgain,
            Settings.AlertLevels, TaskbarSettings.Hidden(), Math.Max(300, TaskbarSettings.PollSeconds + 30));
        var active = new BatterySnapshot
        {
            Devices = snapshot.Devices.Where(d => !Settings.Forgotten.Contains("battery:" + d.Key)).ToList(),
            HidDevices = snapshot.HidDevices.Where(h => !Settings.Forgotten.Contains($"hid:{h.Vid:X4}:{h.Pid:X4}")).ToList()
        };
        _events.Names = Settings.DeviceNames;
        foreach (var e in _events.Update(active, policy))
            DeviceEventRaised?.Invoke(this, e);
        // A device that just left only counts as disconnected after a grace period: look again then,
        // even if the monitor writes nothing new in the meantime.
        if (_events.HasPendingDisconnects)
        {
            if (_eventRecheck == null)
            {
                _eventRecheck = new System.Windows.Threading.DispatcherTimer { Interval = _events.DisconnectGrace + TimeSpan.FromSeconds(1) };
                _eventRecheck.Tick += (_, _) =>
                {
                    _eventRecheck!.Stop();
                    if (Snapshot != null) DetectEvents(Snapshot);
                };
            }
            if (!_eventRecheck.IsEnabled) _eventRecheck.Start();
        }
    }

    public void Forget(DeviceEntry device)
    {
        BatteryHistory.Clear(device.Id);
        Settings.Forgotten.Add(device.Id);
        if (device.Vid > 0 && device.Pid > 0)
        {
            var hidId = $"hid:{device.Vid:X4}:{device.Pid:X4}";
            Settings.Forgotten.Add(hidId);
            Settings.DeviceNames.Remove(hidId);
            _events.Forget(hidId);
        }
        Settings.AlertLevels.Remove(device.Id);
        Settings.DeviceNames.Remove(device.Id);
        _events.Forget(device.Id);
        Save();
        TaskbarSettings.WriteProfile(Settings, device.IsBatteryMonitored ? device.HardwareKey : null);
        Reload();
    }

    public IEnumerable<DeviceEntry> PanelBatteries()
    {
        var hidden = TaskbarSettings.Hidden();
        bool showOffline = TaskbarSettings.ShowDisconnected;
        bool hideSleeping = TaskbarSettings.HideLastKnown;
        return Devices.Where(d => d.IsBatteryMonitored && !hidden.Contains(d.HardwareKey) &&
            (d.Connected || showOffline) && !(hideSleeping && (d.Asleep || d.Percent < 0 && d.LastKnownPercent >= 0)));
    }

    public static string GuessCategory(int usagePage, int usage, string name) => DeviceCategory.Guess(usagePage, usage, name);

    /// <summary>Lighting devices are owned by <see cref="RgbService"/>; this is a convenience pass-through.</summary>
    public RgbService Lighting => RgbService.Instance;
}


