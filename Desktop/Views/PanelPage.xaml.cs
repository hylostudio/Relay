using System.Windows;
using System.Windows.Controls;
using Relay.Desktop.Services;
using Relay.Desktop.Shell;

namespace Relay.Desktop.Views;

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
        _loading = false;
    }

    private void LayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppState.Current.Settings.PanelColumns = Columns.SelectedIndex + 2;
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
}
