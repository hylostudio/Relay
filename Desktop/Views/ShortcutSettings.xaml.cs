using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Relay.Desktop.Services;

namespace Relay.Desktop.Views;

public partial class ShortcutSettings : UserControl
{
    public ShortcutSettings() => InitializeComponent();

    private void LoadOptions(object sender, RoutedEventArgs e)
    {
        var settings = AppState.Current.Settings;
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

}
