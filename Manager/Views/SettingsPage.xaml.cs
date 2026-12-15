using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Relay.Manager.Rgb;
using Relay.Manager.Services;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;
using Button = System.Windows.Controls.Button;
using ThemeService = Relay.Manager.Services.ThemeService;

namespace Relay.Manager.Views;

public partial class SettingsPage : Page
{
    private static readonly string[] Accents =
    {
        "#0067C0", "#0078D4", "#3D5AFE", "#6B4CE6", "#8E44AD", "#C239B3", "#E3008C", "#D13438",
        "#E74856", "#F7630C", "#CA5010", "#FFB900", "#107C10", "#00B294", "#038387", "#00B7C3",
    };

    private static int? _requested;
    private static SettingsPage? _active;
    public static Type Experiments() => OpenSection(7);
    public static Type AudioPage() => OpenSection(3);
    public static Type ShortcutPage() => OpenSection(4);
    public static Type BatteryPage() => OpenSection(2);

    private static Type OpenSection(int index)
    {
        if (_active != null) _active.SelectCategory(index);
        else _requested = index;
        return typeof(SettingsPage);
    }

    private void ChooseCategory(object sender, RoutedEventArgs e) =>
        SelectCategory(int.Parse((string)((FrameworkElement)sender).Tag));

    private void SelectCategory(int index)
    {
        for (int i = 0; i < Sections.Children.Count; i++)
            Sections.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        foreach (Wpf.Ui.Controls.Button button in Categories.Children)
            button.Appearance = button.Tag as string == index.ToString() ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void NavigationChanged(object sender, RoutedEventArgs e)
    {
        AppState.Current.Settings.TopNavigation = TopSwitch.IsChecked == true;
        CompactSwitch.IsEnabled = !AppState.Current.Settings.TopNavigation;
        AppState.Current.Save();
        (Window.GetWindow(this) as MainWindow)?.ApplyNavigation();
    }

    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (var hex in Accents)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            var b = new Button
            {
                Width = 34, Height = 34, Margin = new Thickness(0, 0, 8, 8), Tag = hex, ToolTip = hex, Cursor = System.Windows.Input.Cursors.Hand,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Content = new Ellipse { Width = 28, Height = 28, Fill = brush },
            };
            b.Click += Accent_Click;
            AccentSwatches.Children.Add(b);
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _active = null;
        UpdateService.Changed -= UpdateText;
    }

    private void UpdateText()
    {
        var settings = AppState.Current.Settings;
        Interval.IsEnabled = InstallCheck.IsEnabled = settings.AutoUpdate;
        string time = settings.LastUpdateCheck is { } last ? $"Last checked {last.ToLocalTime():g}" : Loc.T("No checks yet");
        UpdateStatus.Text = string.IsNullOrEmpty(UpdateService.Status) ? time : UpdateService.Status + "  ·  " + time;
    }

    private void UpdateOptions(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var settings = AppState.Current.Settings;
        bool start = !settings.AutoUpdate && AutoUpdateCheck.IsChecked == true;
        settings.AutoUpdate = AutoUpdateCheck.IsChecked == true;
        settings.InstallUpdates = settings.AutoUpdate && InstallCheck.IsChecked == true;
        InstallCheck.IsChecked = settings.InstallUpdates;
        if (int.TryParse(TagOf(Interval), out int hours)) settings.UpdateIntervalHours = hours;
        AppState.Current.Save();
        UpdateService.Schedule(start);
        UpdateText();
    }

    private void HistoryChanged(object sender, RoutedEventArgs e)
    {
        AppState.Current.Settings.RecordHistory = RecordCheck.IsChecked == true;
        AppState.Current.Settings.ShowCardHistory = CardHistoryCheck.IsChecked == true;
        AppState.Current.Settings.ShowRuntime = RuntimeCheck.IsChecked == true;
        AppState.Current.Save();
    }

    private void ClearHistory(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show("Delete all saved battery readings on this PC?", "Relay",
            System.Windows.MessageBoxButton.YesNo, MessageBoxImage.Warning, System.Windows.MessageBoxResult.No)
            != System.Windows.MessageBoxResult.Yes) return;
        try { BatteryHistory.ClearAll(); AppState.Current.Reload(); }
        catch (Exception ex) { AppState.Current.Notify("Could not clear history", ex.Message, true); }
    }

    private void RestoreDevices(object sender, RoutedEventArgs e)
    {
        var state = AppState.Current;
        state.Settings.Forgotten.Clear();
        state.Save();
        TaskbarSettings.WriteProfile(state.Settings);
        RestoreButton.IsEnabled = false;
        state.Reload();
        _ = state.RefreshNowAsync();
    }

    private void Alerts(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(FlyoutsPage));
    private void Widget(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(TaskbarPage));
    private void OpenPanel(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(PanelPage));

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await UpdateService.Check(true);

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        AppState.Current.Settings.Language = code;
        AppState.Current.Save();
        RestartButton.Visibility = Visibility.Visible;
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe == null) return;
            // The new instance waits for this one to release the single-instance lock.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--restart") { UseShellExecute = true });
            (Application.Current.MainWindow as MainWindow)?.ExitManager();
        }
        catch (Exception ex) { Log.Error("Restart", ex); }
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        var s = AppState.Current.Settings;
        _loading = true;
        AutoUpdateCheck.IsChecked = s.AutoUpdate;
        InstallCheck.IsChecked = s.InstallUpdates;
        Select(Interval, s.UpdateIntervalHours.ToString());
        RecordCheck.IsChecked = s.RecordHistory;
        RuntimeCheck.IsChecked = s.ShowRuntime;
        CardHistoryCheck.IsChecked = s.ShowCardHistory;
        RestoreButton.IsEnabled = s.Forgotten.Count > 0;
        UpdateService.Changed += UpdateText;
        UpdateText();
        LanguageCombo.Items.Clear();
        foreach (var l in Loc.Languages)
            LanguageCombo.Items.Add(new ComboBoxItem { Content = l.Code == "" ? Loc.T(l.Name) : l.Name, Tag = l.Code });
        Select(LanguageCombo, s.Language ?? "");
        Select(ThemeCombo, s.Theme);
        Select(BackdropCombo, s.Backdrop);
        Select(QuickPanelMaterial, s.QuickPanelMaterial);
        Select(HistoryMaterial, s.HistoryMaterial);
        Smart.IsChecked = s.SmartAlerts;
        Extended.IsChecked = TaskbarSettings.Flag("ExtendedHid");
        PlateSwitch.IsChecked = TaskbarSettings.BackgroundPlate;
        PlateColour.SelectedIndex = Math.Clamp(TaskbarSettings.Get("PlateColour", 0), 0, 4);
        PlateOpacity.Value = TaskbarSettings.Get("PlateOpacity", 95);
        PlateRadius.Value = TaskbarSettings.Get("PlateRadius", 6);
        UpdatePlateLabels();
        Select(RefreshCombo, s.RefreshSeconds.ToString());
        SystemAccentSwitch.IsChecked = string.IsNullOrWhiteSpace(s.AccentColor);
        _active = this;
        TopSwitch.IsChecked = s.TopNavigation;
        CompactSwitch.IsEnabled = !s.TopNavigation;
        CompactSwitch.IsChecked = s.CompactNavigation;
        SelectCategory(_requested ?? 0);
        _requested = null;
        TraySwitch.IsChecked = s.CloseToTray;
        StartupSwitch.IsChecked = StartupManager.MonitorEnabled;
        TrayStartSwitch.IsChecked = StartupManager.ManagerEnabled;
        int poll = TaskbarSettings.PollSeconds;
        Select(PollCombo, (poll <= 30 ? 30 : poll <= 60 ? 60 : poll <= 120 ? 120 : 300).ToString());
        DataPath.Text = SettingsStore.DataDirectory;
        _loading = false;
        UpdateAccentText();
    }

    private static void Select(ComboBox combo, string tag) =>
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? combo.Items[0];

    private static string TagOf(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void UpdateAccentText()
    {
        var s = AppState.Current.Settings;
        AccentText.Text = string.IsNullOrWhiteSpace(s.AccentColor) ? "Matches your Windows accent colour" : $"Custom · {s.AccentColor}";
    }

    private void ExperimentalLighting(object sender, RoutedEventArgs e) =>
        AppState.Current.Navigate(DeviceSettingsPage.PrepareLighting());

    private void ExperimentChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender == Extended)
        {
            TaskbarSettings.Set("ExtendedHid", Extended.IsChecked == true ? 1 : 0);
            TaskbarSettings.Commit();
            MonitorBridge.RequestRefresh();
            return;
        }
        AppState.Current.Settings.SmartAlerts = Smart.IsChecked == true;
        AppState.Current.Save();
        Flyouts.FlyoutService.Instance.ApplySettings();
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
    }

    private void PanelChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        s.QuickPanelMaterial = TagOf(QuickPanelMaterial);
        s.HistoryMaterial = TagOf(HistoryMaterial);
        AppState.Current.Save();
        foreach (Window window in Application.Current.Windows)
        {
            if (window is Shell.QuickPanel panel) ThemeService.ApplyPanel(panel, s.QuickPanelMaterial);
            if (window is Shell.HistoryWindow chart) ThemeService.ApplyPanel(chart, s.HistoryMaterial);
        }
    }

    private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        s.Theme = TagOf(ThemeCombo);
        s.Backdrop = TagOf(BackdropCombo);
        AppState.Current.Save();
        ThemeService.Apply(s);
    }

    private void SystemAccent_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        if (SystemAccentSwitch.IsChecked == true) s.AccentColor = "";
        else if (string.IsNullOrWhiteSpace(s.AccentColor)) s.AccentColor = Accents[2];
        AppState.Current.Save();
        ThemeService.Apply(s);
        UpdateAccentText();
    }

    private void Accent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string hex }) return;
        var s = AppState.Current.Settings;
        s.AccentColor = hex;
        AppState.Current.Save();
        _loading = true;
        SystemAccentSwitch.IsChecked = false;
        _loading = false;
        ThemeService.Apply(s);
        UpdateAccentText();
    }

    private void Behaviour_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        s.CompactNavigation = CompactSwitch.IsChecked == true;
        s.CloseToTray = TraySwitch.IsChecked == true;
        if (int.TryParse(TagOf(RefreshCombo), out int seconds)) s.RefreshSeconds = seconds;
        AppState.Current.Save();
        AppState.Current.UpdateRefreshInterval();
    }

    private void Startup_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            StartupManager.SetMonitor(StartupSwitch.IsChecked == true);
            AppState.Current.Settings.StartWithWindows = StartupSwitch.IsChecked == true;
            AppState.Current.Save();
        }
        catch (Exception ex)
        {
            AppState.Current.Notify("Startup setting not changed", ex.Message, isError: true);
        }
    }

    private void TrayStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            bool on = TrayStartSwitch.IsChecked == true;
            StartupManager.SetManager(on);
            AppState.Current.Settings.RunInBackground = on;
            AppState.Current.Save();
        }
        catch (Exception ex)
        {
            AppState.Current.Notify("Startup setting not changed", ex.Message, isError: true);
        }
    }

    private void Poll_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !int.TryParse(TagOf(PollCombo), out int seconds)) return;
        TaskbarSettings.PollSeconds = seconds;
        AppState.Current.Settings.MonitorPollSeconds = seconds;
        AppState.Current.Save();
        TaskbarSettings.Commit();
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(Log.FilePath)) Log.Info("Log opened from Settings");
        try { Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { AppState.Current.Notify("Could not open the log", ex.Message, isError: true); }
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.DataDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", SettingsStore.DataDirectory) { UseShellExecute = true });
    }

    private async void ResetLighting_Click(object sender, RoutedEventArgs e)
    {
        var result = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions
        {
            Title = "Reset lighting memory?",
            Content = "Saved effects, scenes, key calibrations and experimental permissions are removed. The lighting stored inside your devices is not changed.",
            PrimaryButtonText = "Reset",
            CloseButtonText = "Cancel",
        });
        if (result != ContentDialogResult.Primary) return;
        var keep = AppState.Current.Settings.Lighting;
        AppState.Current.Settings.Lighting = new RgbSettings
        {
            OpenRgbEnabled = keep.OpenRgbEnabled, OpenRgbHost = keep.OpenRgbHost, OpenRgbPort = keep.OpenRgbPort,
        };
        AppState.Current.Save();
        await RgbService.Instance.RefreshAsync(AppState.Current.Settings.Lighting);
        AppState.Current.Notify("Lighting memory reset", "");
    }
}
