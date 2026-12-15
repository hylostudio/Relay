using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Relay.Manager.Models;
using Relay.Manager.Rgb;
using Relay.Manager.Services;
using Relay.Manager.Views;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using MenuItem = Wpf.Ui.Controls.MenuItem;

namespace Relay.Manager.Shell;

/// <summary>A row in the storage list of the quick panel.</summary>
public sealed record DriveRow(string Title, int Percent, string Free, Brush Bar);

/// <summary>
/// The Windows 11-style quick panel that opens from the tray icon and the taskbar widget: devices,
/// now playing, memory / temp clean-up, keep awake, power plan and storage at a glance.
/// </summary>
public partial class QuickPanel : FluentWindow
{
    private static readonly string[] SwatchColors = { "#FF3B30", "#FF9500", "#FFD60A", "#34C759", "#0A84FF", "#7D5BFF", "#FF2D92", "#FFFFFF" };

    private readonly DispatcherTimer _timeline = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _hiddenAt = DateTime.MinValue;
    private bool _subscribed;

    public QuickPanel()
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.Backdrop(AppState.Current.Settings);
        if (!ThemeService.SystemBackdropSupported || WindowBackdropType == WindowBackdropType.None)
        {
            WindowBackdropType = WindowBackdropType.None;
            SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        }
        Swatches.ItemsSource = SwatchColors.Select(h => (Brush)new BrushConverter().ConvertFromString(h)!).ToList();
        _timeline.Tick += (_, _) => UpdateTimeline();
        var audioTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        audioTimer.Tick += (_, _) => RefreshAudio();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && (PanelLayout.Show("MicTile") || PanelLayout.Show("OutputTile"))) audioTimer.Start();
            else audioTimer.Stop();
        };
        SourceInitialized += (_, _) =>
        {
            var theme = ThemeService.Resolve(AppState.Current.Settings.Theme);
            WindowBackgroundManager.UpdateBackground(this, theme, WindowBackdropType);
        };
    }

    /// <summary>Opens the panel, or closes it when it is open (or was closed by this very click).</summary>
    private Native.RECT? _anchor;

    public void Toggle(Native.RECT? anchor = null)
    {
        if (IsVisible) { HidePanel(); return; }
        // A click on the tray icon first deactivates (and hides) the panel; don't reopen it right away.
        if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 350) return;
        ShowPanel(anchor);
    }

    /// <summary>Shows the panel by the notification area, or above <paramref name="anchor"/> (the music card).</summary>
    public void ShowPanel(Native.RECT? anchor = null)
    {
        WindowBackdropType = ThemeService.SystemBackdropSupported ? ThemeService.Backdrop(AppState.Current.Settings) : WindowBackdropType.None;
        if (WindowBackdropType == WindowBackdropType.None) SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        else ClearValue(BackgroundProperty);
        _anchor = anchor;
        Subscribe(true);
        ApplyLayout();
        RefreshAll();
        Opacity = 1;
        Root.Opacity = 0;
        if (!IsVisible) Show();
        UpdateMedia();
        Place();
        Activate();
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetForegroundWindow(hwnd);
        Focus();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
        _ = RefreshSlowPartsAsync();
    }

    public void HidePanel()
    {
        if (!IsVisible) return;
        _hiddenAt = DateTime.UtcNow;
        _timeline.Stop();
        Subscribe(false);
        Hide();
    }

    private void Subscribe(bool on)
    {
        if (on == _subscribed) return;
        _subscribed = on;
        if (on)
        {
            MediaService.Instance.Changed += OnMediaChanged;
            AppState.Current.DevicesUpdated += OnDevicesUpdated;
            ThemeService.ThemeChanged += OnThemeChanged;
        }
        else
        {
            MediaService.Instance.Changed -= OnMediaChanged;
            AppState.Current.DevicesUpdated -= OnDevicesUpdated;
            ThemeService.ThemeChanged -= OnThemeChanged;
        }
    }

    private void OnMediaChanged(object? sender, EventArgs e) => UpdateMedia();
    private void OnDevicesUpdated(object? sender, EventArgs e) => UpdateDevices();
    private void OnThemeChanged(object? sender, EventArgs e) =>
        WindowBackgroundManager.UpdateBackground(this, ThemeService.Resolve(AppState.Current.Settings.Theme), WindowBackdropType);

    private void Window_Deactivated(object? sender, EventArgs e) => HidePanel();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { HidePanel(); e.Handled = true; }
    }

    // ---- content ---------------------------------------------------------------------------

    private void ApplyLayout()
    {
        Tiles.Columns = AppState.Current.Settings.PanelColumns;
        Width = Tiles.Columns switch { 2 => 344, 4 => 484, _ => 408 };
        DevicesSection.Visibility = PanelLayout.Show("Devices") ? Visibility.Visible : Visibility.Collapsed;
        StorageTitle.Visibility = StorageCard.Visibility = PanelLayout.Show("Storage") ? Visibility.Visible : Visibility.Collapsed;
        foreach (FrameworkElement tile in Tiles.Children)
            tile.Visibility = PanelLayout.Show(tile.Name) ? Visibility.Visible : Visibility.Collapsed;
        RefreshAudio();
    }

    private void RefreshAudio()
    {
        void Read(bool capture, System.Windows.Controls.TextBlock value, UIElement tile)
        {
            if (tile.Visibility != Visibility.Visible) return;
            try
            {
                var channel = Services.Audio.CoreAudio.Endpoint(capture);
                tile.IsEnabled = channel != null;
                value.Text = channel == null ? Loc.T("Unavailable") : channel.Muted ? Loc.T("Muted") : $"{channel.Volume:P0}";
                value.ToolTip = channel?.Name;
            }
            catch (Exception ex) { tile.IsEnabled = false; value.Text = Loc.T("Unavailable"); Log.Error("Audio status", ex); }
        }
        Read(true, MicValue, MicTile);
        Read(false, OutputValue, OutputTile);
    }

    private void Mixer_Click(object sender, RoutedEventArgs e) => ShellHost.Instance.ToggleMixer();
    private void Mic_Click(object sender, RoutedEventArgs e) { ShellHost.ToggleMute(true); RefreshAudio(); }
    private void Output_Click(object sender, RoutedEventArgs e) { ShellHost.ToggleMute(false); RefreshAudio(); }

    private void DeviceHistory(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DeviceEntry device }) return;
        HidePanel();
        HistoryWindow.Open(device);
    }

    private void RefreshAll()
    {
        UpdateDevices();
        UpdateMedia();
        UpdateTiles();
        UpdateDrives(StorageMonitor.Instance.Drives);
    }

    private async Task RefreshSlowPartsAsync()
    {
        try
        {
            if (StorageMonitor.Instance.Drives.Count == 0 || StorageMonitor.Instance.Age > TimeSpan.FromMinutes(1))
            {
                await StorageMonitor.Instance.CheckAsync(notify: false);
                if (IsVisible) UpdateDrives(StorageMonitor.Instance.Drives);
            }
            if (PanelLayout.Show("TempTile") && !SystemActions.TempBusy && (TempTools.LastScan == null || DateTime.Now - TempTools.LastScan.At > TimeSpan.FromMinutes(5)))
            {
                TempValue.Text = "Checking…";
                await TempTools.ScanAsync(AppState.Current.Settings);
                if (IsVisible) UpdateTiles();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Quick panel refresh", ex);
        }
    }

    private void UpdateDevices()
    {
        var list = AppState.Current.PanelBatteries().ToList();
        DeviceList.ItemsSource = list;
        NoDevices.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTiles()
    {
        var s = AppState.Current.Settings;
        var mem = MemoryTools.Read();
        MemoryValue.Text = SystemActions.MemoryBusy ? "Cleaning…" : $"{mem.Percent}% in use";
        MemoryTile.IsEnabled = !SystemActions.MemoryBusy;

        var scan = TempTools.LastScan;
        TempValue.Text = SystemActions.TempBusy ? "Cleaning…" : scan == null ? "Not checked" : scan.Bytes > 0 ? Format.Bytes(scan.Bytes) : "Nothing to clean";
        TempTile.IsEnabled = !SystemActions.TempBusy;

        AwakeTile.IsChecked = PowerTools.KeepAwake;
        AwakeValue.Text = PowerTools.KeepAwake ? "On" : "Off";

        var active = PowerTools.Plans().FirstOrDefault(p => p.Active);
        PowerValue.Text = active?.Name ?? "Unavailable";
        PowerTile.IsEnabled = active != null;

        MusicTile.IsChecked = s.MediaCardOnTaskbar;
        MusicValue.Text = s.MediaCardOnTaskbar ? "On" : "Off";

        var lights = RgbService.Instance.Devices;
        LightingValue.Text = lights.Count == 0 ? "None found" : lights.Count == 1 ? lights[0].Name : $"{lights.Count} devices";
        ColorRow.Visibility = PanelLayout.Show("ColorRow") && lights.Any(LightingActions.CanWrite) ? Visibility.Visible : Visibility.Collapsed;

        int macros = s.Macros.Count(m => m.Enabled);
        MacroTile.IsChecked = s.MacrosEnabled && macros > 0;
        MacroValue.Text = s.Macros.Count == 0 ? "None yet" : !s.MacrosEnabled ? "Off" : $"{macros} on";
        var mouse = Mice.MouseService.Instance.Mice.FirstOrDefault(m => m.Settings != null);
        MouseValue.Text = mouse?.Settings is { } ms ? $"{ms.Dpi[ms.CurrentStage]} DPI" : "Settings";
    }

    private void UpdateDrives(IReadOnlyList<DriveStatus> drives)
    {
        var s = AppState.Current.Settings;
        Brush accent = TryBrush("AccentFillColorDefaultBrush") ?? Brushes.DodgerBlue;
        Brush caution = TryBrush("SystemFillColorCautionBrush") ?? Brushes.Orange;
        Brush critical = TryBrush("SystemFillColorCriticalBrush") ?? Brushes.Red;
        DriveList.ItemsSource = drives.Select(d =>
        {
            int threshold = StorageMonitor.SettingFor(s, d.Root).ThresholdPercent;
            var bar = d.Percent >= threshold ? critical : d.Percent >= threshold - 10 ? caution : accent;
            return new DriveRow(d.Title, d.Percent, $"{Format.Bytes(d.Free)} free", bar);
        }).ToList();
    }

    private Brush? TryBrush(string key) => TryFindResource(key) as Brush;

    private void UpdateMedia()
    {
        var m = PanelLayout.Show("MediaCard") ? MediaService.Instance.Current : null;
        MediaCard.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
        if (m == null) { _timeline.Stop(); return; }
        MediaTitle.Text = m.Title;
        MediaArtist.Text = m.Subtitle;
        MediaApp.Text = m.AppName;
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
        PlayButton.IsEnabled = m.CanPlayPause;
        PlayButton.Icon = new SymbolIcon(m.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24);
        MediaTimeline.Visibility = m.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimeline();
        if (m.IsPlaying && m.Duration > TimeSpan.Zero && IsVisible) _timeline.Start(); else _timeline.Stop();
    }

    private void UpdateTimeline()
    {
        var m = MediaService.Instance.Current;
        if (m == null || m.Duration <= TimeSpan.Zero) return;
        var pos = m.CurrentPosition;
        MediaPosition.Text = Clock(pos);
        MediaDuration.Text = Clock(m.Duration);
        MediaProgress.Value = m.Duration.TotalSeconds <= 0 ? 0 : pos.TotalSeconds / m.Duration.TotalSeconds;
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    /// <summary>Puts the panel above the notification area of the monitor the cursor is on.</summary>
    private void Place() => PanelPlacement.Place(this, _anchor);

    // ---- actions ---------------------------------------------------------------------------

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _ = AppState.Current.RefreshNowAsync();
        _ = RgbService.Instance.RefreshAsync(AppState.Current.Settings.Lighting);
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenPage(typeof(PanelPage));
    private void Open_Click(object sender, RoutedEventArgs e) => OpenPage(null);
    private void Lighting_Click(object sender, RoutedEventArgs e) => OpenPage(DeviceSettingsPage.PrepareLighting());
    private void Mouse_Click(object sender, RoutedEventArgs e) => OpenPage(DeviceSettingsPage.PrepareMouse());

    private void Macros_Click(object sender, RoutedEventArgs e)
    {
        var s = AppState.Current.Settings;
        s.MacrosEnabled = MacroTile.IsChecked == true;
        if (!s.MacrosEnabled) Services.Macros.MacroEngine.Instance.StopAll();
        AppState.Current.Save();
        Services.Macros.MacroEngine.Instance.Load(s.Macros, s.MacrosEnabled);
        UpdateTiles();
    }

    private void OpenPage(Type? page)
    {
        HidePanel();
        ShellHost.Instance.ShowManager(page);
    }

    private async void Memory_Click(object sender, RoutedEventArgs e)
    {
        var task = SystemActions.FreeMemoryAsync();
        UpdateTiles();
        await task;
        if (IsVisible) UpdateTiles();
    }

    private async void Temp_Click(object sender, RoutedEventArgs e)
    {
        var task = SystemActions.CleanTempAsync();
        UpdateTiles();
        await task;
        if (IsVisible) UpdateTiles();
    }

    private void Awake_Click(object sender, RoutedEventArgs e)
    {
        PowerTools.SetKeepAwake(AwakeTile.IsChecked == true);
        UpdateTiles();
    }

    private void Music_Click(object sender, RoutedEventArgs e)
    {
        var s = AppState.Current.Settings;
        s.MediaCardOnTaskbar = MusicTile.IsChecked == true;
        AppState.Current.Save();
        TaskbarMediaHost.Instance.Apply();
        UpdateTiles();
    }

    private void Power_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = PowerTile, Placement = PlacementMode.Bottom };
        foreach (var plan in PowerTools.Plans())
        {
            var item = new MenuItem { Header = plan.Name, IsCheckable = true, IsChecked = plan.Active };
            var id = plan.Id;
            item.Click += (_, _) =>
            {
                if (!PowerTools.Activate(id)) AppState.Current.Notify("Power plan", "Windows did not switch the plan.", isError: true);
                UpdateTiles();
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }

    private async void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SolidColorBrush brush }) return;
        var c = brush.Color;
        await LightingActions.QuickColorAllAsync(new RgbColor(c.R, c.G, c.B));
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.PreviousAsync();
    private void Play_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.PlayPauseAsync();
    private void Next_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.NextAsync();
}
