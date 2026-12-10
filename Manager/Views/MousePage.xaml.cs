using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Relay.Manager.Controls;
using Relay.Manager.Mice;
using Relay.Manager.Mice.Compx;
using Relay.Manager.Rgb;
using Relay.Manager.Services;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Relay.Manager.Views;

public partial class MousePage : Page
{
    private static readonly string[] ButtonNames = { "Left button", "Right button", "Wheel click", "Back (side)", "Forward (side)", "DPI button" };

    /// <summary>Shown inside a device's settings: no page title, no mouse picker.</summary>
    public bool Embedded { get; set; }
    /// <summary>The mouse this page edits (compx:VVVV:PPPP); null lets the user pick.</summary>
    public string? LockedMouseId { get; set; }
    private string? _section;

    private CompxMouse? _mouse;
    private CompxSettings? _edit;
    private bool _loading, _busy;

    public MousePage()
    {
        InitializeComponent();
        foreach (var (code, hz) in CompxProtocol.Rates.OrderBy(r => r.Value))
            RateBox.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = code });
        for (int i = 1; i <= CompxProtocol.StageSlots; i++)
            StageCountBox.Items.Add(new ComboBoxItem { Content = i == 1 ? "1 stage" : $"{i} stages", Tag = i });
    }

    /// <summary>Shows one group like ATK Hub's tabs: "buttons", "dpi", "performance", "parameters" (null: all).</summary>
    public void ShowSection(string? section)
    {
        _section = section;
        bool all = section == null;
        ButtonsSection.Visibility = all || section == "buttons" ? Visibility.Visible : Visibility.Collapsed;
        DpiSection.Visibility = all || section == "dpi" ? Visibility.Visible : Visibility.Collapsed;
        PerformanceSection.Visibility = all || section == "performance" ? Visibility.Visible : Visibility.Collapsed;
        ParametersSection.Visibility = all || section == "parameters" ? Visibility.Visible : Visibility.Collapsed;
        // One group at a time: its header would just repeat the tab name.
        var header = all ? Visibility.Visible : Visibility.Collapsed;
        ButtonsHeader.Visibility = DpiHeader.Visibility = PerformanceHeader.Visibility = ParametersHeader.Visibility = header;
        DiagHeader.Visibility = DiagCard.Visibility = all || section == "parameters" ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (Embedded)
        {
            PageHeading.Visibility = Visibility.Collapsed;
            PageIntro.Visibility = Visibility.Collapsed;
            DeviceCard.Margin = new Thickness(0);
        }
        ShowSection(_section);
        MouseService.Instance.Changed += OnMiceChanged;
        if (MouseService.Instance.Mice.Count == 0) await ScanAsync();
        else ShowDevices();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => MouseService.Instance.Changed -= OnMiceChanged;

    private void OnMiceChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ShowDevices);

    private async Task ScanAsync()
    {
        DeviceTitle.Text = "Looking for mice…";
        await MouseService.Instance.RefreshAsync();
    }

    private void ShowDevices()
    {
        var mice = MouseService.Instance.Mice;
        _loading = true;
        DeviceBox.ItemsSource = mice;
        DeviceBox.Visibility = mice.Count > 1 && LockedMouseId == null ? Visibility.Visible : Visibility.Collapsed;
        DeviceBox.SelectedItem = LockedMouseId != null
            ? mice.FirstOrDefault(m => m.Id == LockedMouseId)
            : mice.FirstOrDefault(m => m.Id == _mouse?.Id) ?? mice.FirstOrDefault();
        _loading = false;
        Select(DeviceBox.SelectedItem as CompxMouse);
    }

    private void Device_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) Select(DeviceBox.SelectedItem as CompxMouse);
    }

    private void Select(CompxMouse? mouse)
    {
        _mouse = mouse;
        _edit = mouse?.Settings?.Clone();
        NoneInfo.IsOpen = mouse == null;
        SleepInfo.IsOpen = mouse != null && mouse.Settings == null;
        UnknownInfo.IsOpen = mouse != null && mouse.Settings != null && !mouse.Recognized;
        DeviceTitle.Text = mouse?.Name ?? "No supported mouse";
        DeviceStatus.Text = mouse == null ? MouseService.Instance.Status
            : mouse.Settings == null ? (mouse.Wired ? "Cable" : "Receiver") + " · not answering"
            : $"{(mouse.Wired ? "Cable" : "Receiver")} · {mouse.Settings.Rate} Hz · {mouse.Settings.Dpi[mouse.Settings.CurrentStage]} DPI";
        DiagText.Text = (mouse?.Diagnostics ?? "") + (mouse != null ? "\n" : "") + "Scan:\n" + MouseService.Instance.ScanLog;
        if (mouse == null || mouse.Settings == null || !mouse.Recognized)
        {
            // Nothing to edit: show what the scan saw, so the reason is visible on any tab.
            DiagHeader.Visibility = DiagCard.Visibility = Visibility.Visible;
            DiagCard.IsExpanded = true;
        }
        else ShowSection(_section);
        Editor.Visibility = _edit != null ? Visibility.Visible : Visibility.Collapsed;
        Editor.IsEnabled = mouse?.Recognized == true && !_busy;
        if (_edit != null) Render();
    }

    private void Render()
    {
        if (_edit == null) return;
        _loading = true;
        var s = _edit;
        RateBox.SelectedItem = RateBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (byte)i.Tag == s.RateCode);
        StageCountBox.SelectedIndex = Math.Clamp(s.StageCount, 1, CompxProtocol.StageSlots) - 1;
        bool atk = _mouse?.Layout == CompxLayout.Atk;
        // Lift-off: ATK stores 1 = 1 mm, 2 = 2 mm (3 = 0.7 mm on some sensors); Redragon 0 = 1 mm, 1 = 2 mm.
        LiftBox.Items.Clear();
        foreach (var (label, raw) in atk ? new[] { ("1 mm", 1), ("2 mm", 2) } : new[] { ("1 mm", 0), ("2 mm", 1) })
            LiftBox.Items.Add(new ComboBoxItem { Content = label, Tag = raw });
        if (atk && s.LiftOff == 3) LiftBox.Items.Insert(0, new ComboBoxItem { Content = "0.7 mm", Tag = 3 });
        LiftCard.Visibility = s.LiftOff == null ? Visibility.Collapsed : Visibility.Visible;
        LiftBox.SelectedItem = LiftBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == s.LiftOff) ?? LiftBox.Items[0];
        AngleTitle.Text = atk ? "Straight line correction" : "Angle snapping";
        RippleTitle.Text = atk ? "Ripple correction" : "Ripple control";

        LightCard.Visibility = s.LightOn == null ? Visibility.Collapsed : Visibility.Visible;
        LightEffectBox.SelectedIndex = s.LightOn == true ? Math.Clamp(s.LightEffect ?? 1, 1, 2) : 0;
        LightBrightnessBox.SelectedIndex = Nearest(CompxProtocol.AtkBrightness, s.LightBrightness ?? 255);
        LightSpeedBox.SelectedIndex = Nearest(CompxProtocol.AtkSpeeds, s.LightSpeed ?? 3);
        LightBrightnessBox.IsEnabled = LightSpeedBox.IsEnabled = s.LightOn == true;
        SensorModeCard.Visibility = s.SensorMode == null ? Visibility.Collapsed : Visibility.Visible;
        SensorModeBox.SelectedIndex = s.SensorMode ?? 0;
        SleepCard.Visibility = s.SleepTime == null || !atk ? Visibility.Collapsed : Visibility.Visible;
        SleepBox.Items.Clear();
        var sleeps = CompxProtocol.AtkSleepSeconds.ToList();
        if (s.SleepTime is { } cur && !sleeps.Contains(cur)) sleeps.Add(cur);
        foreach (int sec in sleeps.OrderBy(x => x))
            SleepBox.Items.Add(new ComboBoxItem { Content = sec < 60 ? $"{sec} s" : sec % 60 == 0 ? $"{sec / 60} min" : $"{sec / 60.0:0.#} min", Tag = sec });
        SleepBox.SelectedItem = SleepBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == s.SleepTime);
        LongRangeCard.Visibility = s.LongRange == null ? Visibility.Collapsed : Visibility.Visible;
        LongRangeSwitch.IsChecked = s.LongRange == true;
        DebounceSlider.Minimum = atk ? 1 : 0;   // ATK firmware: no 0 ms debounce
        DebounceCard.Visibility = s.Debounce == null ? Visibility.Collapsed : Visibility.Visible;
        DebounceSlider.Value = s.Debounce ?? 4;
        DebounceText.Text = $"{DebounceSlider.Value:0} ms · lower reacts faster, higher stops accidental double clicks";
        MotionCard.Visibility = s.MotionSync == null ? Visibility.Collapsed : Visibility.Visible;
        MotionSwitch.IsChecked = s.MotionSync == true;
        AngleCard.Visibility = s.AngleSnap == null ? Visibility.Collapsed : Visibility.Visible;
        AngleSwitch.IsChecked = s.AngleSnap == true;
        RippleCard.Visibility = s.Ripple == null ? Visibility.Collapsed : Visibility.Visible;
        RippleSwitch.IsChecked = s.Ripple == true;
        BuildStageRows();
        BuildButtonRows();
        _loading = false;
        UpdateDirty();
    }

    private static int Nearest(int[] values, int v)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++) if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v)) best = i;
        return best;
    }

    private void BuildStageRows()
    {
        StageRows.Children.Clear();
        var s = _edit!;
        var codec = _mouse?.DpiCodec ?? CompxDpiCodec.Linear;
        int maxDpi = CompxProtocol.MaxDpiFor(codec);
        DpiNote.Visibility = codec == CompxDpiCodec.Unknown || codec == CompxDpiCodec.Paw3395Se ? Visibility.Visible : Visibility.Collapsed;
        DpiNote.Text = codec == CompxDpiCodec.Unknown
            ? "Relay does not know how this mouse's sensor stores DPI, so the DPI values are left as they are (stages, the active stage and colours can still be changed)."
            : "50 DPI steps up to 10 000, then 100 DPI steps up to 18 000.";
        for (int i = 0; i < s.StageCount; i++)
        {
            int stage = i;
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var active = new RadioButton { Content = $"Stage {i + 1}", GroupName = "stage", IsChecked = s.CurrentStage == i, VerticalAlignment = VerticalAlignment.Center };
            active.Checked += (_, _) => { if (!_loading) { s.CurrentStage = stage; UpdateDirty(); } };
            grid.Children.Add(active);

            var dpi = new NumberBox { Value = s.Dpi[i], Minimum = CompxProtocol.MinDpi, Maximum = maxDpi, SmallChange = 50, LargeChange = 400, Width = 150,
                                      ClearButtonEnabled = false, IsEnabled = codec != CompxDpiCodec.Unknown };
            if (codec == CompxDpiCodec.Unknown && s.Dpi[i] == 0) dpi.PlaceholderText = "unknown";
            dpi.ValueChanged += (_, _) =>
            {
                if (_loading || dpi.Value is not { } v) return;
                int snapped = CompxProtocol.SnapDpi((int)v, codec);
                s.Dpi[stage] = snapped;
                if (Math.Abs(snapped - v) > 0.5) Dispatcher.BeginInvoke(() => { _loading = true; dpi.Value = snapped; _loading = false; });
                UpdateDirty();
            };
            Grid.SetColumn(dpi, 1);
            grid.Children.Add(dpi);

            var label = new TextBlock { Text = "DPI", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextFillColorSecondaryBrush") };
            Grid.SetColumn(label, 2);
            grid.Children.Add(label);

            var swatch = new Button { Style = (Style)FindResource("SwatchButton"), Background = Brush(s.Colors[i]), ToolTip = $"LED colour for stage {i + 1}" };
            swatch.Click += (_, _) => PickColor(swatch, stage);
            Grid.SetColumn(swatch, 3);
            grid.Children.Add(swatch);
            StageRows.Children.Add(grid);
        }
    }

    private void PickColor(Button swatch, int stage)
    {
        var s = _edit!;
        var c = s.Colors[stage];
        var picker = new ColorPicker { SelectedColor = Color.FromRgb(c.R, c.G, c.B), Width = 280 };
        var popup = new Popup
        {
            PlacementTarget = swatch, Placement = PlacementMode.Left, StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Style = (Style)FindResource("Surface"), Child = picker, Background = (Brush)FindResource("SolidBackgroundFillColorBaseBrush") },
        };
        picker.ColorChanged += (_, col) =>
        {
            s.Colors[stage] = new RgbColor(col.R, col.G, col.B);
            swatch.Background = Brush(s.Colors[stage]);
            UpdateDirty();
        };
        popup.IsOpen = true;
    }

    private void BuildButtonRows()
    {
        ButtonRows.Children.Clear();
        var s = _edit!;
        for (int i = 0; i < CompxProtocol.ButtonSlots; i++)
        {
            int slot = i;
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = ButtonNames[i], VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextFillColorPrimaryBrush") });
            var box = new ComboBox { MinWidth = 220 };
            if (s.Buttons[i] is not { } current)
            {
                box.Items.Add(new ComboBoxItem { Content = "Unknown on this mouse" });
                box.SelectedIndex = 0;
                box.IsEnabled = false;
            }
            else
            {
                foreach (var (name, action) in ButtonAction.Choices) box.Items.Add(new ComboBoxItem { Content = name, Tag = action });
                var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(x => x.Tag is ButtonAction a && a == current);
                if (match == null)
                {
                    match = new ComboBoxItem { Content = current.Describe(), Tag = current };
                    box.Items.Insert(0, match);
                }
                box.SelectedItem = match;
                // The left button can never be taken away (you would lock yourself out of clicking).
                if (i == 0) box.IsEnabled = false;
                box.SelectionChanged += (_, _) =>
                {
                    if (_loading || box.SelectedItem is not ComboBoxItem { Tag: ButtonAction a }) return;
                    s.Buttons[slot] = a;
                    UpdateDirty();
                };
            }
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
            ButtonRows.Children.Add(grid);
        }
    }

    private static SolidColorBrush Brush(RgbColor c) => new(Color.FromRgb(c.R, c.G, c.B));

    private void Edited(object sender, RoutedEventArgs e)
    {
        if (_loading || _edit == null) return;
        if (RateBox.SelectedItem is ComboBoxItem { Tag: byte code }) _edit.RateCode = code;
        if (_edit.LiftOff != null && LiftBox.SelectedItem is ComboBoxItem { Tag: int lod }) _edit.LiftOff = lod;
        if (_edit.LightOn != null)
        {
            _edit.LightOn = LightEffectBox.SelectedIndex > 0;
            if (LightEffectBox.SelectedIndex > 0) _edit.LightEffect = LightEffectBox.SelectedIndex;
            LightBrightnessBox.IsEnabled = LightSpeedBox.IsEnabled = _edit.LightOn == true;
            if (_edit.LightBrightness != null || _edit.LightOn == true) _edit.LightBrightness = CompxProtocol.AtkBrightness[Math.Max(0, LightBrightnessBox.SelectedIndex)];
            if (_edit.LightSpeed != null || _edit.LightOn == true) _edit.LightSpeed = CompxProtocol.AtkSpeeds[Math.Max(0, LightSpeedBox.SelectedIndex)];
        }
        if (_edit.SensorMode != null) _edit.SensorMode = Math.Max(0, SensorModeBox.SelectedIndex);
        if (_edit.SleepTime != null && SleepBox.SelectedItem is ComboBoxItem { Tag: int sec }) _edit.SleepTime = sec;
        if (_edit.LongRange != null) _edit.LongRange = LongRangeSwitch.IsChecked == true;
        if (_edit.MotionSync != null) _edit.MotionSync = MotionSwitch.IsChecked == true;
        if (_edit.AngleSnap != null) _edit.AngleSnap = AngleSwitch.IsChecked == true;
        if (_edit.Ripple != null) _edit.Ripple = RippleSwitch.IsChecked == true;
        UpdateDirty();
    }

    private void Debounce_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        DebounceText.Text = $"{DebounceSlider.Value:0} ms · lower reacts faster, higher stops accidental double clicks";
        if (_loading || _edit?.Debounce == null) return;
        _edit.Debounce = (int)DebounceSlider.Value;
        UpdateDirty();
    }

    private void StageCount_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _edit == null || StageCountBox.SelectedItem is not ComboBoxItem { Tag: int n }) return;
        _edit.StageCount = n;
        if (_edit.CurrentStage >= n) _edit.CurrentStage = n - 1;
        _loading = true;
        BuildStageRows();
        _loading = false;
        UpdateDirty();
    }

    private bool Dirty()
    {
        var a = _mouse?.Settings;
        var b = _edit;
        if (a == null || b == null) return false;
        return !a.SameAs(b);
    }

    private void UpdateDirty()
    {
        bool dirty = Dirty();
        ApplyButton.IsEnabled = dirty && !_busy;
        RevertButton.IsEnabled = dirty && !_busy;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_mouse == null || _edit == null) return;
        var mouse = _mouse;
        var wanted = _edit.Clone();
        _busy = true;
        Editor.IsEnabled = false;
        ApplyButton.Content = "Saving…";
        try
        {
            var (ok, written, error) = await Task.Run(() => mouse.Apply(wanted));
            if (ok) AppState.Current.Notify("Saved to the mouse", written == 0 ? "Nothing had changed." : $"{written} setting(s) written and read back.");
            else AppState.Current.Notify("Not everything was saved", error, isError: true);
        }
        catch (Exception ex)
        {
            Log.Error("Mouse settings", ex);
            AppState.Current.Notify("Not saved", ex.Message, isError: true);
        }
        finally
        {
            _busy = false;
            ApplyButton.Content = "Save to mouse";
            Select(mouse);
        }
    }

    private void Revert_Click(object sender, RoutedEventArgs e) => Select(_mouse);

    private async void Read_Click(object sender, RoutedEventArgs e)
    {
        if (_mouse == null) { await ScanAsync(); return; }
        var mouse = _mouse;
        _busy = true;
        DeviceStatus.Text = "Reading…";
        await Task.Run(() => mouse.Read());
        _busy = false;
        if (mouse.Settings == null) await ScanAsync();   // maybe another channel answers now
        else Select(mouse);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_mouse is not { Recognized: true } mouse) return;
        var result = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new Wpf.Ui.SimpleContentDialogCreateOptions
        {
            Title = "Restore the mouse's defaults?",
            Content = "DPI stages, colours, polling rate and button assignments go back to how the mouse came from the factory.",
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel",
        });
        if (result != ContentDialogResult.Primary) return;
        _busy = true;
        await Task.Run(() => { mouse.FactoryReset(); Thread.Sleep(400); mouse.Read(); });
        _busy = false;
        Select(mouse);
    }
}
