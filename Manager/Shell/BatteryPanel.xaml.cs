using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Relay.Manager.Models;
using Relay.Manager.Services;
using Relay.Manager.Views;
using Relay.Manager.Services.Audio;
using Wpf.Ui.Controls;

namespace Relay.Manager.Shell;

public partial class BatteryPanel : Window
{
    private sealed record Card(DeviceEntry Device, string Level, string Detail, string Hint, DrawingImage? Chart);
    private DateTime _hidden;
    private readonly System.Windows.Threading.DispatcherTimer _audio = new() { Interval = TimeSpan.FromSeconds(1) };

    public BatteryPanel()
    {
        InitializeComponent();
        _audio.Tick += (_, _) => RefreshAudio();
        Deactivated += (_, _) => HidePanel();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) HidePanel(); };
        IsVisibleChanged += (_, _) =>
        {
            _audio.IsEnabled = IsVisible;
            if (IsVisible) AppState.Current.SnapshotRead += Updated;
            else AppState.Current.SnapshotRead -= Updated;
        };
    }

    private void Updated(object? sender, EventArgs e)
    {
        if (!IsMouseOver) Render();
    }

    private void HidePanel()
    {
        if (!IsVisible) return;
        _hidden = DateTime.UtcNow;
        Hide();
    }

    public void Toggle()
    {
        if (IsVisible) { HidePanel(); return; }
        if ((DateTime.UtcNow - _hidden).TotalMilliseconds < 300) return;
        Render();
        RefreshAudio();
        Show();
        PanelPlacement.Place(this);
        Activate();
    }

    private void RefreshAudio()
    {
        UpdateButton(MicButton, true);
        UpdateButton(SpeakerButton, false);
    }

    private static void UpdateButton(Button button, bool microphone)
    {
        OutputDevice? device = null;
        try { device = CoreAudio.Endpoint(microphone); }
        catch (Exception ex) { Log.Error("Audio status", ex); }
        bool muted = device?.Muted == true;
        button.IsEnabled = device != null;
        button.Content = Loc.T(microphone ? "Mic" : "Output");
        button.Icon = new SymbolIcon(microphone ? (muted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24)
            : (muted ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224));
        button.Appearance = muted ? ControlAppearance.Danger : ControlAppearance.Secondary;
        button.ToolTip = device == null ? Loc.T("Unavailable") : Loc.T(muted ? "Unmute" : "Mute") + " · " + device.Name;
    }

    private void Mute(object sender, RoutedEventArgs e)
    {
        ShellHost.ToggleMute(sender == MicButton);
        RefreshAudio();
    }

    private void OpenMixer(object sender, RoutedEventArgs e)
    {
        HidePanel();
        ShellHost.Instance.ToggleMixer();
    }

    private void Display(object sender, RoutedEventArgs e)
    {
        HidePanel();
        ShellHost.Instance.ShowManager(typeof(TaskbarPage));
    }

    private void Refresh(object sender, RoutedEventArgs e) => _ = AppState.Current.RefreshNowAsync();

    private void History(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Card card }) return;
        HidePanel();
        HistoryWindow.Open(card.Device);
    }

    private static string Runtime(DeviceEntry device)
    {
        if (device.BatterySource.StartsWith("Estimated", StringComparison.OrdinalIgnoreCase) &&
            BatteryEstimates.Get(device.Vid, device.Pid) is { Enabled: true, Hours: > 0 } estimate)
            return Loc.F("~{0:0.#} hours left", Math.Max(0, estimate.Hours - estimate.UsedHours));
        return BatteryHistory.Runtime(device.Id);
    }

    private static Card BuildCard(DeviceEntry device)
    {
        var settings = AppState.Current.Settings;
        string level = device.ShownPercent < 0 ? "—" : $"{device.ShownPercent}%";
        if (!string.IsNullOrEmpty(device.LevelText)) level = device.LevelText;
        else if (device.ShownPercent >= 0 && device.BatterySource.StartsWith("Estimated")) level = "~" + level;
        string detail = !device.Connected ? Loc.T("Disconnected") :
            device.Asleep ? Loc.T("Asleep") : device.Percent < 0 ? Loc.T("Last known") :
            device.Charging ? Loc.T("Charging") : settings.ShowRuntime ? Runtime(device) : device.Connection;
        string hint = device.BatteryUpdated is { } updated ? $"{device.Name} · {updated.ToLocalTime():g}" : device.StatusLine;
        var chart = settings.ShowCardHistory ? Sparkline(BatteryHistory.Read(device.Id, 1)) : null;
        return new Card(device, level, detail, hint, chart);
    }

    private static DrawingImage? Sparkline(BatteryPoint[] points)
    {
        if (points.Length < 2) return null;
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 300, 28));
            var level = new Pen(Brushes.DodgerBlue, 1.6);
            var rising = new Pen(Brushes.MediumSeaGreen, 1.6);
            Point last = default;
            for (int i = 0; i < points.Length; i++)
            {
                var sample = points[i];
                var pt = new Point((sample.Time - start).TotalDays * 300, 27 - sample.Percent * .26);
                if (i > 0 && sample.Time - points[i - 1].Time <= BatterySeries.MaxGap)
                    dc.DrawLine(sample.Percent > points[i - 1].Percent ? rising : level, last, pt);
                else dc.DrawEllipse(level.Brush, null, pt, 1, 1);
                last = pt;
            }
        }
        drawing.Freeze();
        return new DrawingImage(drawing);
    }

    private void Render()
    {
        var cards = AppState.Current.PanelBatteries().Select(BuildCard).ToList();
        Devices.ItemsSource = cards;
        Empty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
