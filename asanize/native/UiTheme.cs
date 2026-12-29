using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// All application windows and their menus live on the same UI thread.
internal static class UiTheme
{
    internal static bool Dark { get; private set; }
    internal static bool Animations { get; private set; }
    internal static bool Tabs { get; private set; }

    static UiTheme() { Animations = Tabs = true; }

    internal static bool Apply(Options settings)
    {
        bool dark = settings.theme == "dark" || (settings.theme != "light" && SystemTheme.Dark);
        bool changed = Dark != dark || Animations != settings.animations || Tabs != settings.tabs;
        Dark = dark;
        Animations = settings.animations;
        Tabs = settings.tabs;
        return changed;
    }

    internal static Color Ink { get { return Dark ? Color.FromArgb(241, 242, 246) : Color.FromArgb(31, 34, 42); } }
    internal static Color Muted { get { return Dark ? Color.FromArgb(182, 185, 197) : Color.FromArgb(102, 108, 122); } }
    internal static Color Alert { get { return Dark ? Color.FromArgb(255, 125, 136) : Color.FromArgb(207, 38, 57); } }
    internal static Color Window { get { return Dark ? Color.FromArgb(29, 30, 35) : Color.White; } }
    internal static Color ClipboardBackground { get { return Dark ? Color.FromArgb(34, 48, 73) : Color.FromArgb(239, 244, 255); } }
    internal static Color ClipboardText { get { return Dark ? Color.FromArgb(215, 231, 255) : Color.FromArgb(28, 58, 112); } }
    internal static Color ErrorBackground { get { return Dark ? Color.FromArgb(73, 38, 48) : Color.MistyRose; } }
    internal static Color ErrorText { get { return Dark ? Color.FromArgb(255, 218, 220) : SystemColors.ControlText; } }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    internal static void ApplyTitleBar(IntPtr handle)
    {
        // Windows versions without the immersive title-bar attribute ignore the request.
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }
}
