using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Relay.Manager.Services;
using Relay.Manager.Services.Audio;

namespace Relay.Manager.Shell;

public partial class MixerWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, VolumeRow> _rows = new();
    private string? _layout;

    public MixerWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
        Deactivated += (_, _) => Hide();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _timer.Start();
            else { _timer.Stop(); _rows.Clear(); Rows.Children.Clear(); }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
    }

    public void Toggle()
    {
        if (IsVisible) { Hide(); return; }
        Refresh();
        Show();
        PanelPlacement.Place(this);
        Activate();
        _rows.Values.FirstOrDefault()?.FocusSlider();
    }

    private void Settings(object sender, RoutedEventArgs e)
    {
        Hide();
        ShellHost.Instance.ShowManager(typeof(Views.PanelPage));
    }

    private void Refresh()
    {
        if (Mouse.Captured != null) return;
        try
        {
            var (master, apps) = CoreAudio.Read();
            var mic = CoreAudio.Endpoint(true);
            var channels = new Dictionary<string, IVolumeChannel>();
            if (master != null) channels["output"] = master;
            if (mic != null) channels["input"] = mic;
            foreach (var app in apps) channels["app:" + app.Key] = app;
            string layout = string.Join("\n", channels.Keys);
            bool rebuild = layout != _layout || Rows.Children.Count == 0;
            if (rebuild)
            {
                _layout = layout;
                _rows.Clear();
                Rows.Children.Clear();
                if (master == null) Hint("Output unavailable");
                if (mic == null) Hint("Microphone unavailable");
                foreach (var key in channels.Keys)
                {
                    if (key == "app:" + apps.FirstOrDefault()?.Key) Hint("Applications");
                    _rows[key] = new VolumeRow(key);
                    Rows.Children.Add(_rows[key]);
                }
                if (apps.Count == 0) Hint("No apps have audio sessions");
            }
            foreach (var (key, channel) in channels) _rows[key].Update(channel);
            if (rebuild && IsVisible) PanelPlacement.Place(this);
        }
        catch (Exception ex)
        {
            Log.Error("Mixer", ex);
            _layout = null;
            _rows.Clear();
            Rows.Children.Clear();
            Hint("Audio unavailable");
        }
    }

    private void Hint(string text) => Rows.Children.Add(new TextBlock
        { Text = Loc.T(text), Style = (Style)FindResource("CardDescription"), Margin = new Thickness(2, 6, 0, 6) });

    private sealed class VolumeRow : Border
    {
        private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _value = new() { Width = 44, TextAlignment = TextAlignment.Right };
        private readonly Slider _slider = new() { Maximum = 100, SmallChange = 1, LargeChange = 10, IsMoveToPointEnabled = true };
        private readonly Wpf.Ui.Controls.Button _mute = new() { MinWidth = 78, Margin = new Thickness(12, 0, 0, 0) };
        private readonly string _prefix;
        private IVolumeChannel? _channel;
        private bool _reading;

        public VolumeRow(string key)
        {
            _prefix = key switch { "output" => Loc.T("Output") + "  ·  ", "input" => Loc.T("Microphone") + "  ·  ", _ => "" };
            SetResourceReference(StyleProperty, "Surface");
            Padding = new Thickness(12, 8, 12, 6);
            Margin = new Thickness(0, 0, 0, 4);
            var header = new DockPanel();
            DockPanel.SetDock(_value, Dock.Right);
            header.Children.Add(_value);
            header.Children.Add(_title);
            var controls = new DockPanel();
            DockPanel.SetDock(_mute, Dock.Right);
            controls.Children.Add(_mute);
            controls.Children.Add(_slider);
            Child = new StackPanel { Children = { header, controls } };
            _slider.ValueChanged += (_, _) =>
            {
                _value.Text = $"{_slider.Value:0}%";
                if (!_reading && _channel != null) _channel.Volume = (float)_slider.Value / 100;
            };
            _slider.PreviewMouseWheel += (_, e) => { _slider.Value += 2 * Math.Sign(e.Delta); e.Handled = true; };
            _slider.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.M or Key.Space) { Mute(); e.Handled = true; }
            };
            _mute.Click += (_, _) => Mute();
        }

        public void FocusSlider() => _slider.Focus();

        private void Mute()
        {
            if (_channel == null) return;
            _channel.Muted = !_channel.Muted;
            Update(_channel);
        }

        public void Update(IVolumeChannel channel)
        {
            _channel = channel;
            _title.Text = _prefix + channel.Name;
            _title.ToolTip = _title.Text;
            System.Windows.Automation.AutomationProperties.SetName(_slider, _title.Text);
            _reading = true;
            _slider.Value = channel.Volume * 100;
            _reading = false;
            _value.Text = $"{_slider.Value:0}%";
            bool muted = channel.Muted;
            _mute.Content = Loc.T(muted ? "Unmute" : "Mute");
            _slider.Opacity = muted ? .45 : 1;
        }
    }
}
