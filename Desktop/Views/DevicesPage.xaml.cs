using System.Windows;
using System.Windows.Controls;
using Relay.Desktop.Models;
using Relay.Desktop.Rgb;
using Relay.Desktop.Services;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace Relay.Desktop.Views;

public partial class DevicesPage : Page
{
    /// <summary>Device id to select when the page opens (set by other pages before navigating here).</summary>
    public static string? PendingSelection { get; set; }

    private DeviceEntry? _selected;
    private bool? _compact;
    private bool _refreshingList;

    public DevicesPage()
    {
        InitializeComponent();
        AlertLevel.Items.Add(Loc.T("Use default"));
        AlertLevel.Items.Add(Loc.T("Off"));
        for (int level = 5; level <= 40; level += 5) AlertLevel.Items.Add($"{level}%");
    }

    // Use the available content width, not the window width (the navigation pane can change independently).
    private void PageLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyLayout(e.NewSize.Width);
    }

    private void ApplyLayout(double width)
    {
        if (width <= 0 || Toolbar == null || DetailPane == null) return;
        bool compact = width < 740;
        if (_compact == compact) return;
        _compact = compact;
        ListColumn.Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(268);
        GutterColumn.Width = new GridLength(compact ? 0 : 16);
        DetailColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Toolbar, compact ? 0 : 1);
        Grid.SetRow(Toolbar, compact ? 1 : 0);
        Grid.SetColumnSpan(Toolbar, compact ? 2 : 1);
        Toolbar.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
        Grid.SetColumn(DetailPane, compact ? 0 : 2);
        Grid.SetRow(DetailPane, compact ? 2 : 1);
        DetailPane.Margin = compact ? new Thickness(0, 16, 0, 0) : new Thickness(0);
        DeviceList.MaxHeight = compact ? 270 : 560;
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyLayout(PageLayout.ActualWidth);
        AppState.Current.DevicesUpdated += OnDevicesUpdated;
        AppState.Current.SnapshotRead += OnSnapshotRead;
        Render();
        if (PendingSelection != null)
        {
            var hit = AppState.Current.Devices.FirstOrDefault(d => d.Id == PendingSelection);
            PendingSelection = null;
            if (hit != null) DeviceList.SelectedItem = hit;
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        AppState.Current.DevicesUpdated -= OnDevicesUpdated;
        AppState.Current.SnapshotRead -= OnSnapshotRead;
    }
    private void OnSnapshotRead(object? sender, EventArgs e) { if (_selected != null) ShowBattery(_selected); }

    private void OnDevicesUpdated(object? sender, EventArgs e) => Render();

    private void Render()
    {
        string? keep = _selected?.Id;
        string q = Search.Text?.Trim() ?? "";
        var all = AppState.Current.Devices;
        var settings = AppState.Current.Settings;
        IEnumerable<DeviceEntry> list = all;
        list = Filter.SelectedIndex switch
        {
            1 => list.Where(d => d.IsBatteryMonitored),
            2 => list.Where(d => d.Category == "Keyboard"),
            3 => list.Where(d => d.Category == "Mouse"),
            4 => list.Where(d => d.Category is "Headset" or "Audio"),
            5 => list.Where(DeviceLinks.MayHaveLighting),
            6 => list.Where(d => d.IsCustom),
            7 => list.Where(d => d.Asleep),
            8 => list.Where(d => !d.Connected),
            9 => list.Where(d => d.Category is "Other" or "Device"),
            10 => list.Where(d => d.IsBatteryMonitored && d.Connected && !d.Asleep && !d.Charging && d.Percent >= 0 &&
                d.Percent <= (settings.SmartAlerts ? settings.AlertLevels.GetValueOrDefault(d.Id, settings.LowBatteryPercent)
                                                   : settings.LowBatteryPercent)).OrderBy(d => d.Percent),
            11 => list.Where(d => d.IsBatteryMonitored && d.Connected && d.Charging),
            _ => list,
        };
        if (q.Length > 0)
            list = list.Where(d => d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   d.Connection.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   d.HardwareKey.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   (d.Vid >= 0 && $"{d.Vid:X4}:{d.Pid:X4}".Contains(q, StringComparison.OrdinalIgnoreCase)));
        var items = list.ToList();
        Summary.Text = $"{items.Count} of {all.Count} devices · {all.Count(d => d.IsBatteryMonitored && d.Connected)} on battery · {all.Count(d => d.Asleep)} asleep";
        var again = items.FirstOrDefault(d => d.Id == keep) ?? items.FirstOrDefault();
        _refreshingList = true;
        try
        {
            DeviceList.ItemsSource = items;
            DeviceList.SelectedItem = again;
        }
        finally { _refreshingList = false; }
        ShowDetail(again);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) Render(); }
    private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) Render(); }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingList) ShowDetail(DeviceList.SelectedItem as DeviceEntry);
    }

    private void ShowDetail(DeviceEntry? d)
    {
        bool changed = _selected?.Id != d?.Id;
        _selected = d;
        Detail.Visibility = d == null ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = d == null ? Visibility.Visible : Visibility.Collapsed;
        if (d == null) return;

        DetailIcon.Symbol = Enum.TryParse(d.Icon, out SymbolRegular icon) ? icon : SymbolRegular.Apps24;
        DetailName.Text = d.Name;
        DetailSubtitle.Text = d.Subtitle;
        bool battery = d.IsBatteryMonitored;
        var settings = AppState.Current.Settings;
        Preferences.Visibility = d.IsCustom ? Visibility.Collapsed : Visibility.Visible;
        if (changed) AliasBox.Text = settings.DeviceNames.GetValueOrDefault(d.Id, "");
        BatteryOptions.Visibility = HistoryButton.Visibility = AlertsButton.Visibility =
            battery ? Visibility.Visible : Visibility.Collapsed;
        if (battery)
        {
            VisibleCheck.IsChecked = !TaskbarSettings.Hidden().Contains(d.HardwareKey);
            AlertLevel.IsEnabled = settings.SmartAlerts && settings.LowBatteryFlyouts;
            AlertHint.Text = AlertLevel.IsEnabled ? $"Default warning at {settings.LowBatteryPercent}% • Hidden devices stay quiet."
                : "Enable low battery warnings in Flyouts and Smart Battery Alerts in Settings → Experimental.";
            _loadingAlert = true;
            AlertLevel.SelectedIndex = settings.AlertLevels.TryGetValue(d.Id, out int level) ? 1 + level / 5 : 0;
            _loadingAlert = false;
        }
        DetailBattery.Text = battery ? d.BatteryText : "";
        DetailBatteryIcon.Visibility = battery ? Visibility.Visible : Visibility.Collapsed;
        DetailBatteryIcon.Symbol = Enum.TryParse(d.BatteryIcon, out SymbolRegular b) ? b : SymbolRegular.Battery024;
        DetailStatus.Text = d.Status;

        DetailConnection.Text = d.Connection;
        DetailHardware.Text = d.Vid >= 0 ? $"VID {d.Vid:X4} · PID {d.Pid:X4}{(d.InterfaceNumber >= 0 ? $" · MI {d.InterfaceNumber:X2}" : "")}"
            : string.IsNullOrWhiteSpace(d.HardwareKey) ? "Not exposed" : d.HardwareKey;
        DetailManufacturer.Text = string.IsNullOrWhiteSpace(d.Manufacturer) ? "Not reported" : d.Manufacturer;
        VoltageCard.Visibility = d.Millivolts > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailVoltage.Text = d.Millivolts > 0 ? $"{d.Millivolts} mV" : "";
        ShowBattery(d);
        ShowAudio(d);
        DriverNotesCard.Visibility = d.DriverNotes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailDriverNotes.Text = string.Join(Environment.NewLine + Environment.NewLine, d.DriverNotes);
        CollectionsCard.Visibility = d.CollectionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        CollectionsSummary.Text = $"{d.CollectionCount} top-level collection{(d.CollectionCount == 1 ? "" : "s")}";
        DetailCollections.Text = d.CollectionDetails;

        NotesCard.Visibility = d.IsCustom || !d.IsBatteryMonitored ? Visibility.Visible : Visibility.Collapsed;
        CustomButtons.Visibility = d.IsCustom ? Visibility.Visible : Visibility.Collapsed;
        DetailNotes.Text = d.IsCustom
            ? (string.IsNullOrWhiteSpace(d.Notes) ? "Added to your device library by you." : d.Notes)
            : "Windows exposes this device as HID collections. Battery data and controls depend on a supported protocol; unknown devices are never sent vendor write commands.";

        var parts = new List<string>();
        if (d.Vid==0x3554 && d.Pid==0xFA09 && d.Category=="Keyboard") parts.Add("Native F75 lighting and settings (experimental 2.4 GHz; model check required)");
        else if (DeviceLinks.MayHaveLighting(d)) parts.Add("Lighting: effects, colours, brightness" + (d.HasLighting ? " and per-key colours" : ""));
        if (DeviceLinks.IsConfigurableMouse(d)) parts.Add("Buttons, DPI stages and LED colours, polling rate, lift-off distance, debounce");
        if (d.Category == "Keyboard" || DeviceLinks.IsConfigurableMouse(d)) parts.Add("Macros");
        SettingsHint.Text = parts.Count > 0 ? string.Join(" · ", parts)
            : "Lighting through OpenRGB, when it supports this device";
    }

    private void ShowBattery(DeviceEntry d)
    {
        DetailBattery.Text = d.IsBatteryMonitored ? d.BatteryText : "";
        DetailBatteryIcon.Visibility = d.IsBatteryMonitored ? Visibility.Visible : Visibility.Collapsed;
        DetailBatteryIcon.Symbol = Enum.TryParse(d.BatteryIcon, out SymbolRegular icon) ? icon : SymbolRegular.Battery024;
        DetailStatus.Text = d.Status;
        BatteryCard.Visibility = d.IsCustom ? Visibility.Collapsed : Visibility.Visible;
        string R(string? v) => string.IsNullOrWhiteSpace(v) ? "Not reported" : v;
        var lines = new List<string>();
        if (d.IsBatteryMonitored)
        {
            DetailLevel.Value = Math.Max(0, d.ShownPercent);
            RuntimeText.Text = d.Asleep || !d.Connected ? d.Status : d.Charging ? Loc.T("Charging") : BatteryHistory.Runtime(d.Id);
            BatterySummary.Text = d.Percent >= 0 ? $"{d.BatteryText}{(d.Charging ? ", charging" : "")}" : d.LastKnownPercent >= 0 ? $"Last known {d.LastKnownPercent}%" : "No level right now";
            lines.Add($"Level: {(d.Percent >= 0 ? d.BatteryText : "Not reported right now")}");
            if (!string.IsNullOrWhiteSpace(d.LevelText)) lines.Add($"Level as the device reports it: {d.LevelText}");
            lines.Add($"Charging: {((d.Percent < 0 || d.BatterySource.StartsWith("Estimated")) && !d.Charging ? "Unknown" : d.Charging ? "Yes" : "No (on battery)")}");
            lines.Add($"Connection state: {(!d.Connected ? "Disconnected" : d.Asleep ? "Asleep (receiver answers, device sleeps)" : "Connected")}");
            lines.Add($"Voltage: {(d.Millivolts > 0 ? d.Millivolts + " mV" : "Not reported")}");
            lines.Add($"Last known level: {(d.LastKnownPercent >= 0 ? d.LastKnownPercent + "%" : "None yet")}");
            lines.Add($"Source: {R(d.BatterySource)}");
            lines.Add($"Last successful update: {(d.BatteryUpdated is { } u ? u.ToLocalTime().ToString("g") : "Not yet")}");
            if (!string.IsNullOrWhiteSpace(d.Detail)) lines.Add($"Details: {d.Detail}");
        }
        else
        {
            BatterySummary.Text = string.IsNullOrWhiteSpace(d.BatteryNote) ? "Not reported" : "Not reported by this device";
            lines.Add("Level: Not reported");
            lines.Add("Charging: Not reported");
            lines.Add("Voltage: Not reported");
            lines.Add("Source: none");
            lines.Add(string.IsNullOrWhiteSpace(d.BatteryNote)
                ? "None of this device's HID collections declares a battery usage that Relay can read, and no Relay driver knows its vendor protocol."
                : d.BatteryNote);
        }
        DetailBatteryInfo.Text = string.Join(Environment.NewLine, lines);
    }

    private bool _loadingAlert;

    private void SaveName(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } device) return;
        var state = AppState.Current;
        string alias = AliasBox.Text.Trim();
        if (alias.Length == 0) state.Settings.DeviceNames.Remove(device.Id);
        else state.Settings.DeviceNames[device.Id] = alias;
        state.Save();
        TaskbarSettings.WriteProfile(state.Settings, device.IsBatteryMonitored && alias.Length == 0 ? device.HardwareKey : null);
        state.Reload();
    }

    private void AlertChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAlert || _selected == null || AlertLevel.SelectedIndex < 0) return;
        var levels = AppState.Current.Settings.AlertLevels;
        if (AlertLevel.SelectedIndex == 0) levels.Remove(_selected.Id);
        else levels[_selected.Id] = (AlertLevel.SelectedIndex - 1) * 5;
        AppState.Current.Save();
    }

    private void VisibilityChanged(object sender, RoutedEventArgs e)
    {
        if (_selected != null) TaskbarSettings.SetVisible(_selected.HardwareKey, VisibleCheck.IsChecked == true);
    }

    private void OpenHistory(object sender, RoutedEventArgs e)
    {
        if (_selected != null) Shell.HistoryWindow.Open(_selected);
    }

    private void OpenAlerts(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(FlyoutsPage));

    private void ForgetDevice(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } device) return;
        if (System.Windows.MessageBox.Show($"Forget {device.Name}? This deletes its battery history, name and alert level and hides it until you restore discovery in Settings. Windows pairing stays intact.",
            "Relay", System.Windows.MessageBoxButton.YesNo, MessageBoxImage.Warning, System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes) return;
        try { AppState.Current.Forget(device); }
        catch (Exception ex) { AppState.Current.Notify("Could not forget device", ex.Message, true); }
    }

    private async void ShowAudio(DeviceEntry d)
    {
        AudioCard.Visibility = Visibility.Collapsed;
        if (d.Vid <= 0 && !d.Category.Equals("Headset", StringComparison.OrdinalIgnoreCase)) return;
        var shown = d;
        List<Services.Audio.AudioEndpointInfo> endpoints;
        try { endpoints = await Task.Run(Services.Audio.CoreAudio.Endpoints); }
        catch (Exception ex) { Log.Error("Audio endpoints", ex); return; }
        if (!ReferenceEquals(_selected, shown)) return;
        // The endpoint's hardware instance id carries the USB ids; Bluetooth endpoints only match by name.
        var mine = endpoints.Where(e => (e.Vid == d.Vid && e.Pid == d.Pid && d.Vid > 0) ||
                                        (!string.IsNullOrWhiteSpace(d.ProductString) && e.Adapter.Contains(d.ProductString, StringComparison.OrdinalIgnoreCase)) ||
                                        e.Adapter.Contains(d.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0)
        {
            if (!d.Category.Equals("Headset", StringComparison.OrdinalIgnoreCase)) return;
            AudioCard.Visibility = Visibility.Visible;
            AudioSummary.Text = "No Windows audio endpoint found for this device";
            DetailAudio.Text = "Windows lists no playback or recording device whose hardware is this device (it may be unplugged or disabled in Sound settings).";
            return;
        }
        AudioCard.Visibility = Visibility.Visible;
        int play = mine.Count(e => !e.IsCapture), mic = mine.Count(e => e.IsCapture);
        AudioSummary.Text = $"{play} playback, {mic} microphone endpoint{(mic == 1 ? "" : "s")}";
        DetailAudio.Text = string.Join(Environment.NewLine + Environment.NewLine, mine.Select(e =>
            $"{(e.IsCapture ? "Microphone" : "Playback")}: {e.Name}{(e.IsDefault ? " (default)" : "")}" + Environment.NewLine +
            $"  Adapter: {(string.IsNullOrWhiteSpace(e.Adapter) ? "Not reported" : e.Adapter)}" + Environment.NewLine +
            $"  State: {e.State}" + Environment.NewLine +
            $"  Format: {e.Format}" + Environment.NewLine +
            $"  Hardware: {(string.IsNullOrWhiteSpace(e.InstanceId) ? "Not reported" : e.InstanceId)}"));
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) DeviceSettingsPage.Open(_selected);
    }

    private void AllLighting_Click(object sender, RoutedEventArgs e) => DeviceSettingsPage.Open(null, "lighting");

    private void CopyHardware_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DetailHardware.Text)) return;
        Clipboard.SetText(DetailHardware.Text);
        AppState.Current.Notify("Copied", DetailHardware.Text);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await AppState.Current.RefreshNowAsync();

    private async void Add_Click(object sender, RoutedEventArgs e) => await EditCustomAsync(null);

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { IsCustom: true }) return;
        var record = AppState.Current.Settings.CustomDevices.FirstOrDefault(c => "custom:" + c.Id == _selected.Id);
        if (record != null) await EditCustomAsync(record);
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { IsCustom: true } item) return;
        var result = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions
        {
            Title = "Remove device",
            Content = $"Remove “{item.Name}” from your device library?",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
        });
        if (result != ContentDialogResult.Primary) return;
        AppState.Current.Settings.CustomDevices.RemoveAll(c => "custom:" + c.Id == item.Id);
        AppState.Current.Save();
        AppState.Current.Reload();
        AppState.Current.Notify("Removed", item.Name);
    }

    private async Task EditCustomAsync(CustomDeviceRecord? existing)
    {
        var name = new TextBox { PlaceholderText = "Name, e.g. Living-room controller", Text = existing?.Name ?? "", Margin = new Thickness(0, 0, 0, 10) };
        var category = new ComboBox { ItemsSource = new[] { "Keyboard", "Mouse", "Headset", "Gamepad", "Phone", "Other" }, Margin = new Thickness(0, 0, 0, 10) };
        category.SelectedItem = existing?.Category ?? "Other";
        if (category.SelectedItem == null) category.SelectedIndex = 5;
        var connection = new ComboBox { ItemsSource = new[] { "USB", "2.4 GHz receiver", "Bluetooth", "Wired", "Not specified" }, Margin = new Thickness(0, 0, 0, 10) };
        connection.SelectedItem = existing?.Connection ?? "Not specified";
        if (connection.SelectedItem == null) connection.SelectedIndex = 4;
        var notes = new TextBox { PlaceholderText = "Notes (optional)", Text = existing?.Notes ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
        var form = new StackPanel { Width = 380 };
        form.Children.Add(new TextBlock { Text = "Keep track of devices Relay cannot detect by themselves.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        form.Children.Add(name);
        form.Children.Add(category);
        form.Children.Add(connection);
        form.Children.Add(notes);

        var result = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions
        {
            Title = existing == null ? "Add a device" : "Edit device",
            Content = form,
            PrimaryButtonText = existing == null ? "Add" : "Save",
            CloseButtonText = "Cancel",
        });
        if (result != ContentDialogResult.Primary) return;
        string n = name.Text.Trim();
        if (n.Length == 0)
        {
            AppState.Current.Notify("Not saved", "A device needs a name.", isError: true);
            return;
        }
        var record = existing ?? new CustomDeviceRecord();
        record.Name = n;
        record.Category = category.SelectedItem as string ?? "Other";
        record.Connection = connection.SelectedItem as string ?? "Not specified";
        record.Notes = notes.Text.Trim();
        if (existing == null) AppState.Current.Settings.CustomDevices.Add(record);
        AppState.Current.Save();
        AppState.Current.Reload();
        var saved = AppState.Current.Devices.FirstOrDefault(d => d.Id == "custom:" + record.Id);
        if (saved != null) DeviceList.SelectedItem = saved;
        AppState.Current.Notify(existing == null ? "Device added" : "Device updated", n);
    }
}
