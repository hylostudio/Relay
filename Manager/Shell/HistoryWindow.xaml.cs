using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Relay.Manager.Models;
using Relay.Manager.Services;

namespace Relay.Manager.Shell;

public partial class HistoryWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly string _id;
    private BatteryPoint[] _points = [];
    private int _days = 1;
    private DateTimeOffset _from;
    private readonly TextBlock[] _values = new TextBlock[5];

    public static void Open(DeviceEntry device)
    {
        var existing = Application.Current.Windows.OfType<HistoryWindow>().FirstOrDefault(w => w._id == device.Id);
        if (existing == null) new HistoryWindow(device).Show();
        else
        {
            existing.WindowState = WindowState.Normal;
            existing.Activate();
        }
    }

    private HistoryWindow(DeviceEntry device)
    {
        _id = device.Id;
        InitializeComponent();
        ThemeService.ApplyPanel(this, AppState.Current.Settings.HistoryMaterial);
        SourceInitialized += (_, _) => ThemeService.ApplyPanel(this, AppState.Current.Settings.HistoryMaterial);
        string[] labels = ["Latest", "Lowest", "Highest", "Change", "Readings"];
        for (int i = 0; i < labels.Length; i++)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = Loc.T(labels[i]), Style = (Style)FindResource("CardDescription") });
            _values[i] = new TextBlock { FontSize = 21, FontWeight = FontWeights.SemiBold };
            stack.Children.Add(_values[i]);
            Stats.Children.Add(new Border { Style = (Style)FindResource("Surface"), Margin = new Thickness(3),
                Padding = new Thickness(12), Child = stack });
        }
        Title = Heading.Text = Loc.T("Battery history") + "  ·  " + device.Name;
        Day.IsChecked = true;
        AppState.Current.SnapshotRead += Refresh;
        Closed += (_, _) => AppState.Current.SnapshotRead -= Refresh;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        Views.DevicesPage.PendingSelection = _id;
        ShellHost.Instance.ShowManager(typeof(Views.DevicesPage));
        Close();
    }

    private void Clear(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Delete all saved readings for this device?", "Relay",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { BatteryHistory.Clear(_id); Refresh(this, EventArgs.Empty); }
        catch (IOException ex) { MessageBox.Show(this, ex.Message, "Relay"); }
    }

    private void RangeChanged(object sender, RoutedEventArgs e)
    {
        _days = int.Parse((string)((RadioButton)sender).Tag);
        Refresh(this, EventArgs.Empty);
    }

    private void Refresh(object? sender, EventArgs e)
    {
        var state = AppState.Current;
        if (state.Settings.Forgotten.Contains(_id)) { Close(); return; }
        var device = state.Devices.FirstOrDefault(d => d.Id == _id);
        if (device != null) Title = Heading.Text = Loc.T("Battery history") + "  ·  " + device.Name;
        _from = DateTimeOffset.UtcNow.AddDays(-_days);
        _points = BatteryHistory.Read(_id, _days);
        From.Text = _from.ToLocalTime().ToString("g");
        Status.Text = state.Settings.RecordHistory ? Loc.T("Recording locally") : Loc.T("Recording paused");
        ClearButton.IsEnabled = BatteryHistory.Read(_id, 30).Length != 0;
        Estimate.Text = device == null || !device.Connected ? Loc.T("Disconnected") :
            device.Asleep ? Loc.T("Asleep") : device.Charging ? Loc.T("Charging") : BatteryHistory.Runtime(_id);
        for (int i = 0; i < 4; i++) _values[i].Text = "—";
        _values[4].Text = _points.Length.ToString();
        if (_points.Length > 0)
        {
            _values[0].Text = $"{_points[^1].Percent}%";
            _values[1].Text = $"{_points.Min(p => p.Percent)}%";
            _values[2].Text = $"{_points.Max(p => p.Percent)}%";
            if (_points.Length > 1) _values[3].Text = $"{_points[^1].Percent - _points[0].Percent:+0;-0;0} pp";
        }
        Empty.Text = _points.Length == 0 ? Loc.T("No recorded readings in this range") : "";
        Reading.Text = Loc.T("Point to a reading to see its time and level");
        Draw();
    }

    private void PlotResized(object sender, SizeChangedEventArgs e) => Draw();

    private void Draw()
    {
        Plot.Children.Clear();
        double width = Plot.ActualWidth, height = Plot.ActualHeight;
        if (width <= 0 || height <= 0) return;
        for (int i = 0; i <= 4; ++i)
        {
            double y = height * i / 4;
            var tick = new TextBlock { Text = $"{100 - 25 * i}%", FontSize = 11, Opacity = .8 };
            Canvas.SetLeft(tick, -42);
            Canvas.SetTop(tick, y - 8);
            Plot.Children.Add(tick);
            Plot.Children.Add(new Line { X2 = width, Y1 = y, Y2 = y, Stroke = Foreground, Opacity = .16 });
        }

        // Draw the series as a single visual even at the 5,000-sample retention limit.
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var blue = new Pen(new SolidColorBrush(Color.FromRgb(64, 154, 241)), 2);
            var green = new Pen(Brushes.MediumSeaGreen, 2);
            Point last = default;
            for (int i = 0; i < _points.Length; ++i)
            {
                var sample = _points[i];
                var pt = new Point(width * (sample.Time - _from).TotalDays / _days, height * (1 - sample.Percent / 100.0));
                bool linked = i > 0 && sample.Time - _points[i - 1].Time <= BatterySeries.MaxGap;
                var pen = linked && sample.Percent > _points[i - 1].Percent ? green : blue;
                if (linked) dc.DrawLine(pen, last, pt);
                double radius = i == _points.Length - 1 ? 4 : 1.6;
                dc.DrawEllipse(pen.Brush, null, pt, radius, radius);
                last = pt;
            }
        }
        drawing.Freeze();
        var bounds = drawing.Bounds;
        if (bounds.IsEmpty) return;
        var image = new Image { Source = new DrawingImage(drawing), Stretch = Stretch.None, IsHitTestVisible = false };
        Canvas.SetLeft(image, bounds.Left);
        Canvas.SetTop(image, bounds.Top);
        Plot.Children.Add(image);
    }

    private void Inspect(object sender, MouseEventArgs e)
    {
        if (_points.Length == 0 || Plot.ActualWidth <= 0) return;
        var at = _from.AddDays(_days * e.GetPosition(Plot).X / Plot.ActualWidth);
        var point = _points.MinBy(p => Math.Abs((p.Time - at).Ticks))!;
        Reading.Text = $"{point.Time.ToLocalTime():g}   ·   {point.Percent}%" + (point.Charging ? "   ·   " + Loc.T("Charging") : "");
    }

    private void LeaveChart(object sender, MouseEventArgs e) => Reading.Text = Loc.T("Point to a reading to see its time and level");
}
