using System.Threading;
using System.Windows;
using Wpf.Ui.Controls;

namespace Relay.Desktop.Services;

public partial class UpdateWindow : FluentWindow
{
    private readonly CancellationTokenSource _cancel = new();
    private bool _locked, _finished;
    public CancellationToken Token => _cancel.Token;

    public UpdateWindow(string version)
    {
        InitializeComponent();
        Detail.Text = $"Relay {version} · " + Loc.T("Relay will restart after installation.");
        Closing += (_, e) =>
        {
            if (_finished) return;
            e.Cancel = true;
            if (_locked || Token.IsCancellationRequested) return;
            Dismiss.IsEnabled = false;
            Status.Text = Loc.T("Cancelling…");
            _cancel.Cancel();
        };
    }

    public static bool Prompt(string heading, string message = "", string? action = null)
    {
        var window = new UpdateWindow("") { _finished = true };
        window.Heading.Text = heading;
        window.Detail.Text = Loc.T(message);
        window.ProgressCard.Visibility = Visibility.Collapsed;
        if (action != null)
        {
            window.Confirm.Content = Loc.T(action);
            window.Confirm.Visibility = Visibility.Visible;
        }
        else window.Dismiss.Content = Loc.T("Close");
        try { return window.ShowDialog() == true; }
        finally { window._cancel.Dispose(); }
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();

    public void Report(string status, double? percent)
    {
        if (Token.IsCancellationRequested) return;
        Status.Text = Loc.T(status);
        Progress.IsIndeterminate = !percent.HasValue;
        Progress.Value = Math.Clamp(percent ?? 0, 0, 100);
        Percent.Text = percent.HasValue ? $"{Progress.Value:0}%" : "";
    }

    public void Lock() { _locked = true; Dismiss.IsEnabled = false; }
    public void Finish() { _finished = true; Close(); _cancel.Dispose(); }
}
