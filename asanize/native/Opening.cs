using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    OpeningAnimation opening;

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 16, SWP_FRAMECHANGED = 32;

    void RefreshOpeningFrame()
    {
        if (!IsHandleCreated || Disposing) return;
        OpeningAnimation.SetBorder(Handle, opening == null);
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    async Task ShowAfterIntro()
    {
        var domain = AppDomain.CurrentDomain;
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var revealed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        domain.SetData(OpeningAnimation.BrowserShownKey, shown.Task);
        try {
            bool activate = await Program.FinishIntro();
            if (closing || IsDisposed) return;
            waitingForIntro = false;
            // Older launchers already closed the splash and return only the activation flag.
            var splash = (IntPtr)(domain.GetData(OpeningAnimation.WindowKey) ?? IntPtr.Zero);
            PlayOpening(true);
            opening.Disposed += delegate { revealed.TrySetResult(true); };
            // Recheck immediately before showing. The user can switch away on either UI thread.
            if (activate && (splash == IntPtr.Zero || GetForegroundWindow() == splash)) {
                Reveal();
            } else {
                backgroundStart = true;
                Show();
                if (splash != IntPtr.Zero)
                    SetWindowPos(Handle, splash, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                Program.Log("window-shown-background");
            }
            opening.Update();
        } finally {
            domain.SetData(OpeningAnimation.BrowserShownKey, null);
            domain.SetData(OpeningAnimation.WindowKey, null);
            shown.TrySetResult(true);
        }
        // Do not put a restore prompt over the circular reveal.
        await revealed.Task;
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
