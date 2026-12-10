using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace Relay.Manager.Views;

public partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {v?.Major}.{v?.Minor}.{v?.Build} · {(Environment.Is64BitProcess ? "x64" : "x86")} · .NET {Environment.Version}";
        try
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Relay/1.2");
            using var doc = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync($"https://api.github.com/repos/hylostudio/Relay/releases/tags/v{v?.Major}.{v?.Minor}.{v?.Build}"));
            ReleaseTitle.Text = doc.RootElement.GetProperty("name").GetString() ?? "Changelog";
            ReleaseNotes.Text = doc.RootElement.GetProperty("body").GetString() ?? "No release notes.";
        }
        catch { ReleaseNotes.Text = "Release notes unavailable. View releases on GitHub."; }
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
