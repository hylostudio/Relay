using System.Threading;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Relay.Manager.Services;

public static class UpdateService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };
    private static readonly DispatcherTimer Timer = new();
    private static bool _busy;
    public static string Status { get; private set; } = "";
    public static event Action? Changed;
    public static Version? Available { get; private set; }

    static UpdateService()
    {
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-Updater/1.3");
        Timer.Tick += (_, _) => _ = Check();
    }

    public static void Schedule(bool checkNow = false)
    {
        Timer.Stop();
        var settings = AppState.Current.Settings;
        if (!settings.AutoUpdate || !settings.SetupComplete) return;
        Timer.Interval = TimeSpan.FromHours(settings.UpdateIntervalHours);
        Timer.Start();
        if (checkNow) _ = Check();
    }

    private static void Report(string text)
    {
        Status = text;
        Changed?.Invoke();
    }

    private static bool Installed()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Relay");
        return key?.GetValue("InstallDir") is string path && !string.IsNullOrWhiteSpace(path) &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Equals(
                Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
    }

    public static async Task Check(bool manual = false)
    {
        var state = AppState.Current;
        var settings = state.Settings;
        if (!manual && !settings.AutoUpdate) return;
        if (_busy)
        {
            if (manual) MessageBox.Show("An update check is already running.", "Relay");
            return;
        }
        _busy = true;
        try
        {
            Report(Loc.T("Checking for updates…"));
            var url = $"https://api.github.com/repos/{ReleaseInfo.Repository}/releases/latest";
            using var json = JsonDocument.Parse(await Client.GetStringAsync(url));
            if (!manual && !settings.AutoUpdate) { Report(""); return; }
            var release = ReleaseInfo.Parse(json.RootElement);
            var current = typeof(UpdateService).Assembly.GetName().Version!;
            settings.LastUpdateCheck = DateTimeOffset.UtcNow;
            state.Save();
            if (release.Version <= new Version(current.Major, current.Minor, current.Build))
            {
                Available = null;
                Report(Loc.T("Relay is up to date."));
                if (manual) MessageBox.Show(Status, "Relay");
                return;
            }

            bool installed = Installed();
            bool announce = Available != release.Version;
            Available = release.Version;
            Report($"Relay {Available} is available.");
            if (!manual && (!installed || !settings.InstallUpdates))
            {
                if (announce) Flyouts.FlyoutService.Instance.Show(Wpf.Ui.Controls.SymbolRegular.ArrowSync24,
                    Status, "Open Settings to review the update.", null, null);
                return;
            }
            if (!installed)
            {
                if (MessageBox.Show(Status + " Open the release page for the portable ZIP?", "Relay",
                    MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true });
                return;
            }
            if (manual && MessageBox.Show(Status + " Install and restart Relay now?", "Relay",
                MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            await Install(release, manual);
        }
        catch (Exception ex)
        {
            Log.Error("Update check", ex);
            Report(Loc.T("Update failed") + " · " + ex.Message);
            if (manual) MessageBox.Show(Status, "Relay");
        }
        finally { _busy = false; }
    }

    private static async Task Install(ReleaseInfo release, bool manual)
    {
        var popup = new UpdateWindow(release.Version.ToString());
        string folder = Path.Combine(Path.GetTempPath(), "Relay-update-" + Guid.NewGuid().ToString("N"));
        bool launched = false;
        popup.Show();
        try
        {
            var manifest = await Client.GetStringAsync(release.AssetUrl("SHA256.txt"), popup.Token);
            var expected = release.Checksum(manifest);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, release.Installer);
            await Download(release.AssetUrl(release.Installer), path, popup);
            popup.Report("Verifying download", null);
            using (var file = File.OpenRead(path))
            {
                var hash = await SHA256.HashDataAsync(file, popup.Token);
                if (!Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Installer checksum mismatch.");
            }
            popup.Token.ThrowIfCancellationRequested();
            var settings = AppState.Current.Settings;
            if (!manual && (!settings.AutoUpdate || !settings.InstallUpdates)) return;
            popup.Lock();
            popup.Report("Installing Relay", null);
            using var installer = Process.Start(new ProcessStartInfo(path, "/S /RELAYUPDATE") { UseShellExecute = true })
                ?? throw new IOException("Unable to start the installer.");
            launched = true;
        }
        catch (OperationCanceledException) when (popup.Token.IsCancellationRequested)
        {
            Report(Loc.T("Update cancelled"));
        }
        finally
        {
            popup.Finish();
            if (!launched && Directory.Exists(folder))
            {
                try { Directory.Delete(folder, true); }
                catch (Exception ex) { Log.Error("Update cleanup", ex); }
            }
        }
        if (launched) Application.Current.Shutdown();
    }

    private static async Task Download(string url, string path, UpdateWindow popup)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(popup.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var file = File.Create(path);
        var buffer = new byte[65536];
        long received = 0;
        var total = response.Content.Headers.ContentLength;
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            received += count;
            popup.Report("Downloading update", total > 0 ? 100.0 * received / total.Value : null);
        }
    }
}
