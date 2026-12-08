using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace IPPingMonitor.Desktop;

internal static class WindowFrameTheme
{
    private const int ImmersiveDarkMode = 20;
    private const int BorderColor = 34;
    private const int CaptionColor = 35;
    private const int TextColor = 36;

    public static void Apply(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            try
            {
                var enabled = 1;
                _ = DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref enabled, sizeof(int));

                // COLORREF stores red in the low byte, followed by green and blue.
                var background = ColorRef(0x0B, 0x11, 0x20);
                var foreground = ColorRef(0xF1, 0xF5, 0xF9);
                _ = DwmSetWindowAttribute(handle, BorderColor, ref background, sizeof(int));
                _ = DwmSetWindowAttribute(handle, CaptionColor, ref background, sizeof(int));
                _ = DwmSetWindowAttribute(handle, TextColor, ref foreground, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        };
    }

    private static int ColorRef(int red, int green, int blue) => red | green << 8 | blue << 16;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int valueSize);
}
