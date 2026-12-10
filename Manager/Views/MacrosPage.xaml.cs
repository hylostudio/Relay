using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Relay.Manager.Services;
using Relay.Manager.Services.Macros;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Relay.Manager.Views;

public partial class MacrosPage : Page
{
    private sealed record StepItem(MacroStep Step)
    {
        public string Text => Step.Describe();
    }

    private Macro? _editing;          // a copy being edited
    private bool _isNew, _loading;
    private int _hotkeyVk;
    private MacroModifiers _hotkeyMods;
    private int _stepVk;
    private MacroModifiers _stepMods;
    private readonly List<MacroStep> _steps = new();

    public MacrosPage()
    {
        InitializeComponent();
        StepKindBox.SelectedIndex = 0;
    }

    private static List<Macro> Macros => AppState.Current.Settings.Macros;

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        EnabledSwitch.IsChecked = AppState.Current.Settings.MacrosEnabled;
        _loading = false;
        MacroEngine.Instance.RunningChanged += OnRunningChanged;
        RenderList();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        MacroEngine.Instance.RunningChanged -= OnRunningChanged;
        if (MacroEngine.Instance.Recording) MacroEngine.Instance.StopRecording(false);
    }

    private void OnRunningChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateRunning);

    private void UpdateRunning()
    {
        int n = MacroEngine.Instance.RunningCount;
        RunningText.Text = n == 0 ? "Turn all macros on or off at once" : $"{n} running now";
        StopAllButton.IsEnabled = n > 0;
    }

    private static void Commit()
    {
        AppState.Current.Save();
        MacroEngine.Instance.Load(Macros, AppState.Current.Settings.MacrosEnabled);
    }

    private void RenderList()
    {
        MacroList.Children.Clear();
        foreach (var m in Macros)
        {
            var macro = m;
            var card = new CardControl
            {
                Margin = new Thickness(0, 0, 0, 4),
                Icon = new SymbolIcon(m.TriggerKind == MacroTriggerKind.MouseButton ? SymbolRegular.CursorClick24 : SymbolRegular.Keyboard24),
                Header = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = m.Name, Style = (Style)FindResource("CardTitle") },
                        new TextBlock { Text = $"{m.TriggerText} · {m.RepeatText} · {m.Steps.Count} step{(m.Steps.Count == 1 ? "" : "s")}", Style = (Style)FindResource("CardDescription") },
                    },
                },
            };
            var toggle = new ToggleSwitch { IsChecked = m.Enabled, Margin = new Thickness(12, 0, 0, 0), ToolTip = "On / off" };
            toggle.Checked += (_, _) => { macro.Enabled = true; Commit(); };
            toggle.Unchecked += (_, _) => { macro.Enabled = false; Commit(); };
            var editButton = new Wpf.Ui.Controls.Button { Content = "Edit", Icon = new SymbolIcon(SymbolRegular.Edit24), Margin = new Thickness(0, 0, 6, 0) };
            editButton.Click += (_, _) => Edit(macro, isNew: false);
            var deleteButton = new Wpf.Ui.Controls.Button { Icon = new SymbolIcon(SymbolRegular.Delete24), Appearance = ControlAppearance.Transparent, ToolTip = "Delete" };
            deleteButton.Click += async (_, _) => await DeleteAsync(macro);
            card.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { editButton, deleteButton, toggle } };
            MacroList.Children.Add(card);
        }
        EmptyText.Visibility = Macros.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateRunning();
    }

    private async Task DeleteAsync(Macro macro)
    {
        var r = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new Wpf.Ui.SimpleContentDialogCreateOptions
        {
            Title = $"Delete \u201C{macro.Name}\u201D?", Content = "This cannot be undone.", PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
        });
        if (r != ContentDialogResult.Primary) return;
        MacroEngine.Instance.Stop(macro.Id);
        Macros.Remove(macro);
        Commit();
        RenderList();
        if (_editing?.Id == macro.Id) CloseEditor();
    }

    private void Enabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppState.Current.Settings.MacrosEnabled = EnabledSwitch.IsChecked == true;
        if (!AppState.Current.Settings.MacrosEnabled) MacroEngine.Instance.StopAll();
        Commit();
    }

    private void StopAll_Click(object sender, RoutedEventArgs e) => MacroEngine.Instance.StopAll();

    // ---- editor -------------------------------------------------------------------------------

    private void New_Click(object sender, RoutedEventArgs e) =>
        Edit(new Macro { Name = $"Macro {Macros.Count + 1}", TriggerKind = MacroTriggerKind.MouseButton, TriggerButton = MacroMouseButton.Forward }, isNew: true);

    private void Edit(Macro macro, bool isNew)
    {
        _editing = macro.Clone();
        _isNew = isNew;
        _loading = true;
        EditorTitle.Text = isNew ? "New macro" : "Edit macro";
        NameBox.Text = _editing.Name;
        HotkeyRadio.IsChecked = _editing.TriggerKind == MacroTriggerKind.Hotkey;
        MouseRadio.IsChecked = _editing.TriggerKind == MacroTriggerKind.MouseButton;
        _hotkeyVk = _editing.TriggerKind == MacroTriggerKind.Hotkey ? _editing.TriggerKey : 0;
        _hotkeyMods = _editing.TriggerKind == MacroTriggerKind.Hotkey ? _editing.TriggerModifiers : MacroModifiers.None;
        HotkeyBox.Text = _hotkeyVk == 0 ? "" : KeyNames.Combo(_hotkeyMods, _hotkeyVk);
        MouseButtonBox.SelectedIndex = (int)_editing.TriggerButton;
        var mouseMods = _editing.TriggerKind == MacroTriggerKind.MouseButton ? _editing.TriggerModifiers : MacroModifiers.None;
        MouseCtrl.IsChecked = mouseMods.HasFlag(MacroModifiers.Ctrl);
        MouseAlt.IsChecked = mouseMods.HasFlag(MacroModifiers.Alt);
        MouseShift.IsChecked = mouseMods.HasFlag(MacroModifiers.Shift);
        BlockCheck.IsChecked = _editing.BlockTrigger;
        RepeatBox.SelectedIndex = (int)_editing.Repeat;
        CountBox.Value = _editing.RepeatCount;
        RepeatDelayBox.Value = _editing.RepeatDelayMs;
        _steps.Clear();
        _steps.AddRange(_editing.Steps.Select(s => s.Clone()));
        RenderSteps();
        _loading = false;
        UpdateTriggerPanels();
        UpdateRepeatPanels();
        EditorPanel.Visibility = Visibility.Visible;
        EditorPanel.BringIntoView();
        NameBox.Focus();
    }

    private void CloseEditor()
    {
        if (MacroEngine.Instance.Recording) MacroEngine.Instance.StopRecording(false);
        RecordButton.Content = "Record keys";
        _editing = null;
        EditorPanel.Visibility = Visibility.Collapsed;
    }

    private void TriggerKind_Changed(object sender, RoutedEventArgs e) => UpdateTriggerPanels();

    private void UpdateTriggerPanels()
    {
        bool hotkey = HotkeyRadio.IsChecked == true;
        HotkeyPanel.Visibility = hotkey ? Visibility.Visible : Visibility.Collapsed;
        MousePanel.Visibility = hotkey ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Repeat_Changed(object sender, SelectionChangedEventArgs e) => UpdateRepeatPanels();

    private void UpdateRepeatPanels()
    {
        CountBox.Visibility = RepeatBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static (int Vk, MacroModifiers Mods)? Capture(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return null;
        var m = MacroModifiers.None;
        var wpf = Keyboard.Modifiers;
        if (wpf.HasFlag(ModifierKeys.Control)) m |= MacroModifiers.Ctrl;
        if (wpf.HasFlag(ModifierKeys.Alt)) m |= MacroModifiers.Alt;
        if (wpf.HasFlag(ModifierKeys.Shift)) m |= MacroModifiers.Shift;
        if (wpf.HasFlag(ModifierKeys.Windows)) m |= MacroModifiers.Win;
        if (KeyNames.IsModifier(vk)) return (vk, MacroModifiers.None);   // a modifier on its own (wait for the real key)
        return (vk, m);
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (Capture(e) is not { } c) return;
        if (KeyNames.IsModifier(c.Vk)) { HotkeyBox.Text = KeyNames.Modifiers(InputSimulatorMods()) + " + …"; return; }
        _hotkeyVk = c.Vk;
        _hotkeyMods = c.Mods;
        HotkeyBox.Text = KeyNames.Combo(c.Mods, c.Vk);
    }

    private void StepKeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (Capture(e) is not { } c) return;
        if (KeyNames.IsModifier(c.Vk)) { StepKeyBox.Text = KeyNames.Modifiers(InputSimulatorMods()) + " + …"; return; }
        _stepVk = c.Vk;
        _stepMods = c.Mods;
        StepKeyBox.Text = KeyNames.Combo(c.Mods, c.Vk);
    }

    private static MacroModifiers InputSimulatorMods()
    {
        var m = MacroModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) m |= MacroModifiers.Ctrl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) m |= MacroModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) m |= MacroModifiers.Shift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) m |= MacroModifiers.Win;
        return m;
    }

    private void StepKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        int k = StepKindBox.SelectedIndex;
        StepKeyBox.Visibility = k == 0 ? Visibility.Visible : Visibility.Collapsed;
        StepTextBox.Visibility = k is 1 or 8 ? Visibility.Visible : Visibility.Collapsed;
        StepNumberBox.Visibility = k is 2 or 6 ? Visibility.Visible : Visibility.Collapsed;
        StepChoiceBox.Visibility = k is 3 or 4 or 5 or 6 or 7 ? Visibility.Visible : Visibility.Collapsed;
        StepChoiceBox.Items.Clear();
        if (k is 3 or 4 or 5) foreach (var b in new[] { "Left", "Right", "Middle", "Back", "Forward" }) StepChoiceBox.Items.Add(b);
        if (k == 6) { StepChoiceBox.Items.Add("Up"); StepChoiceBox.Items.Add("Down"); StepNumberBox.Value = 3; }
        if (k == 7) foreach (var (name, _) in KeyNames.MediaKeys) StepChoiceBox.Items.Add(name);
        if (k == 2) StepNumberBox.Value = 100;
        if (StepChoiceBox.Items.Count > 0) StepChoiceBox.SelectedIndex = 0;
        StepTextBox.PlaceholderText = k == 8 ? @"C:\Program Files\App\app.exe or https://…" : "Text to type (Enter makes a new line)";
    }

    private void AddStep_Click(object sender, RoutedEventArgs e)
    {
        int k = StepKindBox.SelectedIndex;
        int choice = Math.Max(0, StepChoiceBox.SelectedIndex);
        int number = (int)Math.Round(StepNumberBox.Value ?? 0);
        MacroStep? step = k switch
        {
            0 when _stepVk != 0 => new MacroStep { Kind = MacroStepKind.KeyPress, Key = _stepVk, Modifiers = _stepMods },
            1 when StepTextBox.Text.Length > 0 => new MacroStep { Kind = MacroStepKind.Text, Text = StepTextBox.Text },
            2 => new MacroStep { Kind = MacroStepKind.Delay, DelayMs = Math.Clamp(number, 1, 600_000) },
            3 => new MacroStep { Kind = MacroStepKind.MouseClick, Button = (MacroClickButton)choice },
            4 => new MacroStep { Kind = MacroStepKind.MouseDown, Button = (MacroClickButton)choice },
            5 => new MacroStep { Kind = MacroStepKind.MouseUp, Button = (MacroClickButton)choice },
            6 => new MacroStep { Kind = MacroStepKind.Scroll, Amount = Math.Clamp(Math.Abs(number), 1, 50) * (choice == 0 ? 1 : -1) },
            7 => new MacroStep { Kind = MacroStepKind.KeyPress, Key = KeyNames.MediaKeys[choice].Key },
            8 when !string.IsNullOrWhiteSpace(StepTextBox.Text) => new MacroStep { Kind = MacroStepKind.Launch, Text = StepTextBox.Text.Trim() },
            _ => null,
        };
        if (step == null)
        {
            AppState.Current.Notify("Nothing to add", k == 0 ? "Click the key box and press the keys first." : "Fill in the step first.", isError: true);
            return;
        }
        int at = StepList.SelectedIndex >= 0 ? StepList.SelectedIndex + 1 : _steps.Count;
        _steps.Insert(at, step);
        RenderSteps(at);
        if (k is 1 or 8) StepTextBox.Text = "";
    }

    private void RenderSteps(int select = -1)
    {
        StepList.ItemsSource = _steps.Select(s => new StepItem(s)).ToList();
        if (select >= 0 && select < _steps.Count) StepList.SelectedIndex = select;
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int by)
    {
        int i = StepList.SelectedIndex, j = i + by;
        if (i < 0 || j < 0 || j >= _steps.Count) return;
        (_steps[i], _steps[j]) = (_steps[j], _steps[i]);
        RenderSteps(j);
    }

    private void RemoveStep_Click(object sender, RoutedEventArgs e)
    {
        int i = StepList.SelectedIndex;
        if (i < 0) return;
        _steps.RemoveAt(i);
        RenderSteps(Math.Min(i, _steps.Count - 1));
    }

    private void ClearSteps_Click(object sender, RoutedEventArgs e)
    {
        _steps.Clear();
        RenderSteps();
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        var engine = MacroEngine.Instance;
        if (!engine.Recording)
        {
            engine.StartRecording();
            RecordButton.Content = "Stop recording";
            AppState.Current.Notify("Recording", "Type the keys now (in any app). Click Stop recording when you are done.");
            return;
        }
        var recorded = engine.StopRecording(RecordDelaysCheck.IsChecked == true);
        RecordButton.Content = "Record keys";
        // The click on "Stop recording" itself is a mouse click, so nothing extra was recorded.
        _steps.AddRange(recorded);
        RenderSteps(_steps.Count - 1);
    }

    private bool Collect()
    {
        if (_editing == null) return false;
        var m = _editing;
        m.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Macro" : NameBox.Text.Trim();
        m.TriggerKind = HotkeyRadio.IsChecked == true ? MacroTriggerKind.Hotkey : MacroTriggerKind.MouseButton;
        if (m.TriggerKind == MacroTriggerKind.Hotkey)
        {
            m.TriggerKey = _hotkeyVk;
            m.TriggerModifiers = _hotkeyMods;
        }
        else
        {
            m.TriggerKey = 0;
            m.TriggerButton = (MacroMouseButton)Math.Max(0, MouseButtonBox.SelectedIndex);
            m.TriggerModifiers = (MouseCtrl.IsChecked == true ? MacroModifiers.Ctrl : 0) | (MouseAlt.IsChecked == true ? MacroModifiers.Alt : 0) |
                                 (MouseShift.IsChecked == true ? MacroModifiers.Shift : 0);
        }
        m.BlockTrigger = BlockCheck.IsChecked == true;
        m.Repeat = (MacroRepeat)Math.Max(0, RepeatBox.SelectedIndex);
        m.RepeatCount = (int)Math.Clamp(CountBox.Value ?? 2, 1, 1000);
        m.RepeatDelayMs = (int)Math.Clamp(RepeatDelayBox.Value ?? 30, 0, 60_000);
        m.Steps = _steps.Select(s => s.Clone()).ToList();
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!Collect() || _editing == null) return;
        var m = _editing;
        if (m.TriggerKind == MacroTriggerKind.Hotkey && m.TriggerKey == 0)
        {
            AppState.Current.Notify("Pick a shortcut", "Click the shortcut box and press the keys that should start the macro.", isError: true);
            return;
        }
        var clash = Macros.FirstOrDefault(x => x.Id != m.Id && x.TriggerKind == m.TriggerKind && x.TriggerModifiers == m.TriggerModifiers &&
                                               (m.TriggerKind == MacroTriggerKind.Hotkey ? x.TriggerKey == m.TriggerKey : x.TriggerButton == m.TriggerButton));
        if (clash != null)
        {
            AppState.Current.Notify("Already in use", $"\u201C{clash.Name}\u201D starts with {clash.TriggerText}.", isError: true);
            return;
        }
        int i = Macros.FindIndex(x => x.Id == m.Id);
        if (i >= 0) Macros[i] = m; else Macros.Add(m);
        Commit();
        CloseEditor();
        RenderList();
        AppState.Current.Notify("Macro saved", $"{m.Name}: {m.TriggerText}");
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!Collect() || _editing == null || _editing.Steps.Count == 0) return;
        var copy = _editing.Clone();
        copy.Id = Guid.NewGuid();
        copy.Repeat = copy.Repeat is MacroRepeat.WhileHeld or MacroRepeat.Toggle ? MacroRepeat.Once : copy.Repeat;
        copy.TriggerModifiers = MacroModifiers.None;
        AppState.Current.Notify("Trying the macro", "Click into the app you want to try it in. It starts in 3 seconds.");
        await Task.Delay(3000);
        MacroEngine.Instance.Start(copy);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseEditor();
}
