using System.Windows;
using System.Windows.Media;
using Relay.Manager.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Relay.Manager.Services;

/// <summary>Applies the Fluent theme, backdrop (Mica / Mica Alt / Acrylic) and accent colour.</summary>
public static class ThemeService
{
    public static WindowBackdropType Backdrop(ManagerSettings s) => s.Backdrop switch
    {
        "Acrylic" => WindowBackdropType.Acrylic,
        "Tabbed" => WindowBackdropType.Tabbed,
        "None" => WindowBackdropType.None,
        _ => WindowBackdropType.Mica,
    };

    public static ApplicationTheme Resolve(string mode) => mode switch
    {
        "Light" => ApplicationTheme.Light,
        "Dark" => ApplicationTheme.Dark,
        _ => ApplicationThemeManager.GetSystemTheme() switch
        {
            SystemTheme.Dark or SystemTheme.Glow or SystemTheme.CapturedMotion => ApplicationTheme.Dark,
            SystemTheme.HC1 or SystemTheme.HC2 or SystemTheme.HCBlack or SystemTheme.HCWhite => ApplicationTheme.HighContrast,
            _ => ApplicationTheme.Light,
        },
    };

    public static void Apply(ManagerSettings s)
    {
        var backdrop = Backdrop(s);
        var theme = Resolve(s.Theme);
        bool customAccent = TryAccent(s, out Color accent);
        ApplicationThemeManager.Apply(theme, backdrop, updateAccent: !customAccent);
        if (customAccent) ApplicationAccentColorManager.Apply(accent, theme);

        foreach (Window w in Application.Current.Windows)
        {
            if (w is not FluentWindow fw) continue;
            if (ReferenceEquals(w, Application.Current.MainWindow))
            {
                fw.WindowBackdropType = backdrop;
                if (s.Theme == "System") SystemThemeWatcher.Watch(fw, backdrop, updateAccents: !customAccent);
                else SystemThemeWatcher.UnWatch(fw);
            }
            else if (new System.Windows.Interop.WindowInteropHelper(fw).Handle != IntPtr.Zero)
            {
                // Quick panel and other pop-ups keep their own material (acrylic); only follow light/dark.
                WindowBackgroundManager.UpdateBackground(fw, theme, fw.WindowBackdropType);
            }
        }
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Raised after the theme or accent was applied (pop-up windows refresh their own colours).</summary>
    public static event EventHandler? ThemeChanged;

    /// <summary>Acrylic and Mica need the Windows 11 22H2 system backdrop API; older builds get a solid surface.</summary>
    public static bool SystemBackdropSupported => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>True when the taskbar uses the light theme (the taskbar can differ from the app theme).</summary>
    public static bool TaskbarIsLight
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
                return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
            }
            catch (Exception) { return false; }
        }
    }

    public static bool TryAccent(ManagerSettings s, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(s.AccentColor)) return false;
        if (!Rgb.RgbColor.TryParse(s.AccentColor, out var c)) return false;
        color = Color.FromRgb(c.R, c.G, c.B);
        return true;
    }

    public static Color ToMedia(Rgb.RgbColor c) => Color.FromRgb(c.R, c.G, c.B);
    public static Rgb.RgbColor FromMedia(Color c) => new(c.R, c.G, c.B);
}
