using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
namespace Relay.Manager.Services;
public static class UpdateService
{
    private const string Repo = "hylostudio/Relay";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };
    private static bool _busy;
    static UpdateService() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-Updater/1.0");
    public static async Task Check(bool manual = false)
    {
        if (_busy || (!manual && !AppState.Current.Settings.AutoUpdate)) return;
        _busy = true;
        try
        {
            using var json = JsonDocument.Parse(await Client.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
            var release = json.RootElement;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var current = typeof(UpdateService).Assembly.GetName().Version!;
            if (!Version.TryParse(tag.TrimStart('v'), out var version) || version <= new Version(current.Major,current.Minor,current.Build)) { if (manual) MessageBox.Show("Relay is up to date.", "Relay"); return; }
            if (!manual && !AppState.Current.Settings.AutoUpdate) return;
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Relay");
            var installed = key?.GetValue("InstallDir") as string;
            if (string.IsNullOrWhiteSpace(installed) || !string.Equals(Path.GetFullPath(installed).TrimEnd('\\'), Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            { if (manual) MessageBox.Show("Portable installation: download the latest portable ZIP from GitHub Releases.", "Relay"); return; }
            var popup = new UpdateWindow(version.ToString());
            popup.Show();
            try {
            var assets = release.GetProperty("assets").EnumerateArray().ToArray();
            string name = $"Relay-Setup-{version}.exe";
            string Url(string filename) {
                var asset = assets.Single(a => a.GetProperty("name").GetString() == filename);
                var url = asset.GetProperty("browser_download_url").GetString()!;
                if (!url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected update URL");
                return url;
            }
            var manifest = await Client.GetStringAsync(Url("SHA256.txt"));
            var expected = manifest.Split('\n').Select(x => x.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Single(x => x.Length == 2 && x[1].TrimStart('*') == name)[0];
            var folder = Path.Combine(Path.GetTempPath(), "Relay-update-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name);
            try {
                using (var response = await Client.GetAsync(Url(name), HttpCompletionOption.ResponseHeadersRead, popup.Token))
                {
                    response.EnsureSuccessStatusCode();
                    using var stream = await response.Content.ReadAsStreamAsync(popup.Token);
                    using var file = File.Create(path);
                    var buffer = new byte[65536]; long received = 0;
                    var total = response.Content.Headers.ContentLength;
                    int count;
                    while ((count = await stream.ReadAsync(buffer.AsMemory(), popup.Token)) > 0)
                    {
                        await file.WriteAsync(buffer.AsMemory(0, count), popup.Token); received += count;
                        popup.Report("Downloading update", total > 0 ? 100.0 * received / total.Value : null);
                    }
                }
                popup.Report("Verifying download", null);
                using (var file = File.OpenRead(path)) if (!Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Installer checksum mismatch");
                popup.Token.ThrowIfCancellationRequested();
                if (!manual && !AppState.Current.Settings.AutoUpdate) { Directory.Delete(folder, true); return; }
                popup.Report("Installing Relay", null);
                popup.Lock();
                await Task.Delay(350);
                Process.Start(new ProcessStartInfo(path, "/S /RELAYUPDATE") { UseShellExecute = true });
                Application.Current.Shutdown();
            } catch { try { Directory.Delete(folder, true); } catch { } throw; }
            } finally { popup.Finish(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Update check", ex); if (manual) MessageBox.Show(ex.Message, "Relay update"); }
        finally { _busy = false; }
    }
}
