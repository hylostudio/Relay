using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Relay.Desktop.Models;
using Relay.Desktop.Services;
using Wpf.Ui.Controls;

namespace Relay.Desktop.Shell;

/// <summary>
/// The music card on the taskbar: album art, title, artist and play controls. Like the battery
/// widget it is a small top-level window that follows the taskbar; it is never parented into
/// Explorer's taskbar, so it cannot freeze or crash it.
/// </summary>
public partial class TaskbarMediaWindow : Window
{
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _progress = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Native.WinEventProc _hookProc;
    private IntPtr _hwnd, _foregroundHook, _locationHook, _switchHook, _menuHook;
    private bool _switching;
    private readonly DispatcherTimer _resync = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private uint _hookPid;
    private MediaInfo? _media;
    private bool _wanted, _hover, _probing, _concealed = true;
    private bool? _lightTaskbar;
    private Rect? _widgetsButton;
    private DateTime _widgetsProbeAt = DateTime.MinValue;
    private Native.RECT _lastTaskbar, _lastPlaced;

    public TaskbarMediaWindow()
    {
        InitializeComponent();
        _hookProc = OnWinEvent;
        Left = -32000;
        Top = -32000;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        };
        _follow.Tick += (_, _) => Reposition();
        _resync.Tick += (_, _) => { _resync.Stop(); Reposition(); };
        _progress.Tick += (_, _) => UpdateProgress();
        ProgressTrack.SizeChanged += (_, _) => UpdateProgress();
        Closed += (_, _) => Unhook();
    }

    public void ShowCard(MediaInfo media, RelaySettings s)
    {
        _media = media;
        _wanted = true;
        Render(media, s);
        if (!IsVisible) Show();
        _follow.Start();
        Reposition();
    }

    public void HideCard()
    {
        _wanted = false;
        _follow.Stop();
        _progress.Stop();
        Unhook();
        Conceal();
    }

    private void Render(MediaInfo m, RelaySettings s)
    {
        TitleText.Text = m.Title;
        ArtistText.Text = m.Subtitle;
        Card.ToolTip = string.Join("\n", new[] { m.Title, m.Artist, m.Album, m.AppName }.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct());
        if (m.Art != null)
        {
            Art.Background = new ImageBrush(m.Art) { Stretch = Stretch.UniformToFill };
            ArtGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            Art.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));
            ArtGlyph.Visibility = Visibility.Visible;
        }
        Buttons.Visibility = s.MediaCardButtons ? Visibility.Visible : Visibility.Collapsed;
        PrevButton.IsEnabled = m.CanPrevious;
        NextButton.IsEnabled = m.CanNext;
        PlayButton.IsEnabled = m.CanPlayPause;
        PlayGlyph.Symbol = m.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        ProgressTrack.Visibility = m.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgress();
        if (m.IsPlaying && m.Duration > TimeSpan.Zero) _progress.Start(); else _progress.Stop();
    }

    private void UpdateProgress()
    {
        var m = _media;
        if (m == null || m.Duration <= TimeSpan.Zero || ProgressTrack.ActualWidth <= 0) { ProgressFill.Width = 0; return; }
        double f = Math.Clamp(m.CurrentPosition.TotalSeconds / m.Duration.TotalSeconds, 0, 1);
        ProgressFill.Width = Math.Round(ProgressTrack.ActualWidth * f);
    }

    // ---- placement --------------------------------------------------------------------------

    private void Conceal()
    {
        if (_hwnd == IntPtr.Zero || _concealed) return;
        _concealed = true;
        Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_HIDEWINDOW);
    }

    private void Reposition()
    {
        if (!_wanted || _hwnd == IntPtr.Zero) return;
        IntPtr taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !Native.IsWindowVisible(taskbar) || !Native.GetWindowRect(taskbar, out var tb)) { Conceal(); return; }
        EnsureHooks(taskbar);
        var monitor = Native.MonitorOf(taskbar).rcMonitor;
        bool horizontal = tb.Width > tb.Height;
        int onScreen = Math.Min(tb.Bottom, monitor.Bottom) - Math.Max(tb.Top, monitor.Top);
        // Vertical taskbars are not supported; auto-hidden (slid away) or full-screen apps hide the card.
        if (!horizontal || tb.Height < 20 || onScreen < tb.Height - 2 || Native.FullscreenOn(taskbar, _hwnd) ||
            _switching || Native.TaskSwitcherActive()) { Conceal(); return; }

        var s = AppState.Current.Settings;
        double scale = Math.Max(96, Native.GetDpiForWindow(taskbar)) / 96.0;
        int h = Math.Max(24, tb.Height - (int)Math.Round(8 * scale));
        int w = (int)Math.Round(Math.Clamp(s.MediaCardWidth, 200, 420) * scale);
        int gap = (int)Math.Round(Math.Clamp(s.MediaCardOffset, 0, 600) * scale);
        int y = tb.Top + (tb.Height - h) / 2;
        int x;
        if (ResolvePosition(s) == "Right")
        {
            int right = tb.Right - (int)Math.Round(240 * scale);
            IntPtr tray = Native.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var t) && t.Width > 0) right = t.Left;
            IntPtr battery = Native.FindWindow("RelayWidget", null);
            if (battery != IntPtr.Zero && Native.IsWindowVisible(battery) && Native.GetWindowRect(battery, out var b) &&
                b.Width > 2 && b.Top < tb.Bottom && b.Bottom > tb.Top && b.Left < right)
                right = b.Left;
            x = right - gap - w;
        }
        else
        {
            int left = tb.Left + gap;
            if (_widgetsButton is { IsEmpty: false } wb && wb.Width > 0 && wb.Right < (tb.Left + tb.Right) / 2.0 && wb.Right > tb.Left)
                left = (int)Math.Ceiling(wb.Right) + gap;
            // The battery widget moves to this end when the app icons fill the right side.
            foreach (var title in new[] { "Relay taskbar status", "App volumes" })
            {
                IntPtr strip = Native.FindWindow("RelayWidget", title);
                if (strip != IntPtr.Zero && Native.IsWindowVisible(strip) && Native.GetWindowRect(strip, out var r) &&
                    r.Top < tb.Bottom && r.Bottom > tb.Top && r.Right < (tb.Left + tb.Right) / 2)
                    left = Math.Max(left, r.Right + gap);
            }
            x = left;
            bool moved = tb.Left != _lastTaskbar.Left || tb.Right != _lastTaskbar.Right || tb.Top != _lastTaskbar.Top;
            if (!_probing && (moved || DateTime.UtcNow - _widgetsProbeAt > TimeSpan.FromSeconds(60))) ProbeWidgetsButton(taskbar);
        }
        _lastTaskbar = tb;
        x = Math.Clamp(x, tb.Left, Math.Max(tb.Left, tb.Right - w));
        UpdateTheme();

        bool same = !_concealed && _lastPlaced.Left == x && _lastPlaced.Top == y && _lastPlaced.Right == x + w && _lastPlaced.Bottom == y + h;
        if (same && !Native.IsAbove(taskbar, _hwnd)) return;  // nothing changed and still above the taskbar
        _lastPlaced = new Native.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
        _concealed = false;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | Native.SWP_NOOWNERZORDER);
    }

    /// <summary>Auto picks the free space left of the centred taskbar icons, or the space next to the clock when the icons are on the left.</summary>
    private static string ResolvePosition(RelaySettings s)
    {
        if (s.MediaCardPosition is "Left" or "Right") return s.MediaCardPosition;
        if (Environment.OSVersion.Version.Build < 22000) return "Right"; // Windows 10: Start and the icons are on the left
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", false);
            return key?.GetValue("TaskbarAl") is int al && al == 0 ? "Right" : "Left";
        }
        catch (Exception) { return "Left"; }
    }

    /// <summary>Finds the Widgets (weather) button with UI Automation on a worker thread, so the card sits after it.</summary>
    private async void ProbeWidgetsButton(IntPtr taskbar)
    {
        _probing = true;
        try
        {
            _widgetsButton = await Task.Run(() =>
            {
                try
                {
                    var root = AutomationElement.FromHandle(taskbar);
                    var element = root?.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton"));
                    return element == null ? (Rect?)null : element.Current.BoundingRectangle;
                }
                catch (Exception) { return null; }
            });
        }
        finally
        {
            _probing = false;
            _widgetsProbeAt = DateTime.UtcNow;
        }
        Reposition();
    }

    private void UpdateTheme()
    {
        bool light = ThemeService.TaskbarIsLight;
        if (_lightTaskbar == light) return;
        _lightTaskbar = light;
        Resources["MediaForeground"] = Frozen(light ? Color.FromRgb(0x1B, 0x1B, 0x1B) : Colors.White);
        Resources["MediaHover"] = Frozen(light ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        Resources["MediaPressed"] = Frozen(light ? Color.FromArgb(0x0C, 0, 0, 0) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
        if (_hover) Card.Background = (Brush)Resources["MediaHover"];
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // ---- staying above the taskbar -------------------------------------------------------------

    private void EnsureHooks(IntPtr taskbar)
    {
        Native.GetWindowThreadProcessId(taskbar, out uint pid);
        if (_foregroundHook != IntPtr.Zero && pid == _hookPid) return;
        Unhook();
        _hookPid = pid;
        // Clicking the taskbar raises it above us: re-assert our place right after a foreground change.
        _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        // The taskbar moving (auto-hide, resolution change) - only Explorer's windows, so this stays cheap.
        _locationHook = Native.SetWinEventHook(Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _hookProc, pid, 0,
            Native.WINEVENT_OUTOFCONTEXT);
        // Alt+Tab, and tray menus that raise the taskbar over us.
        _switchHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_SWITCHSTART, Native.EVENT_SYSTEM_SWITCHEND, IntPtr.Zero, _hookProc, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        _menuHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_MENUSTART, Native.EVENT_SYSTEM_MENUPOPUPEND, IntPtr.Zero, _hookProc, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
    }

    private void Unhook()
    {
        if (_foregroundHook != IntPtr.Zero) Native.UnhookWinEvent(_foregroundHook);
        if (_locationHook != IntPtr.Zero) Native.UnhookWinEvent(_locationHook);
        if (_switchHook != IntPtr.Zero) Native.UnhookWinEvent(_switchHook);
        if (_menuHook != IntPtr.Zero) Native.UnhookWinEvent(_menuHook);
        _foregroundHook = _locationHook = _switchHook = _menuHook = IntPtr.Zero;
        _switching = false;
        _hookPid = 0;
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!_wanted) return;
        if (eventType == Native.EVENT_OBJECT_LOCATIONCHANGE)
        {
            if (idObject != Native.OBJID_WINDOW || Native.ClassOf(hwnd) != "Shell_TrayWnd") return;
        }
        if (eventType == Native.EVENT_SYSTEM_SWITCHSTART) { _switching = true; Conceal(); }
        if (eventType == Native.EVENT_SYSTEM_SWITCHEND) _switching = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, Reposition);
        // A menu or flyout raises the taskbar a moment after announcing itself: check again shortly.
        if (eventType != Native.EVENT_OBJECT_LOCATIONCHANGE) { _resync.Stop(); _resync.Start(); }
    }

    // ---- input -------------------------------------------------------------------------------

    private void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        _hover = true;
        Card.Background = (Brush)Resources["MediaHover"];
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        Card.Background = Frozen(Color.FromArgb(0x01, 0, 0, 0));
    }

    /// <summary>Opens the quick panel right above the card (not at the far right by the clock).</summary>
    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var r)) ShellHost.Instance.TogglePanel(r);
        else ShellHost.Instance.TogglePanel();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.PreviousAsync();
    private void Play_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.PlayPauseAsync();
    private void Next_Click(object sender, RoutedEventArgs e) => _ = MediaService.Instance.NextAsync();
}

/// <summary>Creates, updates and hides the taskbar music card as media sessions and settings change.</summary>
public sealed class TaskbarMediaHost
{
    private TaskbarMediaWindow? _window;
    private bool _started;

    public static TaskbarMediaHost Instance { get; } = new();

    public void Start()
    {
        if (_started) return;
        _started = true;
        MediaService.Instance.Changed += (_, _) => Update();
        Apply();
    }

    /// <summary>Call after the music card settings changed.</summary>
    public void Apply()
    {
        _ = MediaService.Instance.StartAsync();
        Update();
    }

    private void Update()
    {
        try
        {
            var s = AppState.Current.Settings;
            var m = MediaService.Instance.Current;
            bool want = s.MediaCardOnTaskbar && m != null && (m.IsPlaying || (s.MediaCardShowWhenPaused && m.IsPaused));
            if (!want)
            {
                _window?.HideCard();
                return;
            }
            _window ??= new TaskbarMediaWindow();
            _window.ShowCard(m!, s);
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar music card", ex);
        }
    }

    public void Shutdown()
    {
        _window?.Close();
        _window = null;
    }
}
