using System.Windows;
using System.Windows.Controls;
using Relay.Desktop.Services;
using Relay.Desktop.Services.Audio;
using Relay.Desktop.Shell;

namespace Relay.Desktop.Views;

public partial class AudioSettings : UserControl
{
    private bool _loading = true;

    public AudioSettings() => InitializeComponent();

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && IsLoaded) Remember.IsChecked = AppState.Current.Settings.RememberVolumes;
    }

    private void LoadOptions(object sender, RoutedEventArgs e)
    {
        _loading = true;
        var settings = AppState.Current.Settings;
        MixerLocation.SelectedIndex = Math.Clamp(TaskbarSettings.Get("WidgetMixer", 1), 0, 2);
        WidgetMic.IsChecked = TaskbarSettings.Flag("WidgetMic", true);
        WidgetOutput.IsChecked = TaskbarSettings.Flag("WidgetOutput", true);
        Remember.IsChecked = settings.RememberVolumes;
        Populate(Output, false, settings.OutputId);
        Populate(Input, true, settings.MicrophoneId);
        _loading = false;
    }

    private static void Populate(ComboBox list, bool microphone, string selected)
    {
        list.Items.Clear();
        list.Items.Add(new ComboBoxItem { Content = Loc.T("Windows default"), Tag = "" });
        try
        {
            foreach (var (id, name) in CoreAudio.Choices(microphone))
                list.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        }
        catch (Exception ex) { Log.Error("Audio devices", ex); }
        var active = list.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == selected);
        if (active == null)
        {
            active = new ComboBoxItem { Tag = selected, Content = Loc.T("Selected device is disconnected") };
            list.Items.Add(active);
        }
        list.SelectedItem = active;
    }

    private void WidgetChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        TaskbarSettings.Set("WidgetMixer", MixerLocation.SelectedIndex);
        TaskbarSettings.Set("WidgetMic", WidgetMic.IsChecked == true ? 1 : 0);
        TaskbarSettings.Set("WidgetOutput", WidgetOutput.IsChecked == true ? 1 : 0);
        TaskbarSettings.Commit();
    }

    private void AudioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string id } }) return;
        if (sender == Input) AppState.Current.Settings.MicrophoneId = id;
        else
        {
            AppState.Current.Settings.OutputId = id;
            ShellHost.Instance.RefreshOutput();
        }
        AppState.Current.Save();
    }

    private void RememberChanged(object sender, RoutedEventArgs e)
    {
        VolumeMemory.SetEnabled(Remember.IsChecked == true);
    }

    private void Mixer(object sender, RoutedEventArgs e) => ShellHost.Instance.ToggleMixer();
}
