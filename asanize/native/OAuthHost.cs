using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal sealed partial class BrowserForm
{
    OAuthWindow oauth;
    int backdropVersion;
    internal Image OAuthBackdrop { get; private set; }
    internal bool OAuthVisible { get; private set; }

    internal void AttachOAuth(OAuthWindow overlay)
    {
        if (closing || IsDisposed || session.Exiting || oauth != null)
            throw new ApiFailure("認証画面を準備できません");
        oauth = overlay;
        overlay.Visible = false;
        overlay.Dock = DockStyle.None;
        overlay.Bounds = OverlayBounds;
        overlay.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(overlay);
    }

    internal void ShowOAuth(OAuthWindow overlay)
    {
        if (closing || IsDisposed || session.Exiting || oauth != overlay) { overlay.Cancel(); return; }
        OAuthVisible = true;
        if (dragging != null) CancelTabDrag();
        Reveal();
        appMenu.Close();
        appIcon.Enabled = header.Enabled = content.Enabled = apiBanner.Enabled = false;
        if (clipboardBar != null) clipboardBar.Enabled = false;
        if (hubView != null) hubView.Enabled = false;
        overlay.Bounds = OverlayBounds;
        overlay.BringToFront();
        overlay.Visible = true;
        overlay.Focus();
        CaptureOAuthBackdrop(overlay, ++backdropVersion);
    }

    // Only the obscured app content is sampled, never the authorization WebView.
    // Keep this small, in memory and scoped to a single presentation of the popup.
    async void CaptureOAuthBackdrop(OAuthWindow overlay, int version)
    {
        var view = hubView ?? (selected == null ? null : selected.View);
        try {
            if (view == null || view.IsDisposed || view.CoreWebView2 == null) return;
            using (var bytes = new MemoryStream()) {
                await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, bytes);
                if (version != backdropVersion || closing || IsDisposed || oauth != overlay || overlay.IsDisposed) return;
                bytes.Position = 0;
                using (var image = Image.FromStream(bytes))
                    OAuthBackdrop = new Bitmap(image, Math.Max(1, image.Width / 12), Math.Max(1, image.Height / 12));
                overlay.Invalidate();
            }
        } catch (Exception) { /* The solid backdrop works before the first page has loaded. */ }
    }

    internal void HideOAuth(OAuthWindow overlay)
    {
        if (oauth != overlay || !OAuthVisible) return;
        OAuthVisible = false;
        backdropVersion++;
        if (OAuthBackdrop != null) { OAuthBackdrop.Dispose(); OAuthBackdrop = null; }
        if (closing || IsDisposed) return;
        overlay.Visible = false;
        apiBanner.Enabled = true;
        bool settings = hubView != null && !hubView.IsDisposed;
        appIcon.Enabled = header.Enabled = content.Enabled = !settings;
        if (clipboardBar != null) clipboardBar.Enabled = !settings;
        if (settings) {
            hubView.Enabled = true;
            hubView.BringToFront();
            hubView.Focus();
        } else if (selected != null && Live(selected)) selected.View.Focus();
    }

    internal void DetachOAuth(OAuthWindow overlay)
    {
        if (oauth != overlay) return;
        HideOAuth(overlay);
        oauth = null;
        if (!IsDisposed) Controls.Remove(overlay);
    }
}
