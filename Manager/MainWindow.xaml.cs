using System.Windows;
using Relay.Manager.Services;
using Relay.Manager.Shell;
using Relay.Manager.Views;
using Wpf.Ui.Controls;

namespace Relay.Manager;

public partial class MainWindow : FluentWindow
{
    private bool _allowExit;
    private bool _navigated;

    public MainWindow()
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.Backdrop(AppState.Current.Settings);
        foreach (var item in RootNavigation.MenuItems.OfType<NavigationViewItem>()
                     .Concat(RootNavigation.FooterMenuItems.OfType<NavigationViewItem>()))
        {
            if (item.Icon is not SymbolIcon icon) continue;
            var button = new Button
            {
                Icon = new SymbolIcon(icon.Symbol), ToolTip = item.Content, Tag = item,
                Margin = new Thickness(3, 2, 3, 6), Width = 42, Height = 36, Padding = new Thickness(0)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, Loc.T(item.Content.ToString()!));
            button.Click += (_, _) => RootNavigation.Navigate(item.TargetPageType!);
            TopBar.Children.Add(button);
        }
        RootNavigation.SelectionChanged += (_, _) => HighlightPage();
        ApplyNavigation();
        AppState.Current.NavigationRequested += (_, page) => Dispatcher.BeginInvoke(() => RootNavigation.Navigate(page));
    }

    private void HighlightPage()
    {
        foreach (Button button in TopBar.Children)
            button.Appearance = ReferenceEquals(button.Tag, RootNavigation.SelectedItem)
                ? ControlAppearance.Primary : ControlAppearance.Transparent;
    }

    private void TogglePane(object sender, RoutedEventArgs e) => RootNavigation.IsPaneOpen = !RootNavigation.IsPaneOpen;

    internal void ApplyNavigation()
    {
        var settings = AppState.Current.Settings;
        bool top = settings.TopNavigation;
        Brand.Margin = new Thickness(top ? 16 : 52, 0, 0, 0);
        TopBar.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
        PaneButton.Visibility = top ? Visibility.Collapsed : Visibility.Visible;
        RootNavigation.IsPaneVisible = !top;
        RootNavigation.IsPaneOpen = !top && !settings.CompactNavigation;
        HighlightPage();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AppState.Current.Snackbar.SetSnackbarPresenter(SnackbarPresenter);
        AppState.Current.Dialogs.SetDialogHost(RootContentDialog);
        ThemeService.Apply(AppState.Current.Settings);
        if (!_navigated)
        {
            _navigated = true;
            RootNavigation.Navigate(App.StartPage ?? typeof(HomePage));
        }

        string? problem = MonitorBridge.EnsureMonitorStarted();
        if (problem != null) AppState.Current.Notify("Background monitor", problem, isError: true);
        App.ShowPendingNotice();
        if (!AppState.Current.Settings.SetupComplete)
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && !AppState.Current.Settings.SetupComplete)
                    new WelcomeWindow { Owner = this }.ShowDialog();
            });
    }

    /// <summary>Shows (and focuses) the window, optionally on another page.</summary>
    public void ShowManager(Type? page = null)
    {
        if (page != null)
        {
            if (_navigated) Dispatcher.BeginInvoke(() => RootNavigation.Navigate(page));
            else App.StartPage = page;  // first show: Window_Loaded opens it
        }
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;   // bring to front even when another app has focus
        Topmost = false;
        Focus();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowExit || !AppState.Current.Settings.CloseToTray)
        {
            Application.Current.Shutdown();
            return;
        }
        e.Cancel = true;
        Hide();
    }

    public void ExitManager()
    {
        _allowExit = true;
        Close();
    }
}
