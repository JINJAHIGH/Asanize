using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    readonly TabCommand appIcon = new TabCommand(TabCommand.Symbol.AppIcon);
    readonly CaptionButton minimizeButton = new CaptionButton(CaptionButton.Action.Minimize, "最小化");
    readonly CaptionButton maximizeButton = new CaptionButton(CaptionButton.Action.Maximize, "最大化");
    readonly CaptionButton closeWindowButton = new CaptionButton(CaptionButton.Action.Close, "閉じる");
    // The sidebar has its own horizontal caption. In horizontal mode tabSpace reserves the row.
    readonly Label sideCaption = new Label {
        Dock = DockStyle.Top, Height = 0, TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Yu Gothic UI", 9.5F), AutoEllipsis = true, UseMnemonic = false
    };

    internal Rectangle OverlayBounds {
        get {
            int top = TabPx(40);
            return new Rectangle(0, top, ClientSize.Width, Math.Max(1, ClientSize.Height-top));
        }
    }

    void InstallWindowBar()
    {
        var mark = Icon.ToBitmap();
        appIcon.Image = mark;
        appIcon.Disposed += delegate { mark.Dispose(); };
        Controls.Add(sideCaption);
        foreach (Control item in new Control[] { appIcon, minimizeButton, maximizeButton, closeWindowButton }) {
            Controls.Add(item);
            item.BringToFront();
            titles.SetToolTip(item, item.AccessibleName);
        }
        minimizeButton.Click += delegate { WindowState = FormWindowState.Minimized; };
        maximizeButton.Click += delegate {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        };
        // Go through FormClosing just like Alt+F4, including the hide-to-tray policy.
        closeWindowButton.Click += delegate { Close(); };
        foreach (Control child in new Control[] { header, strip, tabSpace, tabCount, sideCaption,
            minimizeButton, maximizeButton, closeWindowButton })
            new CaptionHitFilter(this, child);
        if (Program.TestMode) {
            Rectangle before = Rectangle.Empty;
            ResizeBegin += delegate { before = Bounds; };
            ResizeEnd += delegate {
                if (Size != before.Size) Program.Log("window-resized");
                else if (Location != before.Location) Program.Log("window-moved");
            };
        }
        ArrangeHeaders();
    }

    void ArrangeWindowBar()
    {
        int row = TabPx(40), width = TabPx(46), gap = TabPx(4);
        appIcon.SetBounds(gap, gap, TabPx(32), TabPx(32));
        int right = ClientSize.Width;
        closeWindowButton.SetBounds(right-width, 0, width, row);
        maximizeButton.SetBounds(right-2*width, 0, width, row);
        minimizeButton.SetBounds(right-3*width, 0, width, row);
        bool maximized = WindowState == FormWindowState.Maximized;
        if (maximizeButton.Restore != maximized) {
            maximizeButton.Restore = maximized;
            maximizeButton.AccessibleName = maximized ? "元に戻す" : "最大化";
            titles.SetToolTip(maximizeButton, maximizeButton.AccessibleName);
            maximizeButton.Invalidate();
        }
        sideCaption.Height = verticalTabs ? row : 0;
        sideCaption.Padding = new Padding(row+gap, 0, 3*width+gap, 0);
        UpdatePageCaption();
    }

    void UpdatePageCaption()
    {
        string title = selected == null || selected.Closed ? "" : selected.Header.Text;
        if (verticalTabs) sideCaption.Text = title;
        else if (!tabsShown) tabCount.Text = title;
    }

    // Keep the sizing frame, system menu, taskbar and work-area handling of a normal Form.
    // Only reclaim the space Windows would reserve for the caption.
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
    const int WM_WINDOWPOSCHANGED = 0x47, WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84;
    bool updatingPlacement;
    const int HTTRANSPARENT = -1, HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;

    // Windows tests child HWNDs before the form. Let the form handle only the
    // caption and resize hits, leaving tabs, buttons and scrollbars interactive.
    sealed class CaptionHitFilter : NativeWindow
    {
        readonly BrowserForm owner;

        internal CaptionHitFilter(BrowserForm owner, Control child)
        {
            this.owner = owner;
            child.HandleCreated += delegate { AssignHandle(child.Handle); };
            child.HandleDestroyed += delegate { ReleaseHandle(); };
            if (child.IsHandleCreated) AssignHandle(child.Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && owner.CaptionHit(m.LParam) != HTCLIENT) {
                m.Result = (IntPtr)HTTRANSPARENT;
                return;
            }
            base.WndProc(ref m);
        }
    }

    int CaptionHit(IntPtr position)
    {
        if (closing || !IsHandleCreated) return HTCLIENT;
        int packed = unchecked((int)position.ToInt64());
        var point = PointToClient(new Point((short)packed, (short)(packed >> 16)));
        return point.Y < TabPx(40) && ClientRectangle.Contains(point) ? WindowBarHit(point) : HTCLIENT;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_WINDOWPOSCHANGED) {
            bool previous = updatingPlacement;
            updatingPlacement = true;
            try { base.WndProc(ref m); }
            finally { updatingPlacement = previous; }
            return;
        }
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero) {
            // Paint the animation right to the edges, including the 1px
            // caption line. Keep the normal work-area inset when maximized.
            if (opening != null && !IsZoomed(m.HWnd)) {
                m.Result = IntPtr.Zero;
                return;
            }
            int left = Marshal.ReadInt32(m.LParam);
            int top = Marshal.ReadInt32(m.LParam, sizeof(int));
            base.WndProc(ref m);
            // The invisible frame lies outside the monitor when maximized.
            int frame = Marshal.ReadInt32(m.LParam) - left;
            Marshal.WriteInt32(m.LParam, sizeof(int), top + (IsZoomed(m.HWnd) ? frame : 1));
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_NCHITTEST) {
            int hit = CaptionHit(m.LParam);
            if (hit != HTCLIENT) {
                m.Result = (IntPtr)hit;
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        // After Windows restores the correct bounds, .NET Framework Form converts
        // the saved client size again using the default caption. Ignore only
        // that extra caption, without overriding regular resizes or snap moves.
        if (updatingPlacement && WindowState == FormWindowState.Normal && width == Width &&
            height > Height && height == base.SizeFromClientSize(ClientSize).Height)
            height = Height;
        base.SetBoundsCore(x, y, width, height, specified);
    }

    int WindowBarHit(Point point)
    {
        if (WindowState == FormWindowState.Normal && point.Y < TabPx(4)) {
            if (point.X < TabPx(8)) return HTTOPLEFT;
            if (point.X >= ClientSize.Width-TabPx(8)) return HTTOPRIGHT;
            return HTTOP;
        }
        if (appIcon.Bounds.Contains(point) || point.X >= minimizeButton.Left) return HTCLIENT;
        if (tabsShown && !verticalTabs) {
            if (direction.Bounds.Contains(point)) return HTCLIENT;
            if (strip.Bounds.Contains(point) &&
                strip.GetChildAtPoint(new Point(point.X-strip.Left, point.Y-strip.Top)) != null) return HTCLIENT;
        }
        // Native caption behavior includes dragging, double-click and the system menu.
        return HTCAPTION;
    }
}

internal sealed class CaptionButton : Button
{
    internal enum Action { Minimize, Maximize, Close }
    readonly Action command;
    internal bool Restore;
    bool hover, pressed;

    internal CaptionButton(Action action, string label)
    {
        command = action;
        AccessibleName = label;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) pressed = false; Invalidate(); base.OnMouseCaptureChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var ink = UiTheme.Ink;
        var paper = TabButton.Band;
        if (hover) {
            if (command == Action.Close) {
                paper = pressed ? Color.FromArgb(188, 24, 38) : Color.FromArgb(196, 43, 28);
                ink = Color.White;
            } else {
                paper = UiTheme.Dark ? ControlPaint.Light(paper, pressed ? .2f : .1f) :
                    Color.FromArgb(pressed ? 190 : 208, pressed ? 190 : 208, pressed ? 194 : 212);
            }
        }
        g.Clear(paper);
        float scale = g.DpiX / 96F;
        int size = (int)Math.Round(10 * scale), x = (Width-size)/2, y = (Height-size)/2;
        using (var pen = new Pen(ink, Math.Max(1, (float)Math.Round(scale)))) {
            if (command == Action.Minimize) g.DrawLine(pen, x, Height/2, x+size, Height/2);
            else if (command == Action.Close) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                pen.Width = scale;
                g.DrawLine(pen, x, y, x+size, y+size);
                g.DrawLine(pen, x+size, y, x, y+size);
            } else if (Restore) {
                int d = (int)Math.Round(2*scale);
                g.DrawRectangle(pen, x+d, y, size-d, size-d);
                using (var fill = new SolidBrush(paper)) g.FillRectangle(fill, x, y+d, size-d, size-d);
                g.DrawRectangle(pen, x, y+d, size-d, size-d);
            } else g.DrawRectangle(pen, x, y, size, size);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}
