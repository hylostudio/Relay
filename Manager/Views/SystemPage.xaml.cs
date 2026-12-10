using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Relay.Manager.Models;
using Relay.Manager.Services;
using Wpf.Ui.Extensions;

namespace Relay.Manager.Views;

/// <summary>One drive on the System page; its switch and limit write straight to the settings.</summary>
public sealed class DriveSettingRow
{
    private static readonly int[] Steps = { 70, 75, 80, 85, 90, 92, 95, 97, 98 };
    private readonly DriveWarning _warning;

    public DriveSettingRow(DriveStatus drive, DriveWarning warning, Brush bar)
    {
        Drive = drive;
        _warning = warning;
        Bar = bar;
        Thresholds = Steps.Contains(warning.ThresholdPercent) ? Steps : Steps.Append(warning.ThresholdPercent).Order().ToArray();
    }

    public DriveStatus Drive { get; }
    public Brush Bar { get; }
    public string Title => Drive.Title;
    public int Percent => Drive.Percent;
    public string Summary => $"{Drive.Summary} · {Drive.Percent}% used";
    public IReadOnlyList<int> Thresholds { get; }

    public bool Enabled
    {
        get => _warning.Enabled;
        set { _warning.Enabled = value; AppState.Current.Save(); }
    }

    public int Threshold
    {
        get => _warning.ThresholdPercent;
        set
        {
            _warning.ThresholdPercent = Math.Clamp(value, 50, 99);
            _warning.LastWarnedUtc = null;  // a new limit gets a fresh warning
            AppState.Current.Save();
        }
    }
}

public partial class SystemPage : Page
{
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _loading = true;

    public SystemPage()
    {
        InitializeComponent();
        _memoryTimer.Tick += (_, _) => RenderMemory();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        try { UpdateRecycle(); } catch (Exception ex) { Log.Error("Recycle Bin size", ex); }
        _loading = true;
        var s = AppState.Current.Settings;
        DeepSwitch.IsChecked = s.MemoryDeepClean;
        OldOnlyCheck.IsChecked = s.TempOnlyOld;
        AgeCombo.SelectedItem = AgeCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.TempMinimumAgeHours.ToString()) ?? AgeCombo.Items[0];
        WindowsTempCheck.IsChecked = s.TempIncludeWindowsTemp;
        RecycleCheck.IsChecked = s.TempIncludeRecycleBin;
        StorageSwitch.IsChecked = s.StorageWarnings;
        SnoozeBox.SelectedItem = SnoozeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.StorageSnoozeHours.ToString())
                                 ?? SnoozeBox.Items[2];
        AwakeSwitch.IsChecked = PowerTools.KeepAwake;
        RenderPlans();
        _loading = false;

        TempRoots.Text = string.Join(Environment.NewLine, TempTools.Roots(s));
        SystemActions.Changed += OnActionsChanged;
        StorageMonitor.Instance.Updated += OnStorageUpdated;
        RenderMemory();
        RenderTemp();
        RenderDrives();
        _memoryTimer.Start();
        _ = StorageMonitor.Instance.CheckAsync(notify: false);
        if (TempTools.LastScan == null && !SystemActions.TempBusy) _ = ScanAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _memoryTimer.Stop();
        SystemActions.Changed -= OnActionsChanged;
        StorageMonitor.Instance.Updated -= OnStorageUpdated;
    }

    private void OnActionsChanged(object? sender, EventArgs e)
    {
        RenderMemory();
        RenderTemp();
    }

    private void OnStorageUpdated(object? sender, EventArgs e) => RenderDrives();

    private void RenderMemory()
    {
        var m = MemoryTools.Read();
        MemoryPercent.Text = $"{m.Percent}%";
        MemoryBar.Value = m.Percent;
        MemoryDetail.Text = $"{Format.Bytes(m.Used)} of {Format.Bytes(m.Total)} used · {Format.Bytes(m.Available)} available";
        MemoryButton.IsEnabled = !SystemActions.MemoryBusy;
        MemoryButton.Content = SystemActions.MemoryBusy ? "Cleaning…" : "Free up memory";
        var last = SystemActions.LastMemory;
        MemoryResult.Text = last == null ? "" : $"Last time: {last.Summary} · {last.Note}";
        MemoryResult.Visibility = last == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderTemp()
    {
        bool busy = SystemActions.TempBusy;
        TempButton.IsEnabled = !busy;
        ScanButton.IsEnabled = !busy;
        TempButton.Content = busy ? "Cleaning…" : "Clean now";
        var scan = TempTools.LastScan;
        var last = SystemActions.LastTemp;
        string text = scan == null ? "Not checked yet" : scan.Bytes == 0 && scan.RecycleItems == 0 ? "Nothing to clean" : $"{scan.Summary} can be removed";
        if (last != null) text += $" · last clean: {last.Summary}";
        TempSummary.Text = text;
    }

    private void RenderDrives()
    {
        var s = AppState.Current.Settings;
        Brush accent = TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Brushes.DodgerBlue;
        Brush caution = TryFindResource("SystemFillColorCautionBrush") as Brush ?? Brushes.Orange;
        Brush critical = TryFindResource("SystemFillColorCriticalBrush") as Brush ?? Brushes.Red;
        DriveList.ItemsSource = StorageMonitor.Instance.Drives.Select(d =>
        {
            var w = Services.StorageMonitor.SettingFor(s, d.Root);
            var bar = d.Percent >= w.ThresholdPercent ? critical : d.Percent >= w.ThresholdPercent - 10 ? caution : accent;
            return new DriveSettingRow(d, w, bar);
        }).ToList();
    }

    private void RenderPlans()
    {
        var plans = PowerTools.Plans();
        PlanBox.ItemsSource = plans;
        PlanBox.SelectedItem = plans.FirstOrDefault(p => p.Active);
        PlanBox.IsEnabled = plans.Count > 0;
    }

    private async Task ScanAsync()
    {
        ScanButton.IsEnabled = false;
        TempSummary.Text = "Checking…";
        try { await TempTools.ScanAsync(AppState.Current.Settings); }
        catch (Exception ex) { Log.Error("Temp scan", ex); }
        ScanButton.IsEnabled = true;
        RenderTemp();
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppState.Current.Settings;
        s.MemoryDeepClean = DeepSwitch.IsChecked == true;
        bool tempChanged = s.TempOnlyOld != (OldOnlyCheck.IsChecked == true) || s.TempIncludeWindowsTemp != (WindowsTempCheck.IsChecked == true)
                           || s.TempIncludeRecycleBin != (RecycleCheck.IsChecked == true);
        s.TempOnlyOld = OldOnlyCheck.IsChecked == true;
        s.TempIncludeWindowsTemp = WindowsTempCheck.IsChecked == true;
        s.TempIncludeRecycleBin = RecycleCheck.IsChecked == true;
        s.StorageWarnings = StorageSwitch.IsChecked == true;
        AppState.Current.Save();
        if (tempChanged)
        {
            TempRoots.Text = string.Join(Environment.NewLine, TempTools.Roots(s));
            _ = ScanAsync();
        }
    }

    private void Age_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AgeCombo.SelectedItem is not ComboBoxItem { Tag: string tag } || !int.TryParse(tag, out int hours)) return;
        AppState.Current.Settings.TempMinimumAgeHours = hours; AppState.Current.Save(); _ = ScanAsync();
    }

    private void Snooze_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SnoozeBox.SelectedItem is not ComboBoxItem { Tag: string tag } || !int.TryParse(tag, out int hours)) return;
        AppState.Current.Settings.StorageSnoozeHours = hours;
        AppState.Current.Save();
    }

    private void Memory_Click(object sender, RoutedEventArgs e) => _ = SystemActions.FreeMemoryAsync();
    private void Temp_Click(object sender, RoutedEventArgs e) => _ = SystemActions.CleanTempAsync();
    private void Scan_Click(object sender, RoutedEventArgs e) => _ = ScanAsync();
    private void CheckDrives_Click(object sender, RoutedEventArgs e) => _ = StorageMonitor.Instance.CheckAsync(notify: true);

    private void OpenTemp_Click(object sender, RoutedEventArgs e) => Open(Path.GetTempPath());
    private void StorageSettings_Click(object sender, RoutedEventArgs e) => Open("ms-settings:storagesense");

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { AppState.Current.Notify("Could not open it", ex.Message, isError: true); }
    }

    private void Plan_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PlanBox.SelectedItem is not PowerPlan plan || plan.Active) return;
        if (PowerTools.Activate(plan.Id)) AppState.Current.Notify("Power plan", $"{plan.Name} is now active");
        else AppState.Current.Notify("Power plan", "Windows did not switch the plan.", isError: true);
        _loading = true;
        RenderPlans();
        _loading = false;
    }

    private void Awake_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        PowerTools.SetKeepAwake(AwakeSwitch.IsChecked == true);
    }

    // ---- quick fixes ------------------------------------------------------------------------------

    private void UpdateRecycle()
    {
        var (bytes, items) = QuickFixes.RecycleBinSize();
        RecycleText.Text = items == 0
            ? Loc.T("The Recycle Bin is empty.")
            : Loc.F("{0} items, {1:0.#} MB. Deletes them for good.", items, bytes / 1048576.0);
        RecycleButton.IsEnabled = items > 0;
    }

    private async void Recycle_Click(object sender, RoutedEventArgs e)
    {
        var result = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new Wpf.Ui.SimpleContentDialogCreateOptions
        {
            Title = Loc.T("Empty the Recycle Bin?"),
            Content = Loc.T("The files in the Recycle Bin are deleted permanently and cannot be restored."),
            PrimaryButtonText = Loc.T("Empty"),
            CloseButtonText = Loc.T("Cancel"),
        });
        if (result != Wpf.Ui.Controls.ContentDialogResult.Primary) return;
        bool ok = await Task.Run(QuickFixes.EmptyRecycleBin);
        AppState.Current.Notify(ok ? Loc.T("Recycle Bin emptied") : Loc.T("The Recycle Bin was not emptied"), "", isError: !ok);
        UpdateRecycle();
    }

    private void Dns_Click(object sender, RoutedEventArgs e)
    {
        bool ok = QuickFixes.FlushDns();
        AppState.Current.Notify(ok ? Loc.T("DNS cache flushed") : Loc.T("The DNS cache was not flushed"), "", isError: !ok);
    }

    private void Clipboard_Click(object sender, RoutedEventArgs e)
    {
        bool ok = QuickFixes.ClearClipboard();
        AppState.Current.Notify(ok ? Loc.T("Clipboard cleared") : Loc.T("The clipboard was only partly cleared"), "", isError: !ok);
    }

    private async void Audio_Click(object sender, RoutedEventArgs e)
    {
        AudioButton.IsEnabled = false;
        try
        {
            bool ok = await QuickFixes.RestartAudioAsync();
            AppState.Current.Notify(ok ? Loc.T("Windows Audio restarted") : Loc.T("Windows Audio was not restarted"), "", isError: !ok);
        }
        catch (Exception ex) { Log.Error("Restart audio", ex); }
        finally { AudioButton.IsEnabled = true; }
    }

    private void Lock_Click(object sender, RoutedEventArgs e) => QuickFixes.Lock();

    private void Sleep_Click(object sender, RoutedEventArgs e) => QuickFixes.Sleep();

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string uri }) QuickFixes.OpenSettings(uri);
    }

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        var result = await AppState.Current.Dialogs.ShowSimpleDialogAsync(new Wpf.Ui.SimpleContentDialogCreateOptions
        {
            Title = "Restart Windows Explorer?",
            Content = "The taskbar disappears for a few seconds and open File Explorer windows close.",
            PrimaryButtonText = "Restart",
            CloseButtonText = "Cancel",
        });
        if (result != Wpf.Ui.Controls.ContentDialogResult.Primary) return;
        ExplorerButton.IsEnabled = false;
        try { await PowerTools.RestartExplorerAsync(); }
        catch (Exception ex) { Log.Error("Restart Explorer", ex); AppState.Current.Notify("Explorer was not restarted", ex.Message, isError: true); }
        finally { ExplorerButton.IsEnabled = true; }
    }
}
