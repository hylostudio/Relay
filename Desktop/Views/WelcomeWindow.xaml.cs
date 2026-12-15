using System.Windows;
using Relay.Desktop.Services;

namespace Relay.Desktop.Views;

public partial class WelcomeWindow : Window
{
    public WelcomeWindow()
    {
        InitializeComponent();
        var settings = AppState.Current.Settings;
        Taskbar.IsChecked = TaskbarSettings.ShowOnTaskbar;
        History.IsChecked = settings.RecordHistory;
        Alerts.IsChecked = settings.LowBatteryFlyouts;
        Startup.IsChecked = SignIn.Enabled;
        Updates.IsChecked = settings.AutoUpdate;
        Closed += (_, _) =>
        {
            settings.SetupComplete = true;
            AppState.Current.Save();
            AppState.Current.Reload();
            UpdateService.Schedule(checkNow: true);
        };
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        var settings = AppState.Current.Settings;
        try
        {
            if (SignIn.Enabled != (Startup.IsChecked == true))
                SignIn.SetEnabled(Startup.IsChecked == true);
            TaskbarSettings.ShowOnTaskbar = Taskbar.IsChecked == true;
            TaskbarSettings.Commit();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Relay"); return; }
        settings.RecordHistory = History.IsChecked == true;
        settings.LowBatteryFlyouts = Alerts.IsChecked == true;
        settings.AutoUpdate = Updates.IsChecked == true;
        Close();
    }

    private void Skip(object sender, RoutedEventArgs e) => Close();
}
