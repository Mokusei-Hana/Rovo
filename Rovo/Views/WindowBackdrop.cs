using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Rovo.Views;

// Native presentation only; keep process and copy state out of the window backdrop.
internal static class WindowBackdrop
{
    private const int SystemBackdropType = 38;
    private const int MainWindowBackdrop = 2; // DWMSBT_MAINWINDOW (Mica)

    public static void Apply(Window window)
    {
        // The documented system backdrop API starts at Windows 11 22H2.
        // Leave the existing opaque WPF background intact on unsupported systems.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || SystemParameters.HighContrast)
            return;

        var handle = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(handle);
        if (source?.CompositionTarget is not { } target) return;

        var backdrop = MainWindowBackdrop;
        if (DwmSetWindowAttribute(handle, SystemBackdropType, ref backdrop, sizeof(int)) < 0)
            return;

        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        if (DwmExtendFrameIntoClientArea(handle, ref margins) < 0)
        {
            backdrop = 1; // DWMSBT_NONE
            DwmSetWindowAttribute(handle, SystemBackdropType, ref backdrop, sizeof(int));
            return;
        }

        // Keep the native frame (AllowsTransparency stays false). DWM owns the
        // material and its fallback when transparency effects are disabled.
        target.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
}
