using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace OpenDownloadManager.Services;

/// <summary>
/// The scale of the display a window is on. AppWindow sizes are in real pixels, so a size meant in
/// view pixels is multiplied by this first: 600 is 600 real pixels at 100%, 900 at 150%.
/// </summary>
public static class WindowScale
{
    /// <summary>1 at 100%, 1.5 at 150%. Works before the window has shown anything (no XamlRoot yet).</summary>
    public static double Of(Window window)
    {
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
        return dpi > 0 ? dpi / 96.0 : 1;
    }

    public static int Pixels(double view, double scale) => (int)Math.Round(view * scale);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
