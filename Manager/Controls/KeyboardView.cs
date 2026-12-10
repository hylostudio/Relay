using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Relay.Manager.Rgb.Layouts;

namespace Relay.Manager.Controls;

/// <summary>
/// Draws a keyboard layout with one colour per key and lets the user paint keys by clicking or
/// dragging. Rendering is done directly in <see cref="OnRender"/> so 100+ keys stay cheap.
/// </summary>
public sealed class KeyboardView : FrameworkElement
{
    private const double KeyGap = 0.08;   // in key units
    private string? _hover;
    private string? _lastPainted;
    private readonly Typeface _face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(KeyboardLayout),
        typeof(KeyboardView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public KeyboardLayout? Layout
    {
        get => (KeyboardLayout?)GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    /// <summary>Key code → colour. Call <see cref="InvalidateVisual"/> after changing it.</summary>
    public Dictionary<string, Color> Colors { get; } = new(StringComparer.Ordinal);

    /// <summary>Keys drawn with an accent outline (e.g. the key being calibrated).</summary>
    public string? Highlight { get; set; }

    /// <summary>When false the board is a read-only preview.</summary>
    public bool CanPaint { get; set; } = true;

    /// <summary>Raised for each key the user clicks or drags over.</summary>
    public event EventHandler<string>? KeyPainted;

    public KeyboardView()
    {
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
    }

    private double Unit(double width) => Layout == null ? 0 : width / Layout.Width;

    protected override Size MeasureOverride(Size available)
    {
        if (Layout == null) return new Size(0, 0);
        double w = double.IsInfinity(available.Width) ? 760 : available.Width;
        w = Math.Min(w, 1000);
        return new Size(w, Unit(w) * Layout.Height);
    }

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    private Rect KeyRect(KeyDef k, double u) =>
        new((k.X + KeyGap / 2) * u, (k.Y + KeyGap / 2) * u, Math.Max(1, (k.W - KeyGap) * u), Math.Max(1, (k.H - KeyGap) * u));

    private KeyDef? HitTestKey(Point p)
    {
        if (Layout == null) return null;
        double u = Unit(ActualWidth);
        return Layout.Keys.FirstOrDefault(k => KeyRect(k, u).Contains(p));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Layout == null) return;
        double u = Unit(ActualWidth);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var plate = TryBrush("ControlFillColorSecondaryBrush") ?? new SolidColorBrush(Color.FromArgb(30, 128, 128, 128));
        var stroke = new Pen(TryBrush("ControlStrokeColorDefaultBrush") ?? Brushes.Gray, 1);
        var accent = new Pen(TryBrush("AccentFillColorDefaultBrush") ?? Brushes.DodgerBlue, 2.5);
        var hover = new Pen(TryBrush("TextFillColorPrimaryBrush") ?? Brushes.White, 1.5);

        dc.DrawRoundedRectangle(plate, null, new Rect(0, 0, ActualWidth, u * Layout.Height), u * 0.18, u * 0.18);
        foreach (var k in Layout.Keys)
        {
            var r = KeyRect(k, u);
            Colors.TryGetValue(k.Code, out var c);
            bool lit = Colors.ContainsKey(k.Code) && (c.R | c.G | c.B) != 0;
            // Key cap: a dark cap with the LED colour glowing through, like real backlighting.
            var cap = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x28));
            dc.DrawRoundedRectangle(cap, stroke, r, u * 0.12, u * 0.12);
            if (lit)
            {
                var glow = new RadialGradientBrush(Color.FromArgb(235, c.R, c.G, c.B), Color.FromArgb(120, c.R, c.G, c.B))
                { RadiusX = 0.75, RadiusY = 0.9 };
                var inner = new Rect(r.X + 1.5, r.Y + 1.5, Math.Max(0, r.Width - 3), Math.Max(0, r.Height - 3));
                dc.DrawRoundedRectangle(glow, null, inner, u * 0.1, u * 0.1);
            }
            if (k.Code == Highlight) dc.DrawRoundedRectangle(null, accent, r, u * 0.12, u * 0.12);
            else if (k.Code == _hover && CanPaint) dc.DrawRoundedRectangle(null, hover, r, u * 0.12, u * 0.12);

            if (!string.IsNullOrEmpty(k.Label) && u > 18)
            {
                double luminance = lit ? (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) : 0;
                var fg = luminance > 150 ? Brushes.Black : Brushes.White;
                var text = new FormattedText(k.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _face,
                    Math.Max(8, u * (k.Label.Length > 3 ? 0.2 : 0.26)), fg, dpi);
                text.MaxTextWidth = Math.Max(1, r.Width - 4);
                text.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(text, new Point(r.X + (r.Width - Math.Min(text.Width, r.Width - 4)) / 2, r.Y + (r.Height - text.Height) / 2));
            }
        }
    }

    private Brush? TryBrush(string key) => TryFindResource(key) as Brush;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!CanPaint) return;
        CaptureMouse();
        _lastPainted = null;
        Paint(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var key = HitTestKey(e.GetPosition(this));
        if (key?.Code != _hover)
        {
            _hover = key?.Code;
            InvalidateVisual();
        }
        if (CanPaint && e.LeftButton == MouseButtonState.Pressed && IsMouseCaptured) Paint(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        _lastPainted = null;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    private void Paint(Point p)
    {
        var key = HitTestKey(p);
        if (key == null || key.Code == _lastPainted) return;
        _lastPainted = key.Code;
        KeyPainted?.Invoke(this, key.Code);
    }
}
