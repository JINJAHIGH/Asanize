using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class SystemTheme
{
    internal static bool Dark {
        get {
            if (SystemInformation.HighContrast) return SystemColors.Window.GetBrightness() < .5f;
            try {
                return Object.Equals(Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1), 0);
            } catch (IOException) { }
              catch (UnauthorizedAccessException) { }
              catch (System.Security.SecurityException) { }
            return false;
        }
    }
}
