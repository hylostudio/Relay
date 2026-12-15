using System.Windows;
using System.Windows.Controls;
using Relay.Desktop.Mice;
using Relay.Desktop.Models;
using Relay.Desktop.Rgb;
using Relay.Desktop.Services;
using Wpf.Ui.Controls;

namespace Relay.Desktop.Views;

/// <summary>
/// Everything Relay can change on one device, opened with Settings on the Devices page: its
/// lighting (keyboards, and mice, headsets and more through OpenRGB) and, for mice Relay can
/// configure, the settings stored in the mouse, grouped like the vendor's app (Buttons, DPI and LED,
/// Performance, Parameters). Without a device it shows every lighting device (or every mouse).
/// </summary>
public partial class DeviceSettingsPage : Page
{
    private sealed record Request(string? DeviceId, DeviceEntry? Device, string? Tab);

    private static Request _pending = new(null, null, null);
    private static DeviceSettingsPage? _live;
    private static bool _rgbScanned;

    private DeviceEntry? _device;
    private string? _tab;
    private LightingPage? _lighting;
    private MousePage? _mouse;

    public DeviceSettingsPage()
    {
        InitializeComponent();
    }

    // ---- opening ---------------------------------------------------------------------------------------

    /// <summary>Remembers what to show and returns the page type, for callers that navigate themselves (tray, quick panel).</summary>
    /// <param name="device">The device; null shows every lighting device ("lighting") or every mouse ("mouse").</param>
    /// <param name="tab">lighting, macros, battery, buttons, dpi, performance, parameters, or mouse (its first group).</param>
    public static Type Prepare(DeviceEntry? device, string? tab = null)
    {
        _pending = new Request(device?.Id, device, tab);
        // Already open (Navigate to the same page does nothing): switch it in place.
        if (_live is { IsLoaded: true } live) live.Dispatcher.BeginInvoke(() => _ = live.LoadAsync());
        return typeof(DeviceSettingsPage);
    }

    public static void Open(DeviceEntry? device, string? tab = null) => AppState.Current.Navigate(Prepare(device, tab));

    /// <summary>Settings for the first device with lighting, or every lighting device.</summary>
    public static Type PrepareLighting()
    {
        var device = AppState.Current.Devices.FirstOrDefault(d => d.Connected && DeviceLinks.LightingFor(d) != null);
        return Prepare(device, "lighting");
    }

    /// <summary>Settings of the first mouse Relay can configure, or the mouse picker.</summary>
    public static Type PrepareMouse()
    {
        var device = AppState.Current.Devices.FirstOrDefault(d => d.Connected && DeviceLinks.IsConfigurableMouse(d));
        return Prepare(device, "mouse");
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _live = this;
        await LoadAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_live, this)) _live = null;
    }

    private async Task LoadAsync()
    {
        var request = _pending;
        _device = request.DeviceId == null ? null
            : AppState.Current.Devices.FirstOrDefault(d => d.Id == request.DeviceId) ?? request.Device;
        ShowHeader(request.Tab);

        bool mouse = _device != null ? DeviceLinks.IsConfigurableMouse(_device) : request.Tab == "mouse";
        // The keyboard driver and OpenRGB are only scanned on demand; look once before deciding there is no lighting.
        if (_device != null && !mouse && !_rgbScanned && DeviceLinks.LightingFor(_device) == null)
        {
            Busy.Visibility = Visibility.Visible;
            try { await RgbService.Instance.RefreshAsync(AppState.Current.Settings.Lighting); }
            catch (Exception ex) { Log.Error("Lighting scan", ex); }
            finally { Busy.Visibility = Visibility.Collapsed; }
            _rgbScanned = true;
        }
        BuildTabs(request.Tab, mouse);
    }

    private void ShowHeader(string? tab)
    {
        if (_device != null)
        {
            HeaderIcon.Symbol = Enum.TryParse(_device.Icon, out SymbolRegular icon) ? icon : SymbolRegular.Apps24;
            HeaderName.Text = _device.Name;
            HeaderSubtitle.Text = string.Join(" · ", new[] { _device.Category, _device.Connection, _device.IsBatteryMonitored ? _device.BatteryText : "" }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        }
        else if (tab == "mouse")
        {
            HeaderIcon.Symbol = SymbolRegular.CursorClick24;
            HeaderName.Text = "Mouse settings";
            HeaderSubtitle.Text = "Settings stored in VXE / ATK mice (R1, R1 SE+, …) and other Compx-based mice";
        }
        else
        {
            HeaderIcon.Symbol = SymbolRegular.Lightbulb24;
            HeaderName.Text = "Lighting devices";
            HeaderSubtitle.Text = "Keyboards Relay drives itself, and mice, headsets and more through OpenRGB";
        }
    }

    // ---- tabs ------------------------------------------------------------------------------------------

    private void BuildTabs(string? wanted, bool mouse)
    {
        Tabs.Children.Clear();
        var tabs = new List<(string Key, string Title)>();
        IRgbDevice? rgb = _device != null ? DeviceLinks.LightingFor(_device) : null;
        bool lighting = _device == null ? wanted != "mouse" : rgb != null;
        if (lighting) tabs.Add(("lighting", "Lighting"));
        if (mouse)
        {
            tabs.Add(("buttons", "Buttons"));
            tabs.Add(("dpi", "DPI and LED"));
            tabs.Add(("performance", "Performance"));
            tabs.Add(("parameters", "Parameters"));
        }
        if (mouse || _device?.Category == "Keyboard") tabs.Add(("macros", "Macros"));
        if (_device != null && WantsEstimate(_device)) tabs.Add(("battery", "Battery"));

        // A fresh device: fresh embedded pages, locked to it.
        LightingFrame.Content = null;
        MouseFrame.Content = null;
        MacroFrame.Content = null;
        _lighting = null;
        _mouse = null;
        if (lighting) _lighting = new LightingPage { Embedded = true, LockedDeviceId = rgb?.Id };
        if (mouse)
        {
            _mouse = new MousePage
            {
                Embedded = true,
                LockedMouseId = _device != null ? $"compx:{_device.Vid:X4}:{_device.Pid:X4}" : null,
            };
        }

        NothingPanel.Visibility = tabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tabs.Visibility = tabs.Count > 1 || tabs.Any(t => t.Key == "macros") ? Visibility.Visible : Visibility.Collapsed;
        if (tabs.Count == 0)
        {
            LightingFrame.Visibility = MouseFrame.Visibility = MacroFrame.Visibility = BatteryPanel.Visibility = Visibility.Collapsed;
            NothingInfo.Message = NothingMessage();
            return;
        }

        string first = wanted == "mouse" ? "buttons" : wanted ?? "";
        if (!tabs.Any(t => t.Key == first)) first = tabs[0].Key;
        foreach (var (key, title) in tabs)
        {
            var item = new RadioButton
            {
                Content = title,
                Tag = key,
                GroupName = "DeviceSettingsTabs",
                Style = (Style)FindResource("PivotItem"),
                IsChecked = key == first,
            };
            item.Checked += (_, _) => ShowTab(key);
            Tabs.Children.Add(item);
        }
        ShowTab(first);
    }

    private void ShowTab(string key)
    {
        _tab = key;
        bool light = key == "lighting", battery = key == "battery";
        LightingFrame.Visibility = light ? Visibility.Visible : Visibility.Collapsed;
        bool macros = key == "macros";
        MacroFrame.Visibility = macros ? Visibility.Visible : Visibility.Collapsed;
        MouseFrame.Visibility = light || battery || macros ? Visibility.Collapsed : Visibility.Visible;
        BatteryPanel.Visibility = battery ? Visibility.Visible : Visibility.Collapsed;
        if (macros)
        {
            if (MacroFrame.Content == null) MacroFrame.Navigate(new MacrosPage());
        }
        else if (battery) ShowEstimate();
        else if (light)
        {
            if (_lighting != null && LightingFrame.Content == null) LightingFrame.Navigate(_lighting);
        }
        else if (_mouse != null)
        {
            _mouse.ShowSection(key);
            if (MouseFrame.Content == null) MouseFrame.Navigate(_mouse);
        }
    }

    // ---- battery estimate --------------------------------------------------------------------------

    private bool _loadingEstimate;

    /// <summary>A USB device without a measured battery level that could run on a battery.</summary>
    private static bool WantsEstimate(DeviceEntry d)
    {
        if (d.Vid < 0) return false;
        bool measured = d.IsBatteryMonitored && !d.BatterySource.StartsWith("Estimated", StringComparison.OrdinalIgnoreCase) && d.Percent >= 0;
        if (measured) return false;
        if (BatteryEstimates.Get(d.Vid, d.Pid) != null) return true;
        if (KnownDevices.Match(d.Vid, d.Pid, d.ProductString)?.BatteryHours != null) return true;
        return d.Category is "Headset" or "Mouse" or "Gamepad" || d.Connection.Contains("2.4", StringComparison.Ordinal) ||
               d.Connection.Contains("receiver", StringComparison.OrdinalIgnoreCase);
    }

    private static int NativeKind(string category) => category switch
    {
        "Mouse" => 1, "Headset" => 2, "Keyboard" => 3, "Gamepad" or "Controller" => 4, _ => 0,
    };

    private void ShowEstimate()
    {
        if (_device == null) return;
        _loadingEstimate = true;
        var known = KnownDevices.Match(_device.Vid, _device.Pid, _device.ProductString);
        var c = BatteryEstimates.Get(_device.Vid, _device.Pid);
        EstimateSwitch.IsChecked = c?.Enabled == true;
        EstimatePausedSwitch.IsChecked = c?.Paused == true;
        HoursBox.Value = c is { Hours: > 0 } ? c.Hours : known?.BatteryHours ?? 20;
        AutoChargeBox.Value = c?.AutoChargeHours ?? 0;
        HoursHint.Text = known?.BatteryHours is { } h
            ? Loc.F("The manufacturer's figure: {0} h for {1}.", h, known.Model)
            : Loc.T("The manufacturer's figure (see the manual or the box).");
        UpdateEstimateStatus(c);
        _loadingEstimate = false;
    }

    private void UpdateEstimateStatus(BatteryEstimates.Config? c)
    {
        bool on = c?.Enabled == true;
        HoursBox.IsEnabled = AutoChargeBox.IsEnabled = ChargedButton.IsEnabled = EstimatePausedSwitch.IsEnabled = on;
        EstimateStatus.Text = !on
            ? Loc.T("Switch the estimate on after charging the device fully.")
            : Loc.F("About {0}% left: {1:0.#} h of {2:0.#} h used since the last full charge.", c!.Percent, c.UsedHours, c.Hours) + (c.Paused ? " · Paused" : " · Receiver time, not measured usage");
    }

    private void Estimate_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingEstimate || _device == null) return;
        var c = BatteryEstimates.Get(_device.Vid, _device.Pid) ?? new BatteryEstimates.Config { Vid = _device.Vid, Pid = _device.Pid };
        c.Enabled = EstimateSwitch.IsChecked == true;
        c.Paused = EstimatePausedSwitch.IsChecked == true;
        c.Name = _device.Name;
        c.Kind = NativeKind(_device.Category);
        c.Hours = HoursBox.Value is { } h && h > 0 ? h : c.Hours;
        c.AutoChargeHours = (int)Math.Round(AutoChargeBox.Value ?? 0);
        BatteryEstimates.Save(c);
        UpdateEstimateStatus(BatteryEstimates.Get(_device.Vid, _device.Pid));
        _ = AppState.Current.RefreshNowAsync();
    }

    private void EstimateNumber_Changed(object sender, NumberBoxValueChangedEventArgs e) => Estimate_Changed(sender, e);

    private async void Charged_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        BatteryEstimates.MarkCharged(_device.Vid, _device.Pid);
        await AppState.Current.RefreshNowAsync();
        UpdateEstimateStatus(BatteryEstimates.Get(_device.Vid, _device.Pid));
        EstimateStatus.Text = "Marked fully charged. Resume the estimate when you start using the headset.";
    }

    private string NothingMessage()
    {
        var d = _device;
        if (d == null) return "";
        if (d.Vid==0x3554 && d.Pid==0xFA09 && d.Category=="Keyboard")
            return "No compatible standard F75 configuration reply was received. Wake the keyboard in 2.4 GHz mode, release all keys, close AULA Hub and OpenRGB, then press Look again. If it still fails, use wired USB mode. This receiver ID is shared by other keyboards; writes require the F75 model response.";
        string kind = d.Category.ToLowerInvariant();
        string openRgb = $"OpenRGB: {RgbService.Instance.OpenRgbStatus}.";
        return kind switch
        {
            "keyboard" => "Relay found no lighting control for this keyboard. Connect it with its USB cable (wired mode), close its own lighting app and press Look again. " +
                          "Other brands work through OpenRGB with its SDK server switched on. " + openRgb,
            "mouse" => "Relay can change the settings of VXE / ATK Dragonfly R1 and other Compx-based mice. For other mice, lighting works through OpenRGB with its SDK server switched on, and macros work with any mouse. " + openRgb,
            "headset" => "Headset lighting works through OpenRGB with its SDK server switched on (start OpenRGB, then press Look again). " + openRgb,
            _ => "Lighting for this device works through OpenRGB when OpenRGB supports it: start OpenRGB with its SDK server switched on, then press Look again. " + openRgb,
        };
    }

    // ---- buttons ---------------------------------------------------------------------------------------

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_device != null) DevicesPage.PendingSelection = _device.Id;
        AppState.Current.Navigate(typeof(DevicesPage));
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        Busy.Visibility = Visibility.Visible;
        try
        {
            await RgbService.Instance.RefreshAsync(AppState.Current.Settings.Lighting);
            if (_device != null && DeviceLinks.IsConfigurableMouse(_device)) await MouseService.Instance.RefreshAsync();
        }
        catch (Exception ex) { Log.Error("Device settings rescan", ex); }
        finally { Busy.Visibility = Visibility.Collapsed; }
        _rgbScanned = true;
        _pending = new Request(_device?.Id, _device, _tab);
        await LoadAsync();
    }

    private void Diagnostics_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(DiagnosticsPage));

    private void AllLighting_Click(object sender, RoutedEventArgs e)
    {
        _pending = new Request(null, null, "lighting");
        _ = LoadAsync();
    }
}
