using Relay.Manager.Flyouts;
using Wpf.Ui.Controls;

namespace Relay.Manager.Services;

/// <summary>
/// The clean-up actions behind the tray menu, the quick panel, the System page and the native
/// monitor's menu. One run at a time each; the result is shown as a flyout.
/// </summary>
public static class SystemActions
{
    public static bool MemoryBusy { get; private set; }
    public static bool TempBusy { get; private set; }
    public static MemoryCleanResult? LastMemory { get; private set; }
    public static TempCleanResult? LastTemp { get; private set; }

    /// <summary>Raised on the UI thread when a clean-up starts or finishes.</summary>
    public static event EventHandler? Changed;

    public static async Task<MemoryCleanResult?> FreeMemoryAsync(bool? deep = null, bool flyout = true)
    {
        if (MemoryBusy) return null;
        MemoryBusy = true;
        Changed?.Invoke(null, EventArgs.Empty);
        try
        {
            var result = await MemoryTools.CleanAsync(deep ?? AppState.Current.Settings.MemoryDeepClean);
            LastMemory = result;
            Log.Info($"Memory clean: {result.Summary} ({result.Note})");
            if (flyout)
            {
                var now = MemoryTools.Read();
                FlyoutService.Instance.Show(SymbolRegular.DeveloperBoard24, result.Summary,
                    $"{Format.Bytes(now.Available)} available · {now.Percent}% in use", null, now.Fraction, durationMs: 3500);
            }
            return result;
        }
        catch (Exception ex)
        {
            Log.Error("Memory clean", ex);
            AppState.Current.Notify("Memory was not cleaned", ex.Message, isError: true);
            return null;
        }
        finally
        {
            MemoryBusy = false;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    public static async Task<TempCleanResult?> CleanTempAsync(bool flyout = true)
    {
        if (TempBusy) return null;
        TempBusy = true;
        Changed?.Invoke(null, EventArgs.Empty);
        try
        {
            var result = await TempTools.CleanAsync(AppState.Current.Settings);
            LastTemp = result;
            Log.Info("Temp clean: " + result.Summary);
            if (flyout)
                FlyoutService.Instance.Show(SymbolRegular.Broom24, result.FreedBytes > 0 ? $"Freed {Format.Bytes(result.FreedBytes)}" : "Temporary files are clean",
                    $"{result.Deleted:N0} files removed" + (result.Skipped > 0 ? $" · {result.Skipped:N0} in use were left alone" : ""), null, null, durationMs: 3500);
            _ = TempTools.ScanAsync(AppState.Current.Settings);  // refresh the "can be freed" figure
            return result;
        }
        catch (Exception ex)
        {
            Log.Error("Temp clean", ex);
            AppState.Current.Notify("Temporary files were not cleaned", ex.Message, isError: true);
            return null;
        }
        finally
        {
            TempBusy = false;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }
}
