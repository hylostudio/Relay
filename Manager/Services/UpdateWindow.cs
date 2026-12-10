using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Threading;

namespace Relay.Manager.Services;

internal sealed class UpdateWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly TextBlock _status, _percent;
    private readonly ProgressBar _progress;
    private bool _locked, _finished;
    public CancellationToken Token => _cancel.Token;
    private static SolidColorBrush Color(string hex) => new((System.Windows.Media.Color)ColorConverter.ConvertFromString(hex));
    public UpdateWindow(string version)
    {
        Width = 400; Height = 470; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true; Title = "Relay Update";
        var root = new Grid { Margin = new Thickness(28) };
        var close = new Button { Content = "×", Width = 34, Height = 32, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, Foreground = Color("#D8E9E4"), BorderThickness = new Thickness(0), FontSize = 22 };
        close.Click += (_, _) => Close(); root.Children.Add(close);
        var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,65,0,0) };
        TextBlock Text(string text, double size, string color) => new() { Text = text, FontSize = size, Foreground = Color(color), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Segoe UI") };
        var brand = Text("Relay", 54, "#65E4B7"); brand.FontWeight = FontWeights.Bold; heading.Children.Add(brand);
        var title = Text("Updating Relay", 27, "#F1FAF7"); title.FontWeight = FontWeights.SemiBold; title.Margin = new Thickness(0,22,0,8); heading.Children.Add(title);
        heading.Children.Add(Text("Version " + version, 15, "#A8C4BA")); root.Children.Add(heading);
        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        _status = Text("Preparing update", 15, "#D8E9E4"); bottom.Children.Add(_status);
        _progress = new ProgressBar { Height = 14, Minimum = 0, Maximum = 100, IsIndeterminate = true, Foreground = Color("#65E4B7"), Background = Color("#30463F"), Margin = new Thickness(0,14,0,12) }; bottom.Children.Add(_progress);
        _percent = Text("", 15, "#F1FAF7"); bottom.Children.Add(_percent); root.Children.Add(bottom);
        Content = new Border { CornerRadius = new CornerRadius(28), Background = Color("#172B28"), BorderBrush = Color("#35534A"), BorderThickness = new Thickness(1), Child = root };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Closing += (_, e) => { if (_finished) return; e.Cancel = true; if (!_locked) { _cancel.Cancel(); _status.Text = "Cancelling…"; } };
    }
    public void Report(string status, double? percent) { _status.Text = status; _progress.IsIndeterminate = !percent.HasValue; if (percent.HasValue) _progress.Value = Math.Clamp(percent.Value, 0, 100); _percent.Text = percent.HasValue ? $"{percent.Value:0}%" : ""; }
    public void Lock() => _locked = true;
    public void Finish() { _finished = true; Close(); _cancel.Dispose(); }
}
