using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Relay.Manager.Rgb;

namespace Relay.Manager.Controls;

/// <summary>Fluent-styled HSV colour picker: saturation/brightness square, hue bar, hex entry and swatches.</summary>
public partial class ColorPicker : UserControl
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor), typeof(Color), typeof(ColorPicker),
        new FrameworkPropertyMetadata(Color.FromRgb(0x60, 0x3C, 0xFF), FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedColorChanged));

    private static readonly string[] DefaultSwatches =
    {
        "#FFFFFF", "#FF3B30", "#FF6A00", "#FF9500", "#FFD60A", "#A8E000", "#34C759", "#00C7BE",
        "#00B4FF", "#0A84FF", "#3D5AFE", "#7D5BFF", "#BF5AF2", "#FF2D92", "#FF6482", "#8E8E93",
    };

    private double _h, _s = 1, _v = 1;
    private bool _syncing;
    private bool _dragging;

    public event EventHandler<Color>? ColorChanged;

    public ColorPicker()
    {
        InitializeComponent();
        SwatchList.ItemsSource = DefaultSwatches.Select(h => (Brush)new BrushConverter().ConvertFromString(h)!).ToList();
        SvArea.SizeChanged += (_, _) => PlaceThumb();
        Loaded += (_, _) => FromColor(SelectedColor, raise: false);
    }

    public Color SelectedColor
    {
        get => (Color)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    private static void OnSelectedColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var p = (ColorPicker)d;
        if (!p._syncing) p.FromColor((Color)e.NewValue, raise: false);
    }

    private void FromColor(Color c, bool raise)
    {
        var (h, s, v) = new RgbColor(c.R, c.G, c.B).ToHsv();
        if (s > 0.001 && v > 0.001) _h = h; // keep the hue when picking greys
        _s = s;
        _v = v;
        Refresh(raise);
    }

    private void Refresh(bool raise)
    {
        var rgb = RgbColor.FromHsv(_h, _s, _v);
        var color = Color.FromRgb(rgb.R, rgb.G, rgb.B);
        _syncing = true;
        try
        {
            HueSlider.Value = _h;
            var pure = RgbColor.FromHsv(_h, 1, 1);
            HueLayer.Background = new SolidColorBrush(Color.FromRgb(pure.R, pure.G, pure.B));
            Preview.Background = new SolidColorBrush(color);
            if (!HexBox.IsKeyboardFocusWithin) HexBox.Text = rgb.Hex;
            RText.Text = $"R {rgb.R}";
            GText.Text = $"G {rgb.G}";
            BText.Text = $"B {rgb.B}";
            if (SelectedColor != color) SelectedColor = color;
        }
        finally
        {
            _syncing = false;
        }
        PlaceThumb();
        if (raise) ColorChanged?.Invoke(this, color);
    }

    private void PlaceThumb()
    {
        double w = SvArea.ActualWidth, h = SvArea.ActualHeight;
        Canvas.SetLeft(SvThumb, _s * w - SvThumb.Width / 2);
        Canvas.SetTop(SvThumb, (1 - _v) * h - SvThumb.Height / 2);
    }

    private void PickAt(Point p)
    {
        double w = Math.Max(1, SvArea.ActualWidth), h = Math.Max(1, SvArea.ActualHeight);
        _s = Math.Clamp(p.X / w, 0, 1);
        _v = Math.Clamp(1 - p.Y / h, 0, 1);
        Refresh(raise: true);
    }

    private void Sv_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        SvArea.CaptureMouse();
        PickAt(e.GetPosition(SvArea));
    }

    private void Sv_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging && e.LeftButton == MouseButtonState.Pressed) PickAt(e.GetPosition(SvArea));
    }

    private void Sv_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        SvArea.ReleaseMouseCapture();
    }

    private void Hue_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        _h = e.NewValue;
        if (_s < 0.05) _s = 1;   // picking a hue on white/grey should produce a colour
        if (_v < 0.05) _v = 1;
        Refresh(raise: true);
    }

    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SolidColorBrush b }) FromColor(b.Color, raise: true);
    }

    private void Hex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitHex();
    }

    private void Hex_LostFocus(object sender, RoutedEventArgs e) => CommitHex();

    private void CommitHex()
    {
        if (RgbColor.TryParse(HexBox.Text, out var c)) FromColor(Color.FromRgb(c.R, c.G, c.B), raise: true);
        else HexBox.Text = RgbColor.FromHsv(_h, _s, _v).Hex;
    }
}
