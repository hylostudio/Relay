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

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {v?.Major}.{v?.Minor}.{v?.Build} · {(Environment.Is64BitProcess ? "x64" : "x86")} · .NET {Environment.Version}";
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
