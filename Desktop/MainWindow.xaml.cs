using System.Windows;
using Button = System.Windows.Controls.Button;
using Selector = System.Windows.Controls.Primitives.Selector;
using Relay.Desktop.Services;
using Relay.Desktop.Shell;
using Relay.Desktop.Views;
using Wpf.Ui.Controls;

namespace Relay.Desktop;

public partial class MainWindow : FluentWindow
{
    private bool _allowExit;
    private bool _navigated;

    public MainWindow()
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.Backdrop(AppState.Current.Settings);
        Host.Navigated += (_, _) =>
        {
            if (Host.CanGoBack) Host.RemoveBackEntry();
            PageScroll.ScrollToTop();
            HighlightPage();
        };
        ApplyNavigation();
        AppState.Current.NavigationRequested += (_, page) => Dispatcher.BeginInvoke(() => Navigate(page));
    }

    private static readonly (Type Page, string Title, SymbolRegular Icon)[] Routes =
    [
        (typeof(HomePage), "Home", SymbolRegular.Home24),
        (typeof(DevicesPage), "Devices", SymbolRegular.Apps24),
        (typeof(HardwarePage), "PC specifications", SymbolRegular.DeveloperBoard24),
        (typeof(SystemPage), "System tools", SymbolRegular.Toolbox24),
        (typeof(PanelPage), "Quick panel", SymbolRegular.GridDots24),
        (typeof(TaskbarPage), "Battery hub", SymbolRegular.TextboxAlignBottom24),
        (typeof(FlyoutsPage), "Flyouts", SymbolRegular.LockMultiple24),
        (typeof(DiagnosticsPage), "Diagnostics", SymbolRegular.Stethoscope24),
        (typeof(SettingsPage), "Settings", SymbolRegular.Settings24),
        (typeof(AboutPage), "About", SymbolRegular.Info24),
    ];

    private readonly Dictionary<Type, System.Windows.Controls.Page> _pages = new();
    private readonly List<Button> _links = new();
    private bool _compact;

    private void Navigate(Type type)
    {
        if (!_pages.TryGetValue(type, out var page))
            _pages[type] = page = (System.Windows.Controls.Page)Activator.CreateInstance(type)!;
        if (!ReferenceEquals(Host.Content, page)) Host.Navigate(page);
        else PageScroll.ScrollToTop();
    }

    private void HighlightPage()
    {
        var current = Host.Content?.GetType();
        if (current == typeof(DeviceSettingsPage) || current == typeof(LightingPage) || current == typeof(MousePage) || current == typeof(MacrosPage))
            current = typeof(DevicesPage);
        foreach (var button in _links)
            Selector.SetIsSelected(button, (Type)button.Tag == current);
    }

    private void TogglePane(object sender, RoutedEventArgs e)
    {
        _compact = !_compact;
        AppState.Current.Settings.CompactNavigation = _compact;
        AppState.Current.Save();
        if (Host.Content is SettingsPage settings) settings.SyncNavigation(_compact);
        DrawNavigation(false);
    }

    internal void ApplyNavigation()
    {
        var settings = AppState.Current.Settings;
        _compact = settings.CompactNavigation;
        DrawNavigation(settings.TopNavigation);
    }

    private void DrawNavigation(bool top)
    {
        Brand.Margin = new Thickness(top ? 16 : 52, 0, 0, 0);
        TopBar.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
        SideBar.Visibility = PaneButton.Visibility = top ? Visibility.Collapsed : Visibility.Visible;
        SideBar.Width = _compact ? 50 : 218;
        TopBar.Children.Clear();
        Menu.Children.Clear();
        Footer.Children.Clear();
        _links.Clear();
        bool icons = top || _compact;
        foreach (var (page, title, symbol) in Routes)
        {
            var target = top ? TopBar : page == typeof(SettingsPage) || page == typeof(AboutPage) || page == typeof(DiagnosticsPage) ? Footer : Menu;
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            row.Children.Add(new SymbolIcon(symbol) { FontSize = 17, VerticalAlignment = VerticalAlignment.Center });
            if (!icons) row.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = Loc.T(title), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
            });
            var button = new Button
            {
                Tag = page, Style = (Style)FindResource("NavigationLink"), Content = row,
                ToolTip = Loc.T(title), Height = 36, Width = icons ? 40 : double.NaN,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = icons ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                Margin = new Thickness(2, 2, 2, 2), Padding = new Thickness(icons ? 0 : 12, 0, 0, 0)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, Loc.T(title));
            button.Click += (_, _) => Navigate(page);
            target.Children.Add(button);
            _links.Add(button);
        }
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
            Navigate(App.StartPage ?? typeof(HomePage));
        }

        if (!AppState.Current.Settings.SetupComplete)
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && !AppState.Current.Settings.SetupComplete)
                    new WelcomeWindow { Owner = this }.ShowDialog();
            });
    }

    /// <summary>Shows (and focuses) the window, optionally on another page.</summary>
    public void ShowRelay(Type? page = null)
    {
        if (page != null)
        {
            if (_navigated) Dispatcher.BeginInvoke(() => Navigate(page));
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
