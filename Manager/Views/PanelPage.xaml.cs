using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Relay.Manager.Services;
using Relay.Manager.Services.Audio;
using Relay.Manager.Shell;

namespace Relay.Manager.Views;

public partial class PanelPage : Page
{
    private bool _loading = true;

    public PanelPage() => InitializeComponent();

    private void LoadOptions(object sender, RoutedEventArgs e)
    {
        _loading = true;
        var settings = AppState.Current.Settings;
        Columns.SelectedIndex = settings.PanelColumns - 2;
        Options.Children.Clear();
        foreach (var (key, label) in PanelLayout.Items)
        {
            var check = new CheckBox { Content = Loc.T(label), IsChecked = PanelLayout.Show(key), Margin = new Thickness(0, 3, 0, 3) };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) settings.HiddenPanelItems.Remove(key);
                else settings.HiddenPanelItems.Add(key);
                AppState.Current.Save();
            };
            Options.Children.Add(check);
        }
        Populate(Output, false, settings.OutputId);
        Populate(Input, true, settings.MicrophoneId);
        Bindings.Children.Clear();
        for (int i = 0; i < Shortcuts.Commands.Length; i++)
        {
            string key = Shortcuts.Commands[i].Name;
            string value = settings.Shortcuts.GetValueOrDefault(key, "");
            var field = new TextBox { IsReadOnly = true, Width = 205, Tag = i, HorizontalAlignment = HorizontalAlignment.Right,
                Text = value.Length == 0 ? Loc.T("Unassigned") : value + (Shortcuts.Current?.Active(i) == true ? "" : " (unavailable)") };
            field.PreviewKeyDown += Assign;
            System.Windows.Automation.AutomationProperties.SetName(field, Loc.T(key));
            var row = new DockPanel();
            row.Children.Add(new TextBlock { Text = Loc.T(key), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(field);
            Bindings.Children.Add(new Border { Style = (Style)FindResource("Surface"), Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(0, 0, 0, 4), Child = row });
        }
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

    private void Assign(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab || sender is not TextBox { Tag: int index } field) return;
        if (e.IsRepeat) { e.Handled = true; return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        string text = "";
        if (key is not (Key.Delete or Key.Back))
        {
            var modifiers = Keyboard.Modifiers;
            if ((modifiers & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Windows)) == 0) return;
            text = new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(key, modifiers)) ?? "";
        }
        if (Shortcuts.Current?.TrySet(index, text) != true)
        {
            AppState.Current.Notify("Shortcut unavailable", "Try another combination. Check Windows shortcuts and your macros.", true);
            return;
        }
        string name = Shortcuts.Commands[index].Name;
        var bindings = AppState.Current.Settings.Shortcuts;
        if (text == "") bindings.Remove(name);
        else bindings[name] = text;
        field.Text = text.Length == 0 ? Loc.T("Unassigned") : text;
        AppState.Current.Save();
    }

    private void LayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppState.Current.Settings.PanelColumns = Columns.SelectedIndex + 2;
        AppState.Current.Save();
    }

    private void AudioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string id } }) return;
        if (sender == Input) AppState.Current.Settings.MicrophoneId = id;
        else AppState.Current.Settings.OutputId = id;
        AppState.Current.Save();
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        AppState.Current.Settings.PanelColumns = 3;
        AppState.Current.Settings.HiddenPanelItems.Clear();
        AppState.Current.Save();
        LoadOptions(sender, e);
    }

    private void Preview(object sender, RoutedEventArgs e) => ShellHost.Instance.ShowPanel();
    private void Mixer(object sender, RoutedEventArgs e) => ShellHost.Instance.ToggleMixer();
}
