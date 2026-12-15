using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Relay.Desktop.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Relay.Desktop.Views;

public partial class TaskbarPage : Page
{
    private bool _loading = true;

    public TaskbarPage()
    {
        InitializeComponent();
    }

    private void Tracking(object sender, RoutedEventArgs e) => AppState.Current.Navigate(SettingsPage.BatteryPage());
    private void Alerts(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(FlyoutsPage));
    private void Preview(object sender, RoutedEventArgs e) => Shell.ShellHost.Instance.ToggleBattery();

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        BatteryStyle.SelectedIndex = Math.Clamp(TaskbarSettings.Get("BatteryStyle", 0), 0, 6);
        var groups = new[] { AppearanceOptions, VisibilityOptions, PositionOptions, DiscoveryOptions };
        foreach (var check in groups.SelectMany(group => group.Children.OfType<CheckBox>()))
        {
            string key = (string)check.Tag;
            check.IsChecked = TaskbarSettings.Flag(key, key is "ShowPercent" or "CompactRings" or "DimSleeping" or "HideEmpty" or "ReadGenericHid");
        }
        WidgetSwitch.IsChecked = TaskbarSettings.ShowOnTaskbar;
        HideSwitch.IsChecked = TaskbarSettings.HideLastKnown;
        OffsetSlider.Value = TaskbarSettings.Offset;
        PlateSwitch.IsChecked = TaskbarSettings.BackgroundPlate;
        PlateColour.SelectedIndex = Math.Clamp(TaskbarSettings.Get("PlateColour", 0), 0, 4);
        PlateOpacity.Value = TaskbarSettings.Get("PlateOpacity", 95);
        PlateRadius.Value = TaskbarSettings.Get("PlateRadius", 6);
        UpdatePlateLabels();
        _loading = false;
        ClockTime.Text = DateTime.Now.ToString("t");
        ClockDate.Text = DateTime.Now.ToString("d");
        SafeInfo.IsOpen = AppState.Current.Snapshot?.TaskbarMode == "safe";
        UpdatePreview();
        BuildDeviceToggles();
    }

    private void StyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        TaskbarSettings.Set("BatteryStyle", BatteryStyle.SelectedIndex);
        TaskbarSettings.Commit();
        UpdatePreview();
    }

    private void OptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox { Tag: string key } option) return;
        TaskbarSettings.Set(key, option.IsChecked == true ? 1 : 0);
        TaskbarSettings.Commit();
        if (key is "ReadGenericHid" or "SystemBattery") MonitorBridge.RequestRefresh();
        UpdatePreview();
    }

    private void UpdatePlateLabels()
    {
        PlateSample.Background = TaskbarSettings.PlateBrush(PlateSwitch.IsChecked == true,
            PlateColour.SelectedIndex, (int)PlateOpacity.Value);
        PlateSample.CornerRadius = new CornerRadius(PlateRadius.Value);
        PlateSampleText.Foreground = TaskbarSettings.PlateText(PlateSwitch.IsChecked == true,
            PlateColour.SelectedIndex, (int)PlateOpacity.Value);
        OpacityLabel.Text = $"{Loc.T("Opacity")} · {PlateOpacity.Value:0}%";
        RadiusLabel.Text = $"{Loc.T("Corner radius")} · {PlateRadius.Value:0} px";
    }

    private void PlateChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdatePlateLabels();
        TaskbarSettings.BackgroundPlate = PlateSwitch.IsChecked == true;
        TaskbarSettings.Set("PlateColour", PlateColour.SelectedIndex);
        TaskbarSettings.Set("PlateOpacity", (int)PlateOpacity.Value);
        TaskbarSettings.Set("PlateRadius", (int)PlateRadius.Value);
        TaskbarSettings.Commit();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        string suffix = TaskbarSettings.Flag("ShowPercent", true) ? "%" : "";
        string Sample(int level) => BatteryStyle.SelectedIndex switch
        {
            1 or 5 => level < 50 ? "▰▱▱" : "▰▰▰",
            2 => level < 50 ? "◔" : "◕",
            3 => level + suffix + "  ▰▰▱",
            _ => level + suffix
        };
        MicPreview.Visibility = TaskbarSettings.Flag("WidgetMic", true) ? Visibility.Visible : Visibility.Collapsed;
        OutputPreview.Visibility = TaskbarSettings.Flag("WidgetOutput", true) ? Visibility.Visible : Visibility.Collapsed;
        CapHeadset.Visibility = CapMouse.Visibility = BatteryStyle.SelectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
        SampleMouse.Visibility = SampleHeadset.Visibility = BatteryStyle.SelectedIndex == 6 ? Visibility.Collapsed : Visibility.Visible;
        SampleHeadset.Text = Sample(30);
        SampleMouse.Text = Sample(93);
        bool plate = TaskbarSettings.BackgroundPlate;
        int colour = TaskbarSettings.Get("PlateColour", 0), opacity = TaskbarSettings.Get("PlateOpacity", 95);
        PreviewPlate.Background = TaskbarSettings.PlateBrush(plate, colour, opacity);
        PreviewPlate.CornerRadius = new CornerRadius(Math.Clamp(TaskbarSettings.Get("PlateRadius", 6), 0, 16));
        SampleHeadset.Foreground = SampleMouse.Foreground = TaskbarSettings.PlateText(plate, colour, opacity);
        OffsetText.Text = OffsetSlider.Value <= 0 ? "Right next to it" : $"{OffsetSlider.Value:0} px gap";
        PreviewPlate.Margin = new Thickness(0, 0, 12 + OffsetSlider.Value / 3, 0);
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        TaskbarSettings.ShowOnTaskbar = WidgetSwitch.IsChecked == true;
        TaskbarSettings.HideLastKnown = HideSwitch.IsChecked == true;
        TaskbarSettings.Commit();
        SafeInfo.IsOpen = false;
        UpdatePreview();
    }

    private void Offset_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsLoaded) return;
        TaskbarSettings.Offset = (int)OffsetSlider.Value;
        TaskbarSettings.Commit();
        UpdatePreview();
    }

    private void BuildDeviceToggles()
    {
        DeviceToggles.Children.Clear();
        var hidden = TaskbarSettings.Hidden();
        var devices = AppState.Current.Devices.Where(d => d.IsBatteryMonitored).ToList();
        NoDevices.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in devices)
        {
            var toggle = new ToggleSwitch { IsChecked = !hidden.Contains(d.HardwareKey), Tag = d.HardwareKey };
            toggle.Checked += DeviceToggle_Changed;
            toggle.Unchecked += DeviceToggle_Changed;
            var card = new CardControl
            {
                Margin = new Thickness(0, 0, 0, 4),
                Icon = new SymbolIcon { Symbol = Enum.TryParse(d.Icon, out SymbolRegular s) ? s : SymbolRegular.Apps24 },
                Header = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = d.Name, Style = (Style)FindResource("CardTitle") },
                        new TextBlock { Text = $"{d.Connection} · {d.BatteryText}", Style = (Style)FindResource("CardDescription") },
                    },
                },
                Content = toggle,
            };
            DeviceToggles.Children.Add(card);
        }
    }

    private void DeviceToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: string key } t) return;
        TaskbarSettings.SetVisible(key, t.IsChecked == true);
    }
}
