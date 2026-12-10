using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Relay.Manager.Services;

namespace Relay.Manager.Views;

public partial class DiagnosticsPage : Page
{
    private DiagnosticsExport.Report? _report;
    private bool _collecting;

    public DiagnosticsPage()
    {
        InitializeComponent();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        LogPath.Text = Log.FilePath;
        if (_report == null) await CollectAsync(rescanMice: false);
    }

    private async Task CollectAsync(bool rescanMice)
    {
        if (_collecting) return;
        _collecting = true;
        Busy.Visibility = Visibility.Visible;
        RefreshButton.IsEnabled = ExportButton.IsEnabled = false;
        try
        {
            var devices = AppState.Current.Devices.ToList();
            _report = await Task.Run(() => DiagnosticsExport.Build(devices, rescanMice));
            ReportText.Text = DiagnosticsExport.ToText(_report);
        }
        catch (Exception ex)
        {
            Log.Error("Diagnostics", ex);
            ReportText.Text = "Collecting failed: " + ex.Message;
        }
        finally
        {
            _collecting = false;
            Busy.Visibility = Visibility.Collapsed;
            RefreshButton.IsEnabled = ExportButton.IsEnabled = true;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await CollectAsync(rescanMice: true);

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_report == null) await CollectAsync(rescanMice: true);
        if (_report == null) return;
        var dialog = new SaveFileDialog
        {
            FileName = $"Relay-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            Filter = "JSON (*.json)|*.json",
            DefaultExt = ".json",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, DiagnosticsExport.ToJson(_report));
            Info.Severity = Wpf.Ui.Controls.InfoBarSeverity.Success;
            Info.Title = "Saved";
            Info.Message = dialog.FileName;
        }
        catch (Exception ex)
        {
            Log.Error("Diagnostics export", ex);
            Info.Severity = Wpf.Ui.Controls.InfoBarSeverity.Error;
            Info.Title = "Could not save";
            Info.Message = ex.Message;
        }
        Info.IsOpen = true;
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Log.FilePath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open log folder", ex); }
    }
}
