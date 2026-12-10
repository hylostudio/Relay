using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Relay.Manager.Services;
using Relay.Manager.Services.Audio;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Border = System.Windows.Controls.Border;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Relay.Manager.Shell;

/// <summary>
/// The volume flyout, built like FluentFlyout's: it appears above the taskbar whenever the volume changes
/// (keys, a headset wheel, another app), follows the change in real time and never takes focus. The chevron
/// opens a slider for every app that plays sound (this replaces the separate volume mixer). It stays while
/// the pointer is over it and hides by itself afterwards. While it shows, the Windows volume indicator is
/// moved out of sight (as FluentFlyout does) and brought back when it hides.
/// </summary>
public partial class VolumeFlyout : FluentWindow
{
    private sealed class Row
    {
        public required AppVolume App;
        public required Slider Slider;
        public required TextBlock Percent;
        public required Border Background;
        public required Image? Icon;
        public required SymbolIcon Glyph;
        public required SymbolIcon MutedBadge;
    }

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _sessions = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<Row> _rows = new();
    private OutputDevice? _device;
    private bool _updating, _expanded, _hiding = true;
    private string _signature = "";
    private DateTime _outsideSince = DateTime.MaxValue;
    private double _anchorBottom;
    private string _position = "Bottom";

    public VolumeFlyout()
    {
        InitializeComponent();
        if (!ThemeService.SystemBackdropSupported)
        {
            WindowBackdropType = WindowBackdropType.None;
            SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        }
        _tick.Tick += (_, _) => Tick();
        _sessions.Tick += (_, _) => Reload(keepRows: true);
        SizeChanged += (_, e) =>
        {
            if (!IsVisible || !e.HeightChanged) return;
            if (_position == "Bottom" && _anchorBottom > 0) Top = Math.Max(SystemParameters.WorkArea.Top + 8, _anchorBottom - ActualHeight);
            else if (_position == "Center") Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - ActualHeight) / 2;
        };
        SourceInitialized += (_, _) =>
        {
            WindowBackgroundManager.UpdateBackground(this, ThemeService.Resolve(AppState.Current.Settings.Theme), WindowBackdropType);
            // Never activated: the app you are in keeps the keyboard focus (FluentFlyout's WindowHelper.SetNoActivate).
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
    }

    public bool IsShown => IsVisible && !_hiding;

    // ---- showing and hiding ----------------------------------------------------------------------

    /// <summary>The volume changed outside Relay: show the flyout (or update it) with these values.</summary>
    public void ShowOsd(float volume, bool muted)
    {
        Present(startExpanded: false);
        ShowMaster(volume, muted);
    }

    /// <summary>Opens the flyout with the app sliders already open (tray menu, quick panel, Home).</summary>
    public void ShowExpanded()
    {
        Present(startExpanded: false);
        if (_device != null) ShowMaster(_device.Volume, _device.Muted);
    }

    private void Present(bool startExpanded)
    {
        _outsideSince = DateTime.MaxValue;
        if (!_hiding && IsVisible)
        {
            if (startExpanded && !_expanded)
            {
                SetExpanded(true, animate: true);
                Reload(keepRows: false);
            }
            return;
        }
        _hiding = false;
        _position = AppState.Current.Settings.FlyoutPosition;
        _anchorBottom = 0;
        // The bottom flyout expands above the master controls, keeping the master row at the taskbar.
        MixerLayout.Children.Remove(MasterRow);
        MixerLayout.Children.Remove(SessionsSeparator);
        if (_position == "Bottom")
        {
            MixerLayout.Children.Add(SessionsSeparator);
            MixerLayout.Children.Add(MasterRow);
        }
        else
        {
            MixerLayout.Children.Insert(0, MasterRow);
            MixerLayout.Children.Insert(1, SessionsSeparator);
        }
        SessionsScroll.MaxHeight = Math.Max(80, Math.Min(360, SystemParameters.WorkArea.Height - 120));
        SetExpanded(startExpanded, animate: false);
        Reload(keepRows: false);
        if (AppState.Current.Settings.VolumeFlyout) _ = Task.Run(NativeVolumeOsd.Hide);

        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        Root.Opacity = 0;
        if (!IsVisible) Show();
        Place();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double from = _position == "Top" ? -16 : 16;
        Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        _tick.Start();
    }

    private void Place()
    {
        UpdateLayout();
        Rect work = SystemParameters.WorkArea;  // the primary monitor, where the taskbar's volume indicator is
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = _position switch
        {
            "Top" => work.Top + 16,
            "Center" => work.Top + (work.Height - ActualHeight) / 2,
            _ => work.Bottom - ActualHeight - 16,
        };
        _anchorBottom = Top + ActualHeight;
    }

    /// <summary>Every 100 ms: follow the device (hardware keys can be slow to report) and hide after the pointer left.</summary>
    private void Tick()
    {
        if (_hiding) return;
        if (_device != null && !MasterSlider.IsMouseCaptureWithin) ShowMaster(_device.Volume, _device.Muted);
        if (_expanded) UpdateMeters();
        if (PointerOver() || MasterSlider.IsMouseCaptureWithin || _rows.Any(r => r.Slider.IsMouseCaptureWithin))
        {
            _outsideSince = DateTime.MaxValue;
            return;
        }
        if (_outsideSince == DateTime.MaxValue) _outsideSince = DateTime.UtcNow;
        int stay = Math.Clamp(AppState.Current.Settings.FlyoutDurationMs, 1000, 8000) + (_expanded ? 1500 : 0);
        if ((DateTime.UtcNow - _outsideSince).TotalMilliseconds >= stay) HideFlyout();
    }

    private bool PointerOver()
    {
        if (!GetCursorPos(out POINT p)) return false;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT r) && p.X >= r.Left && p.X <= r.Right && p.Y >= r.Top && p.Y <= r.Bottom;
    }

    public void HideFlyout()
    {
        if (_hiding) return;
        _hiding = true;
        _tick.Stop();
        _sessions.Stop();
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (!_hiding) return;  // shown again meanwhile
            Hide();
            SetExpanded(false, animate: false);
            _device = null;
            _ = Task.Run(NativeVolumeOsd.Restore);
        };
        Root.BeginAnimation(OpacityProperty, fade);
        Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, _position == "Top" ? -10 : 10, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    /// <summary>The default output device changed (headset plugged in, for example).</summary>
    public void OnDeviceChanged()
    {
        if (IsShown) Reload(keepRows: false);
    }

    // ---- expanding -------------------------------------------------------------------------------

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        SetExpanded(!_expanded, animate: true);
        if (_expanded) Reload(keepRows: false);
    }

    private void SetExpanded(bool expanded, bool animate)
    {
        _expanded = expanded;
        SessionsSeparator.Visibility = SessionsScroll.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        // Bottom: the chevron points up while collapsed and down while open (the list opens upwards); top: the other way.
        bool top = _position == "Top";
        double angle = top ? (expanded ? 0 : 180) : (expanded ? 180 : 0);
        if (animate)
            ChevronRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(angle, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            ChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            ChevronRotate.Angle = angle;
        }
        if (expanded) _sessions.Start();
        else
        {
            _sessions.Stop();
            _rows.Clear();
            AppRows.Children.Clear();
            _signature = "";
        }
    }

    // ---- reading ---------------------------------------------------------------------------------

    private void Reload(bool keepRows)
    {
        OutputDevice? device;
        List<AppVolume> apps;
        try { (device, apps) = CoreAudio.Read(withApps: _expanded); }
        catch (Exception ex)
        {
            Log.Error("Volume flyout", ex);
            (device, apps) = (null, new List<AppVolume>());
        }
        _device = device;
        MasterSlider.IsEnabled = MasterMute.IsEnabled = device != null;
        MasterMute.ToolTip = device?.Name ?? Loc.T("No playback device");
        if (device != null) ShowMaster(device.Volume, device.Muted);
        else { ShowMaster(0, true); MasterText.Text = "—"; }
        if (!_expanded) return;

        // Avoid replacing a captured slider if an app starts or exits mid-drag.
        if (keepRows && _rows.Any(r => r.Slider.IsMouseCaptureWithin)) return;
        string signature = string.Join("|", apps.Select(a => a.Key));
        if (keepRows && signature == _signature)
        {
            _updating = true;
            for (int i = 0; i < _rows.Count && i < apps.Count; i++)
            {
                _rows[i].App = apps[i];
                if (!_rows[i].Slider.IsMouseCaptureWithin) _rows[i].Slider.Value = Math.Round(apps[i].Volume * 100);
                UpdateRow(_rows[i]);
            }
            _updating = false;
            return;
        }
        _signature = signature;
        _rows.Clear();
        AppRows.Children.Clear();
        _updating = true;
        foreach (var app in apps) AppRows.Children.Add(BuildRow(app));
        _updating = false;
        NoApps.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMaster(float volume, bool muted)
    {
        bool was = _updating;
        _updating = true;
        if (!MasterSlider.IsMouseCaptureWithin) MasterSlider.Value = Math.Round(volume * 100);
        _updating = was;
        double v = MasterSlider.Value;
        MasterText.Text = $"{Math.Round(v)}";
        MasterIcon.Symbol = muted || v <= 0 ? SymbolRegular.SpeakerMute28 : SpeakerFor(v / 100.0);
        MasterSlider.Opacity = muted ? 0.5 : 1;
    }

    private static SymbolRegular SpeakerFor(double v) => v < 0.10 ? SymbolRegular.Speaker028 : v < 0.50 ? SymbolRegular.Speaker128 : SymbolRegular.Speaker228;

    private void UpdateMeters()
    {
        foreach (var r in _rows)
        {
            float peak = r.App.Peak;
            // FluentFlyout highlights the apps that are playing right now.
            r.Background.Opacity = peak > 0.001f && !r.App.Muted ? 1 : 0;
        }
    }

    private void MasterSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || _device == null) return;
        _device.Volume = (float)(e.NewValue / 100.0);
        if (_device.Muted && e.NewValue > 0) _device.Muted = false;
        ShowMaster(_device.Volume, _device.Muted);
    }

    private void MasterSlider_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        MasterSlider.Value = Math.Clamp(MasterSlider.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
        e.Handled = true;
    }

    private void MasterMute_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        _device.Muted = !_device.Muted;
        ShowMaster(_device.Volume, _device.Muted);
    }

    // ---- app rows (FluentFlyout's session template) ------------------------------------------------

    private UIElement BuildRow(AppVolume app)
    {
        var highlight = new Border { CornerRadius = new CornerRadius(6), Opacity = 0 };
        highlight.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        var grid = new Grid { MinHeight = 48, Margin = new Thickness(4, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        var iconSource = AppIcon(app);
        var image = iconSource != null ? new Image { Source = iconSource, Width = 23, Height = 23 } : null;
        var glyph = new SymbolIcon(app.IsSystemSounds ? SymbolRegular.Alert24 : SymbolRegular.DesktopSpeaker24) { FontSize = 22 };
        var badge = new SymbolIcon(SymbolRegular.SpeakerMute28) { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -6, -4) };
        var iconGrid = new Grid();
        if (image != null) iconGrid.Children.Add(image); else iconGrid.Children.Add(glyph);
        iconGrid.Children.Add(badge);
        var mute = new Wpf.Ui.Controls.Button
        {
            Appearance = ControlAppearance.Transparent, BorderBrush = Brushes.Transparent, Padding = new Thickness(5),
            Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Focusable = false,
            ToolTip = app.Name, Content = iconGrid,
        };
        grid.Children.Add(mute);

        var slider = new Slider
        {
            Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, Value = Math.Round(app.Volume * 100),
            IsMoveToPointEnabled = true, Focusable = false, VerticalAlignment = VerticalAlignment.Center, ToolTip = app.Name,
        };
        slider.Style = (Style)FindResource("MixerSlider");
        Grid.SetColumn(slider, 1);
        grid.Children.Add(slider);

        var percent = new TextBlock { FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), TextAlignment = TextAlignment.Center };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(percent, 2);
        grid.Children.Add(percent);

        var row = new Row { App = app, Slider = slider, Percent = percent, Background = highlight, Icon = image, Glyph = glyph, MutedBadge = badge };
        slider.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            row.App.Volume = (float)(e.NewValue / 100.0);
            if (row.App.Muted && e.NewValue > 0) row.App.Muted = false;
            UpdateRow(row);
        };
        slider.MouseWheel += (_, e) => { slider.Value = Math.Clamp(slider.Value + (e.Delta > 0 ? 2 : -2), 0, 100); e.Handled = true; };
        mute.Click += (_, _) => { row.App.Muted = !row.App.Muted; UpdateRow(row); };
        _rows.Add(row);
        UpdateRow(row);

        var container = new Grid { Margin = new Thickness(0, 1, 0, 1), ToolTip = app.Name };
        container.Children.Add(highlight);
        container.Children.Add(grid);
        return container;
    }

    private static void UpdateRow(Row r)
    {
        bool muted = r.App.Muted;
        r.Percent.Text = $"{Math.Round(r.Slider.Value)}";
        r.MutedBadge.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
        double opacity = muted ? 0.5 : 1;
        if (r.Icon != null) r.Icon.Opacity = opacity;
        r.Glyph.Opacity = opacity;
        r.Slider.Opacity = muted ? 0.5 : 1;
    }

    private static ImageSource? AppIcon(AppVolume app)
    {
        if (app.ExePath == null) return null;
        if (IconCache.TryGetValue(app.ExePath, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            var info = new SHFILEINFO();
            if (SHGetFileInfo(app.ExePath, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100) != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                image = source;
                DestroyIcon(info.hIcon);
            }
        }
        catch (Exception ex) { Log.Error("App icon", ex); }
        IconCache[app.ExePath] = image;
        return image;
    }

    // ---- interop ---------------------------------------------------------------------------------

    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
