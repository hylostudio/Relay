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
        Remember.IsChecked = AppState.Current.Settings.RememberVolumes;
        Refresh();
        Show();
        PanelPlacement.Place(this);
        Activate();
        _rows.Values.FirstOrDefault()?.FocusSlider();
    }

    private void RememberChanged(object sender, RoutedEventArgs e) => VolumeMemory.SetEnabled(Remember.IsChecked == true);

    private void Shortcuts_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        ShellHost.Instance.ShowManager(Views.SettingsPage.ShortcutPage());
    }

    private void Settings(object sender, RoutedEventArgs e)
    {
        Hide();
        ShellHost.Instance.ShowManager(Views.SettingsPage.AudioPage());
    }

    private void Refresh()
    {
        if (Mouse.Captured != null) return;
        try
        {
            var (master, apps) = CoreAudio.Read();
            var channels = new Dictionary<string, IVolumeChannel>();
            if (master != null) channels["output"] = master;
            foreach (var app in apps) channels["app:" + app.Key] = app;
            string layout = string.Join("\n", channels.Keys);
            bool rebuild = layout != _layout || Rows.Children.Count == 0;
            if (rebuild)
            {
                _layout = layout;
                _rows.Clear();
                Rows.Children.Clear();
                if (master == null) Hint("Output unavailable");
                foreach (var key in channels.Keys)
                {
                    if (key == "app:" + apps.FirstOrDefault()?.Key) Rows.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 4) });
                    _rows[key] = new VolumeRow(channels[key]);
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
        private readonly Wpf.Ui.Controls.Button _mute = new()
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
            Padding = new Thickness(0), Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center
        };
        private IVolumeChannel? _channel;
        private bool _reading;

        public VolumeRow(IVolumeChannel channel)
        {
            Padding = new Thickness(2, 6, 0, 6);
            _title.FontSize = 13;
            _value.FontSize = 12;
            _value.Opacity = .7;
            var header = new DockPanel();
            DockPanel.SetDock(_value, Dock.Right);
            header.Children.Add(_value);
            header.Children.Add(_title);
            var icon = ChannelIcon.For(channel);
            icon.Margin = new Thickness(0, 0, 12, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var controls = new DockPanel();
            controls.Children.Add(icon);
            DockPanel.SetDock(_mute, Dock.Right);
            controls.Children.Add(_mute);
            controls.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 7, 0), Children = { header, _slider } });
            Child = controls;
            _slider.ValueChanged += (_, _) =>
            {
                _value.Text = $"{_slider.Value:0}%";
                if (_reading || _channel == null) return;
                _channel.Volume = (float)_slider.Value / 100;
                if (_channel is AppVolume app) VolumeMemory.Remember(app);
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
            _title.Text = channel.Name;
            _title.ToolTip = _title.Text;
            System.Windows.Automation.AutomationProperties.SetName(_slider, _title.Text);
            _reading = true;
            _slider.Value = channel.Volume * 100;
            _reading = false;
            _value.Text = $"{_slider.Value:0}%";
            bool muted = channel.Muted;
            _mute.Icon = new Wpf.Ui.Controls.SymbolIcon(muted ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24 : Wpf.Ui.Controls.SymbolRegular.Speaker224);
            _mute.ToolTip = Loc.T(muted ? "Unmute" : "Mute") + " · " + channel.Name;
            System.Windows.Automation.AutomationProperties.SetName(_mute, (string)_mute.ToolTip);
            _slider.Opacity = muted ? .45 : 1;
        }
    }
}
