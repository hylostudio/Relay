using System.Windows;
using System.Windows.Controls;
using Relay.Manager.Flyouts;
using Relay.Manager.Services;
using Wpf.Ui.Controls;
using Relay.Manager.Shell;

namespace Relay.Manager.Views;

public partial class FlyoutsPage : Page
{
    private bool _loading = true;

    public FlyoutsPage()
    {
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        var s = AppState.Current.Settings;
        _loading = true;
        Repeat.IsChecked = s.WarnAgain;
        Charging.IsChecked = s.NotifyCharging;
        Full.IsChecked = s.NotifyFull;
        LockSwitch.IsChecked = s.LockKeyFlyouts;
        CapsCheck.IsChecked = s.LockKeyCaps;
        NumCheck.IsChecked = s.LockKeyNum;
        ScrollCheck.IsChecked = s.LockKeyScroll;
        DeviceSwitch.IsChecked = s.DeviceFlyouts;
        LowSwitch.IsChecked = s.LowBatteryFlyouts;
        OfflineSwitch.IsChecked = s.WirelessOfflineFlyouts;
        LowSlider.Value = Math.Clamp(s.LowBatteryPercent, 5, 40);
        DurationSlider.Value = Math.Clamp(s.FlyoutDurationMs, 800, 5000);
        FullscreenSwitch.IsChecked = s.FlyoutsHideInFullscreen;
        PositionCombo.SelectedItem = PositionCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.FlyoutPosition)
                                     ?? PositionCombo.Items[0];
        BackgroundSwitch.IsChecked = StartupManager.ManagerEnabled;
        _loading = false;
        UpdateTexts();
    }


    private void UpdateTexts()
    {
        var s = AppState.Current.Settings;
        LowText.Text = $"Warn at {s.LowBatteryPercent}% or less";
        DurationText.Text = $"{s.FlyoutDurationMs / 1000.0:0.0} seconds";
        Repeat.IsEnabled = s.SmartAlerts && s.LowBatteryFlyouts;
        bool anyOn = s.NotifyFull || s.NotifyCharging || s.LockKeyFlyouts || s.DeviceFlyouts || s.LowBatteryFlyouts;
        BackgroundInfo.IsOpen = anyOn && !StartupManager.ManagerEnabled;
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        s.WarnAgain = Repeat.IsChecked == true;
        s.NotifyCharging = Charging.IsChecked == true;
        s.NotifyFull = Full.IsChecked == true;
        s.LockKeyFlyouts = LockSwitch.IsChecked == true;
        s.LockKeyCaps = CapsCheck.IsChecked == true;
        s.LockKeyNum = NumCheck.IsChecked == true;
        s.LockKeyScroll = ScrollCheck.IsChecked == true;
        s.DeviceFlyouts = DeviceSwitch.IsChecked == true;
        s.LowBatteryFlyouts = LowSwitch.IsChecked == true;
        s.WirelessOfflineFlyouts = OfflineSwitch.IsChecked == true;
        s.FlyoutsHideInFullscreen = FullscreenSwitch.IsChecked == true;
        AppState.Current.Save();
        FlyoutService.Instance.ApplySettings();
        UpdateTexts();
    }

    private void Experiments(object sender, RoutedEventArgs e) => AppState.Current.Navigate(SettingsPage.Experiments());

    private void ResetLevels(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show("Remove all individual warning levels?", "Relay",
            System.Windows.MessageBoxButton.YesNo, MessageBoxImage.Question, System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes) return;
        AppState.Current.Settings.AlertLevels.Clear();
        AppState.Current.Save();
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        s.LowBatteryPercent = (int)LowSlider.Value;
        s.FlyoutDurationMs = (int)DurationSlider.Value;
        AppState.Current.Save();
        UpdateTexts();
    }

    private void Position_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PositionCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        AppState.Current.Settings.FlyoutPosition = tag;
        AppState.Current.Save();
    }

    private void Background_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = BackgroundSwitch.IsChecked == true;
        StartupManager.SetManager(on);
        AppState.Current.Settings.RunInBackground = on;
        AppState.Current.Save();
        UpdateTexts();
    }

    private void TestLock_Click(object sender, RoutedEventArgs e) =>
        FlyoutService.Instance.Show(SymbolRegular.LockClosed24, "Caps Lock", "", "On", null);

    private void TestDevice_Click(object sender, RoutedEventArgs e)
    {
        var d = AppState.Current.Devices.FirstOrDefault(x => x.IsBatteryMonitored);
        int pct = d?.ShownPercent ?? 82;
        FlyoutService.Instance.Show(SymbolRegular.PlugConnected24, d?.Name ?? "Wireless mouse", $"Connected · {pct}% battery", null, pct / 100.0);
    }


}
