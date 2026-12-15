using System.Diagnostics;
using System.Windows.Documents;
using System.Text.RegularExpressions;
using Relay.Desktop.Services;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace Relay.Desktop.Views;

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
        if (Releases.Children.Count != 0) return;
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Relay.Changelog")!);
        foreach (var release in ReleaseHistory.Read(reader.ReadToEnd()))
        {
            var notes = new StackPanel();
            foreach (var line in release.Lines)
            {
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 5) };
                foreach (string part in Regex.Split(line, @"(\*\*.+?\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))"))
                {
                    if (part.Length > 4 && part.StartsWith("**") && part.EndsWith("**"))
                        text.Inlines.Add(new Bold(new Run(part[2..^2])));
                    else if (part.Length > 2 && part.StartsWith('`') && part.EndsWith('`'))
                        text.Inlines.Add(new Run(part[1..^1]) { FontFamily = new System.Windows.Media.FontFamily("Consolas") });
                    else if (part.StartsWith('[') && part.IndexOf("](") > 0)
                    {
                        var link = new Hyperlink(new Run(part[1..part.IndexOf("](")]));
                        var path = part[(part.IndexOf("](") + 2)..^1];
                        link.Tag = path.StartsWith("https://") ? path : "https://github.com/hylostudio/Relay/blob/main/" + path;
                        link.Click += Link_Click;
                        text.Inlines.Add(link);
                    }
                    else text.Inlines.Add(new Run(part));
                }
                notes.Children.Add(text);
            }
            var card = new Wpf.Ui.Controls.CardExpander { Header = $"Relay {release.Version}", IsExpanded = Releases.Children.Count == 0,
                Margin = new Thickness(0, 0, 0, 5) };
            card.Content = notes;
            Releases.Children.Add(card);
        }
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        var url = (sender as FrameworkElement)?.Tag as string ?? (sender as Hyperlink)?.Tag as string;
        if (url?.StartsWith("https://") == true)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
