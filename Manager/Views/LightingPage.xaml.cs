using Relay.Manager.Rgb.Aula;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Relay.Manager.Rgb;
using Relay.Manager.Rgb.EVision;
using Relay.Manager.Rgb.Layouts;
using Relay.Manager.Rgb.OpenRgb;
using Relay.Manager.Services;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Relay.Manager.Views;

public partial class LightingPage : Page
{
    /// <summary>Device to select when the page opens (set by the Devices page).</summary>
    public static string? PendingDeviceId { get; set; }
    /// <summary>Shown inside a device's settings: no page title.</summary>
    public bool Embedded { get; set; }
    /// <summary>The lighting device this page edits; null lets the user pick any.</summary>
    public string? LockedDeviceId { get; set; }

    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _liveKeysTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private IRgbDevice? _device;
    private LightingState _state = new();
    private Dictionary<string, RgbColor> _perKey = new(StringComparer.Ordinal);
    private bool _loading;
    private bool _previewingKeys;
    private bool _scanned;

    // Calibration
    private int _calSlot = -1;
    private Dictionary<string, int>? _calMap;
    private readonly Stack<(int Slot, string? Code)> _calHistory = new();

    public LightingPage()
    {
        InitializeComponent();
        _liveTimer.Tick += async (_, _) => { _liveTimer.Stop(); await ApplyAsync(quiet: true); };
        _liveKeysTimer.Tick += async (_, _) => { _liveKeysTimer.Stop(); await SendKeysAsync(persist: false, quiet: true); };
    }

    // ---- page lifetime ---------------------------------------------------------------------------------

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        RgbService.Instance.DevicesChanged += OnDevicesChanged;
        if (Embedded)
        {
            HeaderText.Visibility = Visibility.Collapsed;
            HeaderRow.Margin = new Thickness(0, 0, 0, 8);
            DeviceCombo.Visibility = LockedDeviceId != null ? Visibility.Collapsed : Visibility.Visible;
        }
        var settings = AppState.Current.Settings.Lighting;
        _loading = true;
        OpenRgbSwitch.IsChecked = settings.OpenRgbEnabled;
        OpenRgbHost.Text = settings.OpenRgbHost;
        OpenRgbPort.Text = settings.OpenRgbPort.ToString();
        RestoreSwitch.IsChecked = settings.RestoreOnStart;
        _loading = false;
        RefreshScenes();
        PopulateDevices();
        if (!_scanned && RgbService.Instance.Devices.Count == 0) await RescanAsync();
        _scanned = true;
    }

    private async void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        RgbService.Instance.DevicesChanged -= OnDevicesChanged;
        if (_calSlot >= 0) await FinishCalibrationAsync(save: true);
        if (_previewingKeys) await StopPreviewAsync();
    }

    private void OnDevicesChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(PopulateDevices);

    private async Task RescanAsync()
    {
        Busy.Visibility = Visibility.Visible;
        RescanButton.IsEnabled = false;
        try { await RgbService.Instance.RefreshAsync(AppState.Current.Settings.Lighting); }
        finally
        {
            Busy.Visibility = Visibility.Collapsed;
            RescanButton.IsEnabled = true;
        }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await RescanAsync();

    private void PopulateDevices()
    {
        var devices = RgbService.Instance.Devices;
        string? keep = LockedDeviceId ?? PendingDeviceId ?? _device?.Id;
        PendingDeviceId = null;
        _loading = true;
        DeviceCombo.ItemsSource = devices.ToList();
        _loading = false;
        OpenRgbStatus.Text = RgbService.Instance.OpenRgbStatus;
        // Keyboards Relay recognises but does not drive itself yet (AULA, ...): say how to control them today.
        var present = AppState.Current.Snapshot?.HidDevices.Select(h => (h.Vid, h.Pid)) ?? Enumerable.Empty<(int, int)>();
        var others = KeyboardCatalog.PresentButNotNative(present)
            .Where(f => f.Support == KeyboardSupport.BatteryOnly || !devices.Any(d => d is Rgb.OpenRgb.OpenRgbDevice && d.Kind == RgbDeviceKind.Keyboard))
            .ToList();
        OtherKeyboardsInfo.IsOpen = others.Count > 0;
        if (others.Count > 0)
        {
            OtherKeyboardsInfo.Title = others[0].Name;
            OtherKeyboardsInfo.Message = string.Join(" ", others.Select(f => f.Hint));
        }
        EmptyInfo.IsOpen = devices.Count == 0;
        if (devices.Count == 0)
        {
            EmptyInfo.Message = $"{RgbService.Instance.NativeStatus}. Plug your keyboard in with its USB cable (wired mode) and close its own lighting app, " +
                                $"then press Rescan. Mice and other brands appear when OpenRGB runs with its SDK server ({RgbService.Instance.OpenRgbStatus}).";
            Body.Visibility = Visibility.Collapsed;
            _device = null;
            return;
        }
        var pick = devices.FirstOrDefault(d => d.Id == keep);
        if (pick == null && LockedDeviceId != null)
        {
            // This device's lighting is not reachable right now (unplugged, its own app holds it, OpenRGB closed).
            EmptyInfo.IsOpen = true;
            EmptyInfo.Title = "Lighting not reachable right now";
            EmptyInfo.Message = "Plug the device in (keyboards: with the USB cable) and close its own lighting app, then press Rescan. " +
                                $"Devices driven through OpenRGB need OpenRGB running with its SDK server ({RgbService.Instance.OpenRgbStatus}).";
            Body.Visibility = Visibility.Collapsed;
            _device = null;
            return;
        }
        pick ??= devices.FirstOrDefault(d => d is EVisionKeyboard) ?? devices[0];
        if (!ReferenceEquals(DeviceCombo.SelectedItem, pick)) DeviceCombo.SelectedItem = pick;
        else _ = SelectDeviceAsync(pick);
    }

    private async void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DeviceCombo.SelectedItem is not IRgbDevice d) return;
        await SelectDeviceAsync(d);
    }

    // ---- device selection ------------------------------------------------------------------------------

    private async Task SelectDeviceAsync(IRgbDevice d)
    {
        if (_calSlot >= 0) await FinishCalibrationAsync(save: true);
        if (_previewingKeys) await StopPreviewAsync();
        _device = d;
        Body.Visibility = Visibility.Visible;
        var caps = d.Capabilities;

        DeviceName.Text = d.Name;
        DeviceIcon.Symbol = d.Kind switch
        {
            RgbDeviceKind.Mouse => SymbolRegular.Cursor24,
            RgbDeviceKind.Headset => SymbolRegular.Headset24,
            RgbDeviceKind.Gamepad => SymbolRegular.Games24,
            RgbDeviceKind.Keyboard => SymbolRegular.Keyboard24,
            _ => SymbolRegular.Lightbulb24,
        };
        SourceText.Text = $"{d.Vendor} · {d.Source}";
        AulaOptionsPanel.Visibility = d is AulaKeyboard ? Visibility.Visible : Visibility.Collapsed;
        AulaApplyOptions.IsEnabled = false;
        AulaOptionsStatus.Text = "Read settings first.";
        AulaSleep.ItemsSource = Enumerable.Range(2, 39).Select(i => i / 2.0).ToArray();
        UpdateConfidence();
        DiagnosticsText.Text = d.Diagnostics;

        // Effects
        EffectList.Children.Clear();
        foreach (var mode in d.Modes)
        {
            var tile = new RadioButton
            {
                GroupName = "effects",
                Template = (ControlTemplate)FindResource("EffectTile"),
                DataContext = mode,
                Tag = mode,
                Width = 118,
                Height = 84,
                Margin = new Thickness(0, 0, 8, 8),
                ToolTip = mode.Description,
            };
            tile.Checked += Effect_Checked;
            EffectList.Children.Add(tile);
        }

        BrightnessSlider.Maximum = Math.Max(1, caps.BrightnessMax);
        BrightnessSlider.TickFrequency = caps.BrightnessMax > 10 ? 5 : 1;
        SpeedSlider.Maximum = Math.Max(1, caps.SpeedMax);
        SpeedSlider.TickFrequency = caps.SpeedMax > 10 ? 5 : 1;
        ProfileCard.Visibility = caps.ProfileCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _loading = true;
        ProfileCombo.ItemsSource = Enumerable.Range(1, Math.Max(0, caps.ProfileCount)).Select(i => $"Profile {i}").ToList();
        _loading = false;

        // Per-key surface
        Board.Layout = d.Layout;
        Board.Visibility = d.Layout != null ? Visibility.Visible : Visibility.Collapsed;
        LedList.Visibility = d.Layout == null && caps.PerKey ? Visibility.Visible : Visibility.Collapsed;
        PerKeySection.Visibility = caps.PerKey ? Visibility.Visible : Visibility.Collapsed;
        PreviewKeysButton.Visibility = caps.LiveDirect ? Visibility.Visible : Visibility.Collapsed;
        SaveKeysButton.Content = d.Confidence == ProtocolConfidence.External ? "Apply to device" : "Save to keyboard";
        CalibrationSection.Visibility = d.Layout != null && caps.LiveDirect ? Visibility.Visible : Visibility.Collapsed;
        PaintSwitch.IsChecked = false;
        Board.CanPaint = false;
        UpdateCalibrationSummary();

        // State: what we applied last time, then the device's own answer when it can tell us.
        _state = LightingActions.CurrentOrDefault(d);
        var saved = AppState.Current.Settings.Lighting.Saved.TryGetValue(d.Id, out var s) ? s : null;
        _perKey = saved?.PerKeyColors() ?? new Dictionary<string, RgbColor>(StringComparer.Ordinal);
        PushStateToControls();
        if (caps.CanReadState) await ReadFromDeviceAsync(quiet: true);
    }

    private void UpdateConfidence()
    {
        if (_device == null) return;
        bool writable = LightingActions.CanWrite(_device);
        ConfidenceText.Text = LightingActions.ConfidenceText(_device);
        ConfidenceIcon.Symbol = _device.Confidence == ProtocolConfidence.Unverified && !writable ? SymbolRegular.Warning24 : SymbolRegular.CheckmarkCircle24;
        UnverifiedInfo.IsOpen = _device.Confidence == ProtocolConfidence.Unverified;
        ExperimentalCard.Visibility = _device.Confidence == ProtocolConfidence.Unverified ? Visibility.Visible : Visibility.Collapsed;
        _loading = true;
        ExperimentalSwitch.IsChecked = AppState.Current.Settings.Lighting.ExperimentalDevices.Contains(_device.Id);
        _loading = false;
        ReadButton.IsEnabled = _device.Capabilities.CanReadState;
        UnverifiedInfo.Message = _device is AulaKeyboard { Wireless:true } ? "Experimental F75 2.4 GHz configuration. Interrupted radio writes can corrupt settings or stop typing. Use USB for safer persistent writes. Close AULA Hub and OpenRGB; release all keys." : _device is AulaKeyboard ? "The wired configuration answered, but firmware variants differ. Only enable if this is your standard AULA F75. Close AULA Hub and OpenRGB. This transport uses wired writes only; no firmware commands." : "This keyboard did not answer the read-only probe. Close other utilities before enabling experimental control.";
        ExperimentalDescription.Text = _device is AulaKeyboard { Wireless:true } ? "Allow persistent 2.4 GHz configuration at your own risk. No firmware or reset commands; checked acknowledgements and read-back." : _device is AulaKeyboard ? "Allow explicit wired F75 settings writes with read-back verification. Hardware testing is still required." : "Allow legacy eVision commands for this keyboard.";
        foreach (var c in new UIElement[] { ApplyButton, ApplyAllButton, SaveKeysButton, PreviewKeysButton, LiveSwitch, CalStart })
            c.IsEnabled = writable;
        if (_device is AulaKeyboard) { LiveSwitch.IsChecked = false; LiveSwitch.IsEnabled = false; }
        ApplyHint.Text = writable
            ? _device.Confidence == ProtocolConfidence.External
                ? "Changes go through OpenRGB."
                : "Effects are stored in the keyboard and keep working without Relay; Fn shortcuts still change them."
            : "Writing is disabled until the keyboard is verified or experimental control is turned on.";
    }

    // ---- state <-> controls ------------------------------------------------------------------------

    private RgbMode? CurrentMode => _device?.Modes.FirstOrDefault(m => m.Value == _state.ModeValue);

    private void PushStateToControls()
    {
        if (_device == null) return;
        _loading = true;
        try
        {
            if (CurrentMode == null && _device.Modes.Count > 0) _state.ModeValue = (LightingActions.StaticMode(_device) ?? _device.Modes[0]).Value;
            foreach (RadioButton tile in EffectList.Children)
                tile.IsChecked = tile.Tag is RgbMode m && m.Value == _state.ModeValue;
            Picker.SelectedColor = ThemeService.ToMedia(_state.Color);
            RandomSwitch.IsChecked = _state.RandomColor;
            BrightnessSlider.Value = Math.Clamp(_state.Brightness, 0, (int)BrightnessSlider.Maximum);
            SpeedSlider.Value = Math.Clamp(_state.Speed, 0, (int)SpeedSlider.Maximum);
            if (ProfileCard.Visibility == Visibility.Visible)
                ProfileCombo.SelectedIndex = _state.Profile >= 0 && _state.Profile < ProfileCombo.Items.Count
                    ? _state.Profile
                    : _device is EVisionKeyboard kb ? kb.CurrentProfile : 0;
        }
        finally
        {
            _loading = false;
        }
        UpdateModeControls();
        UpdatePreview();
    }

    private void UpdateModeControls()
    {
        var mode = CurrentMode;
        if (mode == null) return;
        EffectDescription.Text = mode.Description;
        bool color = mode.Has(RgbModeFlags.ModeColor);
        ColorCard.Visibility = color || mode.Has(RgbModeFlags.PerKey) ? Visibility.Visible : Visibility.Collapsed;
        RandomRow.Visibility = mode.Has(RgbModeFlags.RandomColor) ? Visibility.Visible : Visibility.Collapsed;
        Picker.IsEnabled = !(_state.RandomColor && mode.Has(RgbModeFlags.RandomColor));
        BrightnessCard.Visibility = mode.Has(RgbModeFlags.Brightness) ? Visibility.Visible : Visibility.Collapsed;
        SpeedCard.Visibility = mode.Has(RgbModeFlags.Speed) ? Visibility.Visible : Visibility.Collapsed;
        bool lr = mode.Has(RgbModeFlags.DirectionLeftRight), ud = mode.Has(RgbModeFlags.DirectionUpDown);
        DirectionCard.Visibility = lr || ud ? Visibility.Visible : Visibility.Collapsed;
        _loading = true;
        DirectionCombo.ItemsSource = ud ? new[] { "Up", "Down" } : new[] { "Left", "Right" };
        DirectionCombo.SelectedIndex = (int)_state.Direction;
        _loading = false;
        int bmax = _device?.Capabilities.BrightnessMax ?? 4;
        BrightnessText.Text = _state.Brightness <= 0 ? "Off" : bmax == 100 ? $"{_state.Brightness}%" : $"Level {_state.Brightness} of {bmax}";
        int smax = _device?.Capabilities.SpeedMax ?? 5;
        SpeedText.Text = smax == 100 ? $"{_state.Speed}%" : $"Level {_state.Speed} of {smax}";
    }

    private void PullControlsToState()
    {
        _state.Color = ThemeService.FromMedia(Picker.SelectedColor);
        _state.RandomColor = RandomSwitch.IsChecked == true;
        _state.Brightness = (int)Math.Round(BrightnessSlider.Value);
        _state.Speed = (int)Math.Round(SpeedSlider.Value);
        _state.Direction = DirectionCombo.SelectedIndex == 1 ? RgbDirection.RightOrDown : RgbDirection.LeftOrUp;
        if (ProfileCard.Visibility == Visibility.Visible && ProfileCombo.SelectedIndex >= 0) _state.Profile = ProfileCombo.SelectedIndex;
    }

    private void OnUserChange()
    {
        if (_loading || _device == null) return;
        PullControlsToState();
        UpdateModeControls();
        UpdatePreview();
        if (LiveSwitch.IsChecked == true && LightingActions.CanWrite(_device) && CurrentMode?.Has(RgbModeFlags.PerKey) != true)
        {
            _liveTimer.Stop();
            _liveTimer.Start();
        }
    }

    private void Effect_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: RgbMode m }) return;
        _state.ModeValue = m.Value;
        OnUserChange();
    }

    private void Picker_ColorChanged(object? sender, Color e)
    {
        OnUserChange();
    }

    private void Control_Changed(object sender, RoutedEventArgs e) => OnUserChange();
    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => OnUserChange();
    private void Combo_Changed(object sender, SelectionChangedEventArgs e) => OnUserChange();

    private void Live_Changed(object sender, RoutedEventArgs e)
    {
        if (LiveSwitch.IsChecked == true) AppState.Current.Notify("Live mode", "Changes are sent to the device as you make them.");
    }

    // ---- preview -----------------------------------------------------------------------------------------

    private void UpdatePreview()
    {
        if (_device == null) return;
        var mode = CurrentMode;
        int bmax = Math.Max(1, _device.Capabilities.BrightnessMax);
        double level = mode?.Has(RgbModeFlags.Brightness) == true ? Math.Clamp(_state.Brightness / (double)bmax, 0, 1) : 1;
        if (level > 0) level = 0.25 + 0.75 * level;
        bool perKey = (mode != null && mode.Has(RgbModeFlags.PerKey) && !mode.Has(RgbModeFlags.ModeColor)) || PaintSwitch.IsChecked == true;

        Board.Colors.Clear();
        if (_device.Layout != null)
        {
            double width = _device.Layout.Width;
            foreach (var k in _device.Layout.Keys)
            {
                RgbColor c;
                if (perKey) c = _perKey.TryGetValue(k.Code, out var pk) ? pk : RgbColor.Black;
                else if (_state.RandomColor || mode?.Has(RgbModeFlags.ModeColor) != true) c = RgbColor.FromHsv((k.X + k.W / 2) / width * 330, 1, 1);
                else c = _state.Color;
                if (!perKey) c = RgbColor.Lerp(RgbColor.Black, c, level);
                Board.Colors[k.Code] = ThemeService.ToMedia(c);
            }
            Board.Highlight = null;
            Board.InvalidateVisual();
        }
        else if (_device.Capabilities.PerKey)
        {
            RenderLedList();
        }
        PreviewHint.Text = PaintSwitch.IsChecked == true
            ? "Painting: click or drag over keys with the colour picker's colour."
            : perKey ? "Your per-key colours." : "Preview of the selected effect (animated effects run on the device).";
    }

    private void RenderLedList()
    {
        LedList.Items.Clear();
        if (_device == null) return;
        var names = _device is OpenRgbDevice o ? o.LedNames : Array.Empty<string>();
        for (int i = 0; i < _device.Capabilities.LedSlots; i++)
        {
            string code = "led:" + i;
            var c = _perKey.TryGetValue(code, out var pk) ? pk : RgbColor.Black;
            var chip = new Button
            {
                Tag = code,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(8, 4, 8, 4),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush(ThemeService.ToMedia(c)) },
                        new TextBlock { Text = i < names.Count ? names[i] : $"LED {i + 1}" },
                    },
                },
            };
            chip.Click += (_, _) => PaintKey(code);
            LedList.Items.Add(chip);
        }
    }

    // ---- reading / applying ------------------------------------------------------------------------------

    private async void Read_Click(object sender, RoutedEventArgs e) => await ReadFromDeviceAsync(quiet: false);

    private async Task ReadFromDeviceAsync(bool quiet)
    {
        if (_device == null) return;
        var device = _device;
        try
        {
            var read = await RgbService.Instance.RunAsync(device, d => d.ReadState());
            if (read == null || !ReferenceEquals(device, _device)) return;
            _state = read;
            if (device is AulaKeyboard aula && read.ModeValue == 32)
            {
                var colors = await RgbService.Instance.RunAsync(aula, _ => aula.ReadColors());
                if (!ReferenceEquals(device, _device)) return;
                _perKey = colors;
            }
            PushStateToControls();
            if (!quiet) AppState.Current.Notify("Read from device", CurrentMode?.Name ?? "Effect");
        }
        catch (Exception ex)
        {
            if (!quiet) AppState.Current.Notify(device.Name, ex.Message, isError: true);
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        PullControlsToState();
        var mode = CurrentMode;
        if (mode != null && mode.Has(RgbModeFlags.PerKey) && !mode.Has(RgbModeFlags.ModeColor))
            await SendKeysAsync(persist: true, quiet: false);
        else
            await ApplyAsync(quiet: false);
    }

    private async Task ApplyAsync(bool quiet)
    {
        if (_device == null) return;
        var device = _device;
        var state = _state.Clone();
        if (!LightingActions.CanWrite(device))
        {
            AppState.Current.Notify(device.Name, "Writing is disabled for this unverified keyboard.", isError: true);
            return;
        }
        try
        {
            await RgbService.Instance.RunAsync(device, d => d.Apply(state));
            LightingActions.Remember(device, state);
            if (!quiet) AppState.Current.Notify("Applied", $"{CurrentMode?.Name} on {device.Name}");
        }
        catch (Exception ex)
        {
            AppState.Current.Notify(device.Name, ex.Message, isError: true);
        }
    }

    private async void ApplyAll_Click(object sender, RoutedEventArgs e)
    {
        PullControlsToState();
        int n = await LightingActions.QuickColorAllAsync(_state.Color);
        AppState.Current.Notify("Lighting", $"Colour applied to {n} device{(n == 1 ? "" : "s")}");
        if (_device != null) _state = LightingActions.CurrentOrDefault(_device);
        PushStateToControls();
    }

    // ---- per-key painting --------------------------------------------------------------------------------

    private void Paint_Changed(object sender, RoutedEventArgs e)
    {
        Board.CanPaint = PaintSwitch.IsChecked == true;
        UpdatePreview();
    }

    private void Board_KeyPainted(object? sender, string code)
    {
        if (_calSlot >= 0) { AssignCalibration(code); return; }
        if (PaintSwitch.IsChecked != true) return;
        PaintKey(code);
    }

    private void PaintKey(string code)
    {
        _perKey[code] = ThemeService.FromMedia(Picker.SelectedColor);
        UpdatePreview();
        ScheduleLiveKeys();
    }

    private void ScheduleLiveKeys()
    {
        if (!_previewingKeys) return;
        _liveKeysTimer.Stop();
        _liveKeysTimer.Start();
    }

    private IEnumerable<string> AllCodes() =>
        _device?.Layout != null ? _device.Layout.Keys.Select(k => k.Code)
        : Enumerable.Range(0, _device?.Capabilities.LedSlots ?? 0).Select(i => "led:" + i);

    private void BeginPreset()
    {
        PaintSwitch.IsChecked = true;
    }

    private void FillAll_Click(object sender, RoutedEventArgs e)
    {
        BeginPreset();
        var c = ThemeService.FromMedia(Picker.SelectedColor);
        foreach (var code in AllCodes()) _perKey[code] = c;
        UpdatePreview();
        ScheduleLiveKeys();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        BeginPreset();
        _perKey.Clear();
        UpdatePreview();
        ScheduleLiveKeys();
    }

    private void Gradient_Click(object sender, RoutedEventArgs e)
    {
        BeginPreset();
        var a = ThemeService.FromMedia(Picker.SelectedColor);
        var (h, s, v) = a.ToHsv();
        var b = RgbColor.FromHsv(h + 150, Math.Max(0.6, s), Math.Max(0.6, v));
        Spread((x, _) => RgbColor.Lerp(a, b, x));
    }

    private void Rainbow_Click(object sender, RoutedEventArgs e)
    {
        BeginPreset();
        Spread((x, _) => RgbColor.FromHsv(x * 330, 1, 1));
    }

    private void Rows_Click(object sender, RoutedEventArgs e)
    {
        BeginPreset();
        Spread((_, y) => RgbColor.FromHsv(y * 300, 1, 1));
    }

    /// <summary>Colours every key from its relative position (0..1 across, 0..1 down).</summary>
    private void Spread(Func<double, double, RgbColor> f)
    {
        if (_device?.Layout is { } layout)
        {
            foreach (var k in layout.Keys)
                _perKey[k.Code] = f((k.X + k.W / 2) / layout.Width, (k.Y + k.H / 2) / layout.Height);
        }
        else
        {
            var codes = AllCodes().ToList();
            for (int i = 0; i < codes.Count; i++) _perKey[codes[i]] = f(codes.Count <= 1 ? 0 : i / (double)(codes.Count - 1), 0);
        }
        UpdatePreview();
        ScheduleLiveKeys();
    }

    private void Wasd_Click(object sender, RoutedEventArgs e)
    {
        BeginPreset();
        var accent = ThemeService.FromMedia(Picker.SelectedColor);
        var dim = RgbColor.Lerp(RgbColor.Black, accent, 0.18);
        var highlight = new HashSet<string> { "W", "A", "S", "D", "Up", "Down", "Left", "Right", "Space", "LShift", "LCtrl", "Esc", "Q", "E", "R" };
        foreach (var code in AllCodes()) _perKey[code] = highlight.Contains(code) ? accent : dim;
        UpdatePreview();
        ScheduleLiveKeys();
    }

    private async void SaveKeys_Click(object sender, RoutedEventArgs e) => await SendKeysAsync(persist: true, quiet: false);

    private async Task SendKeysAsync(bool persist, bool quiet)
    {
        if (_device == null) return;
        var device = _device;
        if (!LightingActions.CanWrite(device))
        {
            AppState.Current.Notify(device.Name, "Writing is disabled for this unverified keyboard.", isError: true);
            return;
        }
        PullControlsToState();
        AppState.Current.Settings.Lighting.Calibrations.TryGetValue(device.Id, out var calibration);
        var slots = RgbService.ToSlots(device, _perKey, calibration);
        var state = _state.Clone();
        try
        {
            await RgbService.Instance.RunAsync(device, d => d.SetPerKey(slots, state, persist));
            if (persist)
            {
                var custom = device.Modes.FirstOrDefault(m => m.Has(RgbModeFlags.PerKey) && m.Has(RgbModeFlags.Persistent))
                             ?? device.Modes.FirstOrDefault(m => m.Has(RgbModeFlags.PerKey));
                if (custom != null) state.ModeValue = custom.Value;
                LightingActions.Remember(device, state, _perKey, perKeyActive: true);
                _previewingKeys = false;
                StopPreviewButton.Visibility = Visibility.Collapsed;
                _state = state;
                PushStateToControls();
                if (!quiet) AppState.Current.Notify("Per-key colours saved", device.Name);
            }
        }
        catch (Exception ex)
        {
            AppState.Current.Notify(device.Name, ex.Message, isError: true);
        }
    }

    private async void PreviewKeys_Click(object sender, RoutedEventArgs e)
    {
        _previewingKeys = true;
        StopPreviewButton.Visibility = Visibility.Visible;
        await SendKeysAsync(persist: false, quiet: true);
        AppState.Current.Notify("Previewing", "Your painting is shown on the keyboard until you stop the preview or save.");
    }

    private async void StopPreview_Click(object sender, RoutedEventArgs e) => await StopPreviewAsync();

    private async Task StopPreviewAsync()
    {
        _previewingKeys = false;
        _liveKeysTimer.Stop();
        StopPreviewButton.Visibility = Visibility.Collapsed;
        if (_device == null) return;
        try { await RgbService.Instance.RunAsync(_device, d => d.EndTemporary()); }
        catch (Exception) { /* the keyboard returns to its stored effect on replug anyway */ }
    }

    // ---- calibration -------------------------------------------------------------------------------------

    private void UpdateCalibrationSummary()
    {
        if (_device == null) return;
        bool has = AppState.Current.Settings.Lighting.Calibrations.TryGetValue(_device.Id, out var map) && map.Count > 0;
        CalibrationSummary.Text = has ? $"{map!.Count} keys matched by you" : "Using the default guess for this firmware";
    }

    private async void CalStart_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        if (_previewingKeys) await StopPreviewAsync();
        AppState.Current.Settings.Lighting.Calibrations.TryGetValue(_device.Id, out var existing);
        _calMap = existing != null ? new Dictionary<string, int>(existing) : new Dictionary<string, int>();
        _calHistory.Clear();
        _calSlot = 0;
        CalStart.IsEnabled = false;
        CalSkip.IsEnabled = CalFinish.IsEnabled = true;
        CalBack.IsEnabled = false;
        await ShowCalibrationSlotAsync();
    }

    private async Task ShowCalibrationSlotAsync()
    {
        if (_device == null || _calSlot < 0) return;
        int total = _device.Capabilities.LedSlots;
        if (_calSlot >= total) { await FinishCalibrationAsync(save: true); return; }
        string? mapped = _calMap!.FirstOrDefault(p => p.Value == _calSlot).Key;
        CalibrationStatus.Text = $"LED {_calSlot + 1} of {total} is lit white on the keyboard. Click that key on the picture" +
                                 (mapped != null ? $" (currently: {mapped})" : "") + ", or press Skip if nothing lit up.";
        Board.Highlight = mapped;
        Board.InvalidateVisual();
        try { await RgbService.Instance.RunAsync(_device, d => d.Identify(_calSlot, RgbColor.White)); }
        catch (Exception ex) { CalibrationStatus.Text = "The keyboard did not accept the test light: " + ex.Message; }
    }

    private async void AssignCalibration(string code)
    {
        if (_calMap == null) return;
        foreach (var stale in _calMap.Where(p => p.Value == _calSlot).Select(p => p.Key).ToList()) _calMap.Remove(stale);
        _calHistory.Push((_calSlot, code));
        _calMap[code] = _calSlot;
        _calSlot++;
        CalBack.IsEnabled = true;
        await ShowCalibrationSlotAsync();
    }

    private async void CalSkip_Click(object sender, RoutedEventArgs e)
    {
        if (_calSlot < 0) return;
        _calHistory.Push((_calSlot, null));
        _calSlot++;
        CalBack.IsEnabled = true;
        await ShowCalibrationSlotAsync();
    }

    private async void CalBack_Click(object sender, RoutedEventArgs e)
    {
        if (_calHistory.Count == 0 || _calMap == null) return;
        var (slot, code) = _calHistory.Pop();
        if (code != null && _calMap.TryGetValue(code, out int s) && s == slot) _calMap.Remove(code);
        _calSlot = slot;
        CalBack.IsEnabled = _calHistory.Count > 0;
        await ShowCalibrationSlotAsync();
    }

    private async void CalFinish_Click(object sender, RoutedEventArgs e) => await FinishCalibrationAsync(save: true);

    private async Task FinishCalibrationAsync(bool save)
    {
        if (_device == null || _calSlot < 0) return;
        var device = _device;
        _calSlot = -1;
        if (save && _calMap is { Count: > 0 })
        {
            AppState.Current.Settings.Lighting.Calibrations[device.Id] = _calMap;
            AppState.Current.Save();
            AppState.Current.Notify("Key positions saved", $"{_calMap.Count} keys matched");
        }
        _calMap = null;
        CalibrationStatus.Text = "";
        CalStart.IsEnabled = LightingActions.CanWrite(device);
        CalSkip.IsEnabled = CalFinish.IsEnabled = CalBack.IsEnabled = false;
        Board.Highlight = null;
        UpdateCalibrationSummary();
        UpdatePreview();
        try { await RgbService.Instance.RunAsync(device, d => d.EndTemporary()); }
        catch (Exception) { }
    }

    private void CalReset_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        AppState.Current.Settings.Lighting.Calibrations.Remove(_device.Id);
        AppState.Current.Save();
        UpdateCalibrationSummary();
        AppState.Current.Notify("Key positions reset", "Using the default guess again.");
    }

    // ---- experimental, scenes, restore, OpenRGB, diagnostics ---------------------------------------------

    private async void AulaRead_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not AulaKeyboard kb) return;
        AulaApplyOptions.IsEnabled = false;
        try {
            var v = await RgbService.Instance.RunAsync(kb, _ => kb.ReadOptions());
            if (!ReferenceEquals(_device,kb)) return;
            AulaSide.SelectedIndex = v[0] <= 3 ? v[0] : -1;
            AulaKnob.SelectedIndex = v[1] <= 1 ? v[1] : -1;
            AulaOs.SelectedIndex = v[2] <= 2 ? v[2] : -1;
            AulaSleep.SelectedItem = v[3] / 2.0;
            AulaWinLock.IsChecked = v[4] == 1;
            AulaApplyOptions.IsEnabled = LightingActions.CanWrite(kb) && v[4] <= 1;
            AulaOptionsStatus.Text = "Current settings read from keyboard.";
        } catch (Exception ex) { AulaOptionsStatus.Text = ex.Message; }
    }
    private async void AulaApply_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not AulaKeyboard kb || !LightingActions.CanWrite(kb) || AulaSleep.SelectedItem is not double minutes) return;
        int side = AulaSide.SelectedIndex, knob = AulaKnob.SelectedIndex, os = AulaOs.SelectedIndex;
        bool locked = AulaWinLock.IsChecked == true;
        AulaApplyOptions.IsEnabled = false;
        try { await RgbService.Instance.RunAsync(kb, _ => kb.ApplyOptions(side,knob,os,(int)(minutes*2),locked)); AulaOptionsStatus.Text = "Settings written and read back successfully."; }
        catch (Exception ex) { AulaOptionsStatus.Text = ex.Message; }
        // Require a new read before another write.
    }

    private async void Experimental_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _device == null) return;
        var list = AppState.Current.Settings.Lighting.ExperimentalDevices;
        list.Remove(_device.Id);
        if (ExperimentalSwitch.IsChecked == true && _device is AulaKeyboard { Wireless:true } &&
            System.Windows.MessageBox.Show("Confirm this is your standard AULA F75, not an F75 MAX/F87/F99. Wireless writes are experimental and can corrupt the keyboard if interrupted. USB is safer. Enable wireless configuration anyway?", "Experimental AULA wireless configuration", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            _loading=true; ExperimentalSwitch.IsChecked=false; _loading=false;
        }
        if (ExperimentalSwitch.IsChecked == true) list.Add(_device.Id);
        AppState.Current.Save();
        PendingDeviceId = _device.Id;
        await RescanAsync(); // re-open the keyboard with the new permission
    }

    private void RefreshScenes()
    {
        SceneCombo.ItemsSource = AppState.Current.Settings.Lighting.Scenes.Keys.OrderBy(k => k).ToList();
    }

    private void SceneSave_Click(object sender, RoutedEventArgs e)
    {
        string name = (SceneCombo.Text ?? "").Trim();
        if (name.Length == 0) { AppState.Current.Notify("Scenes", "Type a name for the scene first.", isError: true); return; }
        var lighting = AppState.Current.Settings.Lighting;
        lighting.Scenes[name] = lighting.Saved.ToDictionary(p => p.Key, p => p.Value);
        AppState.Current.Save();
        RefreshScenes();
        SceneCombo.Text = name;
        AppState.Current.Notify("Scene saved", $"{name} · {lighting.Saved.Count} device(s)");
    }

    private async void SceneApply_Click(object sender, RoutedEventArgs e)
    {
        string name = (SceneCombo.Text ?? "").Trim();
        var lighting = AppState.Current.Settings.Lighting;
        if (!lighting.Scenes.TryGetValue(name, out var scene)) return;
        int ok = 0;
        foreach (var device in RgbService.Instance.Devices.Where(LightingActions.CanWrite).ToList())
        {
            if (!scene.TryGetValue(device.Id, out var saved)) continue;
            try
            {
                var st = saved.ToState();
                if (saved.PerKeyActive && saved.PerKey.Count > 0)
                {
                    lighting.Calibrations.TryGetValue(device.Id, out var calibration);
                    var slots = RgbService.ToSlots(device, saved.PerKeyColors(), calibration);
                    await RgbService.Instance.RunAsync(device, d => d.SetPerKey(slots, st, persist: true));
                }
                else await RgbService.Instance.RunAsync(device, d => d.Apply(st));
                lighting.Saved[device.Id] = saved;
                ok++;
            }
            catch (Exception ex) { AppState.Current.Notify(device.Name, ex.Message, isError: true); }
        }
        AppState.Current.Save();
        AppState.Current.Notify("Scene applied", $"{name} · {ok} device(s)");
        if (_device != null) await SelectDeviceAsync(_device);
    }

    private void SceneDelete_Click(object sender, RoutedEventArgs e)
    {
        string name = (SceneCombo.Text ?? "").Trim();
        if (AppState.Current.Settings.Lighting.Scenes.Remove(name))
        {
            AppState.Current.Save();
            RefreshScenes();
            SceneCombo.Text = "";
        }
    }

    private void Restore_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppState.Current.Settings.Lighting.RestoreOnStart = RestoreSwitch.IsChecked == true;
        AppState.Current.Save();
    }

    private async void OpenRgb_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppState.Current.Settings.Lighting.OpenRgbEnabled = OpenRgbSwitch.IsChecked == true;
        AppState.Current.Save();
        await RescanAsync();
    }

    private async void OpenRgbConnect_Click(object sender, RoutedEventArgs e)
    {
        var lighting = AppState.Current.Settings.Lighting;
        lighting.OpenRgbHost = string.IsNullOrWhiteSpace(OpenRgbHost.Text) ? "127.0.0.1" : OpenRgbHost.Text.Trim();
        lighting.OpenRgbPort = int.TryParse(OpenRgbPort.Text, out int port) && port is > 0 and < 65536 ? port : OpenRgbProtocol.Port;
        lighting.OpenRgbEnabled = true;
        _loading = true;
        OpenRgbSwitch.IsChecked = true;
        _loading = false;
        AppState.Current.Save();
        await RescanAsync();
        OpenRgbStatus.Text = RgbService.Instance.OpenRgbStatus;
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(DiagnosticsText.Text)) return;
        Clipboard.SetText(DiagnosticsText.Text);
        AppState.Current.Notify("Copied", "Detection details are on the clipboard.");
    }
}
