using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    OpeningAnimation opening;

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

    void RefreshOpeningFrame()
    {
        if (!IsHandleCreated || Disposing) return;
        OpeningAnimation.SetBorder(Handle, opening == null);
        const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 16, SWP_FRAMECHANGED = 32;
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    void PlayOpening(bool spreadOnly = false)
    {
        if (opening != null) opening.Dispose();
        if (spreadOnly) {
            // Older launchers have no placement to hand off.
            var location = AppDomain.CurrentDomain.GetData(OpeningAnimation.LocationKey);
            if (location is Point) {
                AppDomain.CurrentDomain.SetData(OpeningAnimation.LocationKey, null);
                StartPosition = FormStartPosition.Manual;
                Location = (Point)location;
            }
        }
        opening = new OpeningAnimation(spreadOnly ? SystemTheme.Dark : UiTheme.Dark, false);
        opening.Disposed += delegate {
            opening = null;
            RefreshOpeningFrame();
        };
        RefreshOpeningFrame();
        opening.Bounds = ClientRectangle;
        if (spreadOnly) opening.StartSpread();
        Controls.Add(opening);
        opening.BringToFront();
        opening.Focus();
    }
}
