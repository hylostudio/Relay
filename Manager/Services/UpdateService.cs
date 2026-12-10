using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Security.Cryptography;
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
            if (MessageBox.Show($"Relay {version} is available. Download the verified installer?", "Relay update", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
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
                using (var stream = await Client.GetStreamAsync(Url(name))) using (var file = File.Create(path)) await stream.CopyToAsync(file);
                using (var file = File.OpenRead(path)) if (!Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Installer checksum mismatch");
                if (MessageBox.Show("Checksum verified. Open the installer now? Portable users can cancel and download the ZIP instead.", "Relay update", MessageBoxButton.YesNo) == MessageBoxResult.Yes) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                else Directory.Delete(folder, true);
            } catch { Directory.Delete(folder, true); throw; }
        }
        catch (Exception ex) { Log.Error("Update check", ex); if (manual) MessageBox.Show(ex.Message, "Relay update"); }
        finally { _busy = false; }
    }
}
