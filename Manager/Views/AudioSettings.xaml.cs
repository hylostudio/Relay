using System.Windows;
using System.Windows.Controls;
using Relay.Manager.Services;
using Relay.Manager.Services.Audio;
using Relay.Manager.Shell;

namespace Relay.Manager.Views;

public partial class AudioSettings : UserControl
{
    private bool _loading = true;

    public AudioSettings() => InitializeComponent();

    private void LoadOptions(object sender, RoutedEventArgs e)
    {
        _loading = true;
        var settings = AppState.Current.Settings;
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

    private void AudioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string id } }) return;
        if (sender == Input) AppState.Current.Settings.MicrophoneId = id;
        else AppState.Current.Settings.OutputId = id;
        AppState.Current.Save();
    }

    private void RememberChanged(object sender, RoutedEventArgs e)
    {
        VolumeMemory.SetEnabled(Remember.IsChecked == true);
    }

    private void Mixer(object sender, RoutedEventArgs e) => ShellHost.Instance.ToggleMixer();
}
