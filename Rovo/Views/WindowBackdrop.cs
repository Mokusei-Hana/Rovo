using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Rovo.Views;

// Native presentation only; keep process and copy state out of the window backdrop.
internal static class WindowBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19; // Windows 10 before build 18985
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmsbtMainWindow = 2; // Mica
    private const int DwmsbtNone = 1;
    private const int WmSettingChange = 0x001A;
    private const string ImmersiveColorSet = "ImmersiveColorSet";

    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == nint.Zero) return;

        ApplyDarkTitleBar(handle);
        WatchSystemTheme(handle);

        // The documented system backdrop API starts at Windows 11 22H2.
        // Leave the existing opaque WPF background intact on unsupported systems.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || SystemParameters.HighContrast)
            return;

        var source = HwndSource.FromHwnd(handle);
        if (source?.CompositionTarget is not { } target) return;

        var backdrop = DwmsbtMainWindow;
        if (DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) < 0)
            return;

        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        if (DwmExtendFrameIntoClientArea(handle, ref margins) < 0)
        {
            backdrop = DwmsbtNone;
            DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            return;
        }

        // Keep the native frame (AllowsTransparency stays false). DWM owns the
        // material and its fallback when transparency effects are disabled.
        target.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
    }

    // The frame needs the dark hint even when the Mica material is unavailable,
    // otherwise a dark application keeps a light title bar.
    private static void ApplyDarkTitleBar(nint handle)
    {
        var dark = ThemeManager.IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) < 0)
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
    }

    // Windows broadcasts WM_SETTINGCHANGE on the UI thread when the user switches
    // the app theme, so no background polling or extra thread is needed.
    private static void WatchSystemTheme(nint handle)
    {
        HwndSource.FromHwnd(handle)?.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message == WmSettingChange && Marshal.PtrToStringUni(lParam) == ImmersiveColorSet)
            {
                ThemeManager.Refresh();
                ApplyDarkTitleBar(handle);
            }
            return nint.Zero;
        });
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
