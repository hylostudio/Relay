using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Relay.Manager.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Relay.Manager.Views;

public partial class TaskbarPage : Page
{
    private bool _loading = true;

    public TaskbarPage()
    {
        InitializeComponent();
    }

    private void Tracking(object sender, RoutedEventArgs e) => AppState.Current.Navigate(SettingsPage.BatteryPage());
    private void Audio(object sender, RoutedEventArgs e) => AppState.Current.Navigate(SettingsPage.AudioPage());
    private void Alerts(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(FlyoutsPage));
    private void Preview(object sender, RoutedEventArgs e) => Shell.ShellHost.Instance.ToggleBattery();

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        BatteryStyle.SelectedIndex = Math.Clamp(TaskbarSettings.Get("BatteryStyle", 0), 0, 5);
        var groups = new[] { AudioOptions, AppearanceOptions, VisibilityOptions, DiscoveryOptions };
        foreach (var check in groups.SelectMany(group => group.Children.OfType<CheckBox>()))
        {
            string key = (string)check.Tag;
            check.IsChecked = TaskbarSettings.Flag(key, key is "WidgetMic" or "WidgetOutput" or "WidgetMixer" or "ShowPercent" or "CompactRings" or "DimSleeping" or "HideEmpty" or "ReadGenericHid");
        }
        WidgetSwitch.IsChecked = TaskbarSettings.ShowOnTaskbar;
        PlateSwitch.IsChecked = TaskbarSettings.BackgroundPlate;
        HideSwitch.IsChecked = TaskbarSettings.HideLastKnown;
        OffsetSlider.Value = TaskbarSettings.Offset;
        var s = AppState.Current.Settings;
        MediaSwitch.IsChecked = s.MediaCardOnTaskbar;
        MediaPositionBox.SelectedItem = MediaPositionBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.MediaCardPosition) ?? MediaPositionBox.Items[0];
        MediaOffsetSlider.Value = s.MediaCardOffset;
        MediaWidthSlider.Value = s.MediaCardWidth;
        MediaPausedCheck.IsChecked = s.MediaCardShowWhenPaused;
        MediaButtonsCheck.IsChecked = s.MediaCardButtons;
        UpdateMediaTexts();
        _loading = false;
        ClockTime.Text = DateTime.Now.ToString("t");
        ClockDate.Text = DateTime.Now.ToString("d");
        MonitorInfo.IsOpen = !MonitorBridge.IsRunning;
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
        if (key is "ReadGenericHid" or "ExtendedHid" or "SystemBattery") MonitorBridge.RequestRefresh();
        UpdatePreview();
    }

    private void UpdateMediaTexts()
    {
        MediaOffsetText.Text = $"Distance from the edge: {MediaOffsetSlider.Value:0} px";
        MediaWidthText.Text = $"Width: {MediaWidthSlider.Value:0} px";
    }

    private void SaveMedia()
    {
        var s = AppState.Current.Settings;
        s.MediaCardOnTaskbar = MediaSwitch.IsChecked == true;
        s.MediaCardShowWhenPaused = MediaPausedCheck.IsChecked == true;
        s.MediaCardButtons = MediaButtonsCheck.IsChecked == true;
        s.MediaCardOffset = (int)MediaOffsetSlider.Value;
        s.MediaCardWidth = (int)MediaWidthSlider.Value;
        if (MediaPositionBox.SelectedItem is ComboBoxItem { Tag: string pos }) s.MediaCardPosition = pos;
        AppState.Current.Save();
        Shell.TaskbarMediaHost.Instance.Apply();
    }

    private void Media_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveMedia();
    }

    private void MediaPosition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        SaveMedia();
    }

    private void MediaSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsLoaded) return;
        UpdateMediaTexts();
        SaveMedia();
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
        MixerPreview.Visibility = TaskbarSettings.Flag("WidgetMixer", true) ? Visibility.Visible : Visibility.Collapsed;
        SampleHeadset.Text = Sample(30);
        SampleMouse.Text = Sample(93);
        PreviewPlate.Background = PlateSwitch.IsChecked == true
            ? (Brush)FindResource("CardBackgroundFillColorDefaultBrush")
            : Brushes.Transparent;
        OffsetText.Text = OffsetSlider.Value <= 0 ? "Right next to it" : $"{OffsetSlider.Value:0} px gap";
        PreviewPlate.Margin = new Thickness(0, 0, 12 + OffsetSlider.Value / 3, 0);
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        TaskbarSettings.ShowOnTaskbar = WidgetSwitch.IsChecked == true;
        TaskbarSettings.BackgroundPlate = PlateSwitch.IsChecked == true;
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

    private async void RestartMonitor_Click(object sender, RoutedEventArgs e)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "Relay.Tray.exe");
        if (!File.Exists(exe)) { AppState.Current.Notify("Monitor", "Relay.Tray.exe was not found.", isError: true); return; }
        try
        {
            using (var quit = Process.Start(new ProcessStartInfo(exe, "--quit") { UseShellExecute = false, CreateNoWindow = true }))
                if (quit != null) await quit.WaitForExitAsync();
            MonitorBridge.EnsureMonitorStarted();
            await Task.Delay(1500);
            MonitorInfo.IsOpen = !MonitorBridge.IsRunning;
            AppState.Current.Notify("Monitor restarted", "The taskbar widget was recreated.");
        }
        catch (Exception ex)
        {
            AppState.Current.Notify("Monitor", ex.Message, isError: true);
        }
    }
}
