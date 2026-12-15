using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Relay.Desktop.Services.Audio;
using Wpf.Ui.Controls;

namespace Relay.Desktop.Shell;

internal static class ChannelIcon
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr large, IntPtr small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    public static FrameworkElement For(IVolumeChannel channel)
    {
        if (channel is AppVolume { ExePath: { } path } && !path.StartsWith(@"\\") &&
            ExtractIconEx(path, 0, out var icon, IntPtr.Zero, 1) == 1 && icon != IntPtr.Zero)
        {
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return new System.Windows.Controls.Image { Width = 22, Height = 22, Source = image };
            }
            catch (Exception ex) { Services.Log.Error("App icon", ex); }
            finally { DestroyIcon(icon); }
        }
        var symbol = channel is OutputDevice ? SymbolRegular.Speaker224 :
            channel is AppVolume { IsSystemSounds: true } ? SymbolRegular.MusicNote224 : SymbolRegular.Apps24;
        return new SymbolIcon(symbol) { FontSize = 20, Width = 22 };
    }
}
