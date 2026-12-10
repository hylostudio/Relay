using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Text.Json;
using Relay.Manager.Services;
using Button = System.Windows.Controls.Button;
namespace Relay.Manager.Views;
public sealed class HardwarePage : Page
{
    private readonly TextBox _output = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 350, BorderThickness = new Thickness(0) };
    private readonly Button _refresh = new() { Content = "Refresh hardware", Margin = new Thickness(0,8,0,8) };
    public HardwarePage()
    {
        var root = new StackPanel { Margin = new Thickness(16), MaxWidth = 1000 };
        root.Children.Add(new TextBlock { Text = "Hardware information", FontSize = 26 });
        root.Children.Add(new TextBlock { Text = "CPU, GPU, motherboard, BIOS, memory and storage · Windows hardware inventory" });
        var memory = new Button { Content = "Top RAM usage", Margin = new Thickness(0,4,0,4) }; memory.Click += async (_, _) => { if (!_refresh.IsEnabled) return; _output.Text = await Task.Run(() => { var rows = new List<(string Name,long Bytes)>(); foreach(var proc in Process.GetProcesses()) { using(proc) { try { rows.Add((proc.ProcessName,proc.WorkingSet64)); } catch {} } } return "Combined working set by process name (shared memory may be counted more than once)\n" + string.Join("\n", rows.GroupBy(r=>r.Name, StringComparer.OrdinalIgnoreCase).Select(g=>(Name:g.Key, Bytes:g.Sum(r=>r.Bytes), Count:g.Count())).OrderByDescending(r=>r.Bytes).Select(r=>$"{r.Name} ({r.Count}) · {Format.Bytes(r.Bytes)}")); }); }; root.Children.Add(memory); root.Children.Add(_refresh); _output.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; _output.MaxHeight = 620; root.Children.Add(_output); Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _refresh.Click += async (_, _) => await Refresh(); Loaded += async (_, _) => { if (string.IsNullOrEmpty(_output.Text)) await Refresh(); };
    }
    private async Task Refresh()
    {
        if (!_refresh.IsEnabled) return; _refresh.IsEnabled = false; _output.Text = "Reading hardware…";
        try
        {
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-NonInteractive"); info.ArgumentList.Add("-Command");
            info.ArgumentList.Add("$ErrorActionPreference='Stop'; $sections=[ordered]@{CPU=@('Win32_Processor','Name','Manufacturer','NumberOfCores','NumberOfLogicalProcessors','MaxClockSpeed','SocketDesignation');GPU=@('Win32_VideoController','Name','DriverVersion','VideoProcessor','CurrentHorizontalResolution','CurrentVerticalResolution','CurrentRefreshRate');Motherboard=@('Win32_BaseBoard','Manufacturer','Product','Version');BIOS=@('Win32_BIOS','Manufacturer','SMBIOSBIOSVersion','ReleaseDate');Memory=@('Win32_PhysicalMemory','Manufacturer','PartNumber','Capacity','Speed','ConfiguredClockSpeed','DeviceLocator');Storage=@('Win32_DiskDrive','Model','Size','InterfaceType','MediaType');Windows=@('Win32_OperatingSystem','Caption','Version','BuildNumber','OSArchitecture');Network=@('Win32_NetworkAdapter','Name','MACAddress','Speed')}; foreach($k in $sections.Keys){ Write-Output ('--- '+$k+' ---'); $spec=$sections[$k]; try { foreach($item in (Get-CimInstance $spec[0])) { if($k -eq 'Network' -and !$item.NetEnabled){continue}; foreach($field in $spec[1..($spec.Count-1)]) { $v=$item.$field; if($null -ne $v -and \"$v\" -ne '') { if($field -in @('Capacity','Size')){$v=('{0:N2} GiB' -f ($v/1GB))}; Write-Output ($field+': '+$v) } }; Write-Output '' } } catch { Write-Output $_.Exception.Message } }");
            using var p = Process.Start(info) ?? throw new InvalidOperationException("Could not start hardware query");
            var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { await p.WaitForExitAsync(timeout.Token); } catch (OperationCanceledException) { if (!p.HasExited) p.Kill(true); throw new TimeoutException("Hardware query timed out"); }
            _output.Text = (await output) + (await error);
        }
        catch (Exception ex) { _output.Text = ex.Message; } finally { _refresh.IsEnabled = true; }
    }
}
