using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace Relay.Manager.Flyouts;

/// <summary>
/// A small, non-activating, click-through notification surface in the style of the Windows 11
/// volume / brightness flyouts. It never takes focus away from the active app.
/// </summary>
public partial class FlyoutWindow : FluentWindow
{
    private readonly DispatcherTimer _hide = new();
    private readonly TranslateTransform _slide = new();
    private string _position = "Bottom";

    public FlyoutWindow()
    {
        InitializeComponent();
        Root.RenderTransform = _slide;
        _hide.Tick += (_, _) => { _hide.Stop(); AnimateOut(); };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);
        };
    }

    public void Present(SymbolRegular icon, string title, string detail, string? state, double? meter, int durationMs, string position)
    {
        var settings = Relay.Manager.Services.AppState.Current.Settings;
        WindowBackdropType = Relay.Manager.Services.ThemeService.SystemBackdropSupported ? settings.NotificationMaterial switch { "Mica" => WindowBackdropType.Mica, "Acrylic" => WindowBackdropType.Acrylic, _ => WindowBackdropType.None } : WindowBackdropType.None;
        if (WindowBackdropType == WindowBackdropType.None) Root.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush"); else Root.Background = Brushes.Transparent;
        _position = position;
        Glyph.Symbol = icon;
        TitleText.Text = title;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        StateBadge.Visibility = string.IsNullOrEmpty(state) ? Visibility.Collapsed : Visibility.Visible;
        StateText.Text = state ?? "";
        MeterTrack.Visibility = meter.HasValue ? Visibility.Visible : Visibility.Collapsed;
        MeterFill.Width = meter.HasValue ? Math.Clamp(meter.Value, 0, 1) * MeterTrack.Width : 0;

        bool wasVisible = IsVisible && Opacity > 0.5;
        if (!IsVisible) { Opacity = 0; Show(); }
        Wpf.Ui.Appearance.WindowBackgroundManager.UpdateBackground(this, Relay.Manager.Services.ThemeService.Resolve(settings.Theme), WindowBackdropType);
        UpdateLayout();
        Place();
        if (!wasVisible) AnimateIn();
        _hide.Stop();
        _hide.Interval = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 600, 10000));
        _hide.Start();
    }

    private void Place()
    {
        Rect work = SystemParameters.WorkArea; // primary monitor, in DIPs
        double w = ActualWidth, h = ActualHeight;
        Left = work.Left + (work.Width - w) / 2;
        Top = _position switch
        {
            "Top" => work.Top + 24,
            "Center" => work.Top + (work.Height - h) / 2,
            _ => work.Bottom - h - 36,
        };
    }

    private void AnimateIn()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double from = _position == "Top" ? -12 : 12;
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }

    private void AnimateOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        fade.Completed += (_, _) => { if (Opacity < 0.05) Hide(); };
        BeginAnimation(OpacityProperty, fade);
        double to = _position == "Top" ? -8 : 8;
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, to, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
