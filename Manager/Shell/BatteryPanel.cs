using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Relay.Manager.Models;
using Relay.Manager.Services;
using Relay.Manager.Views;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using Button = System.Windows.Controls.Button;

namespace Relay.Manager.Shell;

public sealed class BatteryPanel : Window
{
    private readonly StackPanel _root = new() { Margin = new Thickness(12) };
    private string? _selected;
    private Window? _details;
    private int _days = 1;
    private DateTime _hidden;
    public BatteryPanel(bool detail = false)
    {
        FontFamily = new FontFamily("Segoe UI"); Title = "Wireless devices"; Width = 360; SizeToContent = SizeToContent.Height; MaxHeight = 620;
        ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize; WindowStyle = WindowStyle.None;
        AllowsTransparency = !detail;
        Background = Brushes.Transparent;
        var dark = ThemeService.Resolve(AppState.Current.Settings.Theme) != Wpf.Ui.Appearance.ApplicationTheme.Light;
        Foreground = dark ? Brushes.WhiteSmoke : Brushes.Black;
        Content = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(dark ? Color.FromRgb(28,28,28) : Color.FromRgb(248,248,248)), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = _root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        if (!detail) Deactivated += (_, _) => HidePanel();
        else { WindowStyle = WindowStyle.SingleBorderWindow; ShowInTaskbar = true; Topmost = false; WindowStartupLocation = WindowStartupLocation.CenterScreen; Width = 430; }
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) HidePanel(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) AppState.Current.SnapshotRead += Updated; else AppState.Current.SnapshotRead -= Updated; };
    }
    private void OpenDetails(string id)
    {
        HidePanel(); _details?.Close();
        var detail = new BatteryPanel(true) { _selected = id, Title = "Battery history" };
        _details = detail; detail.Closed += (_, _) => _details = null; detail.Render(); detail.Show();
    }
    private void Updated(object? sender, EventArgs e) { if (!IsMouseOver) Render(); }
    private void HidePanel() { if (IsVisible) { _hidden = DateTime.UtcNow; Hide(); } }
    public void Toggle()
    {
        if (IsVisible) { HidePanel(); return; }
        if ((DateTime.UtcNow - _hidden).TotalMilliseconds < 300) return;
        _selected = null; Render(); Show(); UpdateLayout();
        var area = SystemParameters.WorkArea; Left = area.Right - ActualWidth - 12; Top = Math.Max(area.Top, area.Bottom - ActualHeight - 12); Activate();
    }
    private static TextBlock Text(string text, double size = 13) => new() { Text = Loc.T(text), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,3,0,3) };
    private static Button Action(string text, Action action) { var b = new Button { Content = Loc.T(text), Padding = new Thickness(10,5,10,5), Margin = new Thickness(0,4,6,4) }; b.Click += (_, _) => action(); return b; }
    private static string Runtime(DeviceEntry d)
    {
        var estimate = BatteryEstimates.Get(d.Vid, d.Pid);
        if (estimate is { Enabled: true, Hours: > 0 } && d.BatterySource.StartsWith("Estimated", StringComparison.OrdinalIgnoreCase)) return Loc.F("~{0:0.#} hours left", Math.Max(0, estimate.Hours - estimate.UsedHours));
        return BatteryHistory.Runtime(d.Id);
    }
    private void Render()
    {
        _root.Children.Clear(); var devices = AppState.Current.Devices.Where(d => d.IsBatteryMonitored).ToList();
        var selected = devices.FirstOrDefault(d => d.Id == _selected);
        _root.Children.Add(Text(selected == null ? "Wireless devices" : "Battery history", 16));
        if (selected == null)
        {
            foreach (var d in devices)
            {
                var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0,5,0,5) };
                var glyph = new Wpf.Ui.Controls.SymbolIcon { Symbol = Enum.TryParse<Wpf.Ui.Controls.SymbolRegular>(d.Icon, out var symbol) ? symbol : Wpf.Ui.Controls.SymbolRegular.PlugConnected24, FontSize = 20, Margin = new Thickness(0,0,10,0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph);
                var level = Text(d.ShownPercent >= 0 ? $"{d.ShownPercent}%" : "—", 15); level.FontWeight = FontWeights.SemiBold; if (d.Charging) level.Foreground = Brushes.MediumSeaGreen; DockPanel.SetDock(level, Dock.Right); row.Children.Add(level);
                var info = new StackPanel(); var name = Text(d.Name, 14); name.FontWeight = FontWeights.SemiBold; info.Children.Add(name);
                info.Children.Add(Text(d.Charging ? "Charging" : d.Asleep ? "Asleep · last known reading" : !d.Connected ? "Disconnected" : Runtime(d), 12)); row.Children.Add(info);
                var tile = new Button { Content = row, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Foreground, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4) }; tile.Click += (_, _) => OpenDetails(d.Id); _root.Children.Add(tile);
                _root.Children.Add(new Border { Height = 1, Background = Brushes.Gray, Opacity = .25 });
            }
            if (devices.Count == 0) _root.Children.Add(Text("No wireless devices reporting battery data."));
            var actions = new WrapPanel(); actions.Children.Add(Action("Refresh", () => _ = AppState.Current.RefreshNowAsync())); actions.Children.Add(Action("Settings", () => { HidePanel(); ShellHost.Instance.ShowManager(typeof(SettingsPage)); })); _root.Children.Add(actions);
        }
        else
        {
            _root.Children.Add(Text(selected.Name + " · " + selected.BatterySummary, 16));
            var ranges = new WrapPanel(); foreach (var range in new[] { (1,"Day"), (7,"Week"), (30,"Month") }) ranges.Children.Add(Action(range.Item2 + (_days == range.Item1 ? " ✓" : ""), () => { _days = range.Item1; Render(); })); _root.Children.Add(ranges);
            var points = BatteryHistory.Read(selected.Id, _days); var canvas = new Canvas { Width = 340, Height = 160, Margin = new Thickness(0,2,0,2) };
            for (int i = 0; i <= 4; i++) { double y = 8 + i * 36; var label = Text((100-i*25).ToString(), 10); Canvas.SetTop(label,y-8); canvas.Children.Add(label); canvas.Children.Add(new Line { X1=30,X2=338,Y1=y,Y2=y,Stroke=Brushes.Gray,Opacity=.35 }); }
            var now = DateTimeOffset.UtcNow; double X(BatteryPoint p) => 30 + Math.Clamp(1-(now-p.Time).TotalDays/_days,0,1)*308; double Y(BatteryPoint p) => 152-p.Percent*1.44;
            for (int i=0;i<points.Length;i++) { var p=points[i]; var color=p.Charging?Brushes.MediumSeaGreen:Brushes.SteelBlue; if(i>0 && p.Time-points[i-1].Time<=TimeSpan.FromMinutes(45)) canvas.Children.Add(new Line { X1=X(points[i-1]),Y1=Y(points[i-1]),X2=X(p),Y2=Y(p),Stroke=color,StrokeThickness=2 }); var dot=new Ellipse { Width=4,Height=4,Fill=color }; Canvas.SetLeft(dot,X(p)-2); Canvas.SetTop(dot,Y(p)-2); canvas.Children.Add(dot); }
            _root.Children.Add(canvas); _root.Children.Add(Text(points.Length<2?"Not enough readings yet":$"{points.Length} readings · last {_days} day(s) · green: charging")); 
        }
    }
}
