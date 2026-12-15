using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Relay.Desktop.Rgb;
using Relay.Desktop.Services;
using Relay.Desktop.Shell;
using Wpf.Ui.Controls;

namespace Relay.Desktop.Views;

public partial class HomePage : Page
{
    private static readonly string[] QuickSwatches = { "#FF3B30", "#FF9500", "#FFD60A", "#34C759", "#00C7BE", "#0A84FF", "#7D5BFF", "#FF2D92", "#FFFFFF" };

    private readonly DispatcherTimer _pc = new() { Interval = TimeSpan.FromSeconds(3) };

    public HomePage()
    {
        InitializeComponent();
        Swatches.ItemsSource = QuickSwatches.Select(h => (Brush)new BrushConverter().ConvertFromString(h)!).ToList();
        _pc.Tick += (_, _) => RenderPc();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        AppState.Current.DevicesUpdated += OnDevicesUpdated;
        AppState.Current.SnapshotRead += OnSnapshotRead;
        RgbService.Instance.DevicesChanged += OnLightingChanged;
        MediaService.Instance.Changed += OnMediaChanged;
        StorageMonitor.Instance.Updated += OnStorageUpdated;
        SystemActions.Changed += OnSystemActionsChanged;
        Render();
        RenderLighting();
        RenderMedia();
        RenderPc();
        UpdateService.Changed += ShowUpdate;
        ShowUpdate();
        _pc.Start();
        if (StorageMonitor.Instance.Age > TimeSpan.FromMinutes(2)) _ = StorageMonitor.Instance.CheckAsync(notify: false);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        UpdateService.Changed -= ShowUpdate;
        _pc.Stop();
        AppState.Current.DevicesUpdated -= OnDevicesUpdated;
        AppState.Current.SnapshotRead -= OnSnapshotRead;
        RgbService.Instance.DevicesChanged -= OnLightingChanged;
        MediaService.Instance.Changed -= OnMediaChanged;
        StorageMonitor.Instance.Updated -= OnStorageUpdated;
        SystemActions.Changed -= OnSystemActionsChanged;
    }

    private void OnDevicesUpdated(object? sender, EventArgs e) => Render();
    private void OnSnapshotRead(object? sender, EventArgs e) => RenderStatus();
    private void OnMediaChanged(object? sender, EventArgs e) => RenderMedia();
    private void OnStorageUpdated(object? sender, EventArgs e) => RenderPc();
    private void OnSystemActionsChanged(object? sender, EventArgs e) => RenderPc();

    private void RenderMedia()
    {
        var m = MediaService.Instance.Current;
        MediaButtons.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
        if (m == null)
        {
            MediaApp.Text = "";
            MediaTitle.Text = "Nothing is playing";
            MediaArtist.Text = "Play something in Spotify, a browser or Media Player.";
            MediaArt.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            MediaArtGlyph.Visibility = Visibility.Visible;
            return;
        }
        MediaApp.Text = m.AppName;
        MediaTitle.Text = m.Title;
        MediaArtist.Text = m.Subtitle;
        if (m.Art != null)
        {
            MediaArt.Background = new ImageBrush(m.Art) { Stretch = Stretch.UniformToFill };
            MediaArtGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            MediaArt.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            MediaArtGlyph.Visibility = Visibility.Visible;
        }
        PrevButton.IsEnabled = m.CanPrevious;
        NextButton.IsEnabled = m.CanNext;
        PlayButton.Icon = new SymbolIcon(m.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24);
    }

    private void RenderPc()
    {
        var mem = MemoryTools.Read();
        MemoryText.Text = $"{Format.Bytes(mem.Used)} of {Format.Bytes(mem.Total)} · {mem.Percent}%";
        MemoryBar.Value = mem.Percent;
        FreeMemoryButton.IsEnabled = !SystemActions.MemoryBusy;
        FreeMemoryButton.Content = SystemActions.MemoryBusy ? "Cleaning…" : "Free memory";
        CleanTempButton.IsEnabled = !SystemActions.TempBusy;
        CleanTempButton.Content = SystemActions.TempBusy ? "Cleaning…" : "Clean temp";

        string systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        var drive = StorageMonitor.Instance.Drives.FirstOrDefault(d => string.Equals(d.Root, systemRoot, StringComparison.OrdinalIgnoreCase))
                    ?? StorageMonitor.Instance.Drives.FirstOrDefault();
        if (drive == null)
        {
            SystemDriveText.Text = "Checking…";
            SystemDriveBar.Value = 0;
            return;
        }
        SystemDriveTitle.Text = drive.Title;
        SystemDriveText.Text = $"{Format.Bytes(drive.Free)} free · {drive.Percent}%";
        SystemDriveBar.Value = drive.Percent;
    }

    private void RenderStatus()
    {
        var state = AppState.Current;
        bool running = MonitorBridge.IsRunning;
        StatusLine.Text = running
            ? state.Updated is { } u ? $"Monitor active · updated {u.ToLocalTime():HH:mm:ss}" : "Monitor active · waiting for the first scan…"
            : "Monitor not running";
        MonitorInfo.IsOpen = !running;
    }
    private void OnLightingChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RenderLighting);

    private void Render()
    {
        var state = AppState.Current;
        var batteries = state.PanelBatteries().OrderBy(d => !d.Connected || d.Asleep)
            .ThenBy(d => d.Charging).ThenBy(d => d.ShownPercent < 0 ? 101 : d.ShownPercent).ToList();
        Tracking.Text = state.Settings.RecordHistory ? Loc.T("Select a device to see its readings") : Loc.T("Recording paused");
        BatteryList.ItemsSource = batteries;
        NoBatteries.Visibility = batteries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeviceCount.Text = state.Devices.Count(d => !d.IsCustom && d.Connected && !d.Asleep).ToString(CultureInfo.CurrentCulture);
        var settings = state.Settings;
        var policy = new AlertPolicy(settings.LowBatteryPercent, settings.SmartAlerts, settings.WarnAgain, settings.AlertLevels);
        BatteryCount.Text = batteries.Count(d => d.Connected && !d.Charging && !d.Asleep &&
            d.Percent >= 0 && d.Percent <= policy.Level(d.HardwareKey) && policy.Level(d.HardwareKey) > 0 &&
            !d.BatterySource.StartsWith("Estimated")).ToString(CultureInfo.CurrentCulture);

        SafeModeInfo.IsOpen = state.Snapshot?.TaskbarMode == "safe";
        RenderStatus();
    }

    private void RenderLighting()
    {
        var devices = RgbService.Instance.Devices;
        LightingCount.Text = devices.Count.ToString(CultureInfo.CurrentCulture);
        if (devices.Count == 0)
        {
            LightingTitle.Text = "No lighting devices found";
            LightingDetail.Text = $"{RgbService.Instance.NativeStatus}. For mice and other brands, run OpenRGB with its SDK server. ({RgbService.Instance.OpenRgbStatus})";
            QuickColors.Visibility = Visibility.Collapsed;
            return;
        }
        var kinds = devices.GroupBy(d => d.Kind).Select(g => g.Count() == 1 ? g.Key.ToString().ToLowerInvariant() : $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}s");
        LightingTitle.Text = "Lighting · " + string.Join(", ", kinds);
        LightingDetail.Text = "Effects, colours, brightness, per-key colours and on-board profiles";
        QuickColors.Visibility = devices.Any(LightingActions.CanWrite) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SolidColorBrush brush }) return;
        var c = brush.Color;
        int n = await LightingActions.QuickColorAllAsync(new RgbColor(c.R, c.G, c.B));
        if (n > 0) AppState.Current.Notify("Lighting", $"Colour applied to {n} device{(n == 1 ? "" : "s")}");
    }

    private void Device_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Models.DeviceEntry device }) HistoryWindow.Open(device);
    }

    private void ShowUpdate()
    {
        UpdateNotice.Visibility = UpdateService.Available != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateTitle.Text = $"Relay {UpdateService.Available} is available";
    }

    private void Update_Click(object sender, RoutedEventArgs e) => _ = UpdateService.Check(true);
    private void Mixer_Click(object sender, RoutedEventArgs e) => ShellHost.Instance.ToggleMixer();
    private void Mic_Click(object sender, RoutedEventArgs e) => ShellHost.ToggleMute(true);
    private void Output_Click(object sender, RoutedEventArgs e) => ShellHost.ToggleMute(false);
    private void Audio_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(SettingsPage.AudioPage());
    private void Panel_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(PanelPage));

    private void OpenLighting_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(DeviceSettingsPage.PrepareLighting());
    private void Taskbar_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(TaskbarPage));
    private void Flyouts_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(FlyoutsPage));
    private void Devices_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(DevicesPage));
    private void System_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(SystemPage));
    private void Mouse_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(DeviceSettingsPage.PrepareMouse());
    private void Macros_Click(object sender, RoutedEventArgs e) => AppState.Current.Navigate(typeof(MacrosPage));
    private void QuickPanel_Click(object sender, RoutedEventArgs e) => ShellHost.Instance.ShowPanel();
    private void FreeMemory_Click(object sender, RoutedEventArgs e) => _ = SystemActions.FreeMemoryAsync();
    private void CleanTemp_Click(object sender, RoutedEventArgs e) => _ = SystemActions.CleanTempAsync();
    private void Prev_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.PreviousAsync();
    private void Play_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.PlayPauseAsync();
    private void Next_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.NextAsync();

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await AppState.Current.RefreshNowAsync();
        await RgbService.Instance.RefreshAsync(AppState.Current.Settings.Lighting);
        AppState.Current.Notify("Devices refreshed", $"{AppState.Current.Devices.Count} devices");
    }
}
