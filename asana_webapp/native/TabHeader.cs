using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// One moving selection, clipped by the strip and each native child (including the ×).
internal sealed class TabStrip : FlowLayoutPanel
{
    internal RectangleF Highlight { get; set; }
    internal float SidebarReveal = 1;
    internal TabStrip() { DoubleBuffered = true; }

    internal void PaintHighlight(Graphics g, int x, int y, float scale)
    {
        var area = Highlight;
        if (area.Width < 2 || area.Height < 2) return;
        area.Offset(-x, -y);
        area.Width--; area.Height--;
        using (var path = TabButton.Rounded(area, 8 * scale))
        using (var brush = new SolidBrush(TabButton.Surface)) g.FillPath(brush, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        PaintHighlight(e.Graphics, 0, 0, e.Graphics.DpiX / 96F);
        base.OnPaint(e);
    }
}

// Real buttons retain keyboard and accessibility support; only their painting is custom.
internal sealed class TabButton : Button
{
    bool selected;
    internal bool Selected {
        get { return selected; }
        set {
            if (selected == value) return;
            selected = value;
            UpdateCloseButton();
        }
    }
    internal float Reveal = 1;
    internal bool Divider = true;
    internal bool CloseGlyph;
    internal bool Vertical;
    internal int CompactNumber;
    internal Action<MouseEventArgs> Release;
    bool hover;
    internal static Color Band { get { return UiTheme.Dark ? Color.FromArgb(36, 37, 43) : Color.FromArgb(228, 228, 230); } }
    internal static Color Surface { get { return UiTheme.Dark ? Color.FromArgb(68, 70, 81) : Color.White; } }
    internal static Color HoverFill { get { return UiTheme.Dark ? Color.FromArgb(53, 55, 64) : Color.FromArgb(238, 238, 240); } }
    internal void ApplyColors()
    {
        BackColor = Band;
        ForeColor = UiTheme.Dark ? UiTheme.Muted : Color.FromArgb(88, 90, 94);
    }
    internal TabButton()
    {
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        ApplyColors();
        Font = new Font("Yu Gothic UI", 9F);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    internal void UpdateCloseButton()
    {
        if (CloseGlyph || Controls.Count == 0) return;
        // Do not leave a transparent button that could close an inactive tab.
        var close = Controls[0] as TabButton;
        if (close != null) close.Visible = CompactNumber == 0 && (Selected || hover);
    }

    void SetHover(bool over)
    {
        hover = over;
        var host = CloseGlyph ? Parent as TabButton : this;
        if (host == null || host.IsDisposed) return;
        // Moving onto the child button raises Leave on the tab first.
        host.hover = over || host.ClientRectangle.Contains(host.PointToClient(Cursor.Position));
        host.UpdateCloseButton();
        host.Invalidate(true);
    }
    protected override void OnMouseEnter(EventArgs e) { SetHover(true); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { SetHover(false); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        // Button releases mouse capture before raising MouseUp. Complete a drag first.
        if (Release != null) Release(e);
        base.OnMouseUp(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Band);
        if (Width < 2 || Height < 2) return;
        float scale = g.DpiX / 96F;
        var host = CloseGlyph ? Parent as TabButton : this;
        if (host == null) return;
        var strip = host.Parent as TabStrip;
        bool moving = strip != null && !strip.Highlight.IsEmpty;
        float sidebar = host.Vertical && strip != null ? strip.SidebarReveal : 1;
        int clipped = sidebar < 1 && strip.Parent != null ? Math.Max(0, strip.Width-strip.Parent.Width) : 0;
        // Draw a continuous rounded edge, even where it crosses the child × button.
        var rect = new RectangleF(CloseGlyph ? -Left : 0, CloseGlyph ? -Top : 0,
            Math.Max(1, host.Width-clipped-1), Math.Max(1, host.Height-1));
        if (host.hover || (!moving && host.Selected)) {
            using (var path = Rounded(rect, 8 * scale))
            using (var brush = new SolidBrush(!moving && host.Selected ? Surface : HoverFill))
                g.FillPath(brush, path);
        }
        if (moving) strip.PaintHighlight(g, host.Left + (CloseGlyph ? Left : 0), host.Top + (CloseGlyph ? Top : 0), scale);
        if (CloseGlyph && clipped > 3*scale) return;
        if (CloseGlyph && hover) {
            using (var path = Rounded(new RectangleF(0, 0, Width-1, Height-1), 6 * scale))
            using (var brush = new SolidBrush(Color.FromArgb(28, UiTheme.Alert))) g.FillPath(brush, path);
        }
        if (host.Reveal < 1) {
            if (host.Height < 18 * scale || (!host.Vertical && host.Width < 52 * scale)) return;
        }
        if (CloseGlyph) {
            int size = (int)Math.Round(11 * scale);
            FontIcons.Draw(g, "close", new Rectangle((Width-size)/2, (Height-size)/2, size, size), hover ? UiTheme.Alert : ForeColor);
        } else {
            if (Vertical && Selected && !moving) {
                using (var pen = new Pen(Color.FromArgb(233, 63, 80), 3 * scale)) {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, 3 * scale, Height / 2F - 7 * scale, 3 * scale, Height / 2F + 7 * scale);
                }
            }
            // Keep the compact number centered on the rail while the caption fades in.
            bool number = CompactNumber != 0 || sidebar < .2f;
            int left = (int)((12 + 8*(1-sidebar))*scale);
            var area = number ? new Rectangle(0, 0, Math.Min(Width, (int)Math.Round(42*scale)), Height)
                : new Rectangle(left, 0, Math.Max(1, Width-left-(int)(31*scale)), Height);
            string label = number ? (CompactNumber != 0 ? CompactNumber : strip.Controls.GetChildIndex(this)+1).ToString() : Text;
            var ink = Selected ? UiTheme.Ink : ForeColor;
            if (sidebar < 1 && CompactNumber == 0) {
                float alpha = number ? 1-sidebar/.2f : Math.Min(1, (sidebar-.2f)/.55f);
                Color paper = Selected ? Surface : Band;
                ink = Color.FromArgb((int)(paper.R+(ink.R-paper.R)*alpha), (int)(paper.G+(ink.G-paper.G)*alpha),
                    (int)(paper.B+(ink.B-paper.B)*alpha));
            }
            TextRenderer.DrawText(g, label, Font, area, ink, TextFormatFlags.VerticalCenter |
                (number ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left) | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (!Vertical && !Selected && Divider && !hover && !moving)
                using (var pen = new Pen(UiTheme.Dark ? Color.FromArgb(64, 66, 75) : Color.FromArgb(201, 202, 205))) g.DrawLine(pen, Width-1, 8*scale, Width-1, Height-8*scale);
        }
        if (host.Reveal < 1)
            using (var veil = new SolidBrush(Color.FromArgb((int)(255*(1-host.Reveal)), Band))) g.FillRectangle(veil, ClientRectangle);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
    internal static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Min(radius*2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90); path.AddArc(r.Right-d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right-d, r.Bottom-d, d, d, 0, 90); path.AddArc(r.Left, r.Bottom-d, d, d, 90, 90);
        path.CloseFigure(); return path;
    }
}

internal sealed class TabCommand : Button
{
    internal enum Symbol { Vertical, Horizontal, AppIcon, Collapse, Expand, New }
    internal Symbol Glyph;
    internal bool ShowLabel;
    bool hover;
    internal TabCommand(Symbol glyph)
    {
        Glyph = glyph;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        ApplyColors();
        Font = new Font("Yu Gothic UI", 9.5F);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    internal void ApplyColors()
    {
        BackColor = TabButton.Band;
        ForeColor = UiTheme.Dark ? UiTheme.Ink : Color.FromArgb(60, 63, 71);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = g.DpiX / 96F;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        if (hover && Enabled) {
            using (var path = TabButton.Rounded(new RectangleF(0, 0, Width-1, Height-1), 7*s))
            using (var fill = new SolidBrush(UiTheme.Dark ? TabButton.HoverFill : Color.FromArgb(245, 245, 247))) g.FillPath(fill, path);
        }
        var color = Enabled ? ForeColor : SystemColors.GrayText;
        if (Glyph == Symbol.AppIcon) {
            if (Image != null) {
                int size = (int)Math.Round(22*s);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(Image, new Rectangle((Width-size)/2, (Height-size)/2, size, size));
            }
        } else {
            string key = Glyph == Symbol.New ? "add" : Glyph == Symbol.Collapse ? "compact" :
                Glyph == Symbol.Expand ? "expand" : Glyph == Symbol.Vertical ? "vertical" : "horizontal";
            int size = (int)Math.Round((Glyph == Symbol.New ? 14 : 16) * s);
            int cx = ShowLabel ? (int)(18*s) : Width/2;
            FontIcons.Draw(g, key, new Rectangle(cx-size/2, (Height-size)/2, size, size), color);
        }
        if (ShowLabel) TextRenderer.DrawText(g, AccessibleName, Font,
            new Rectangle((int)(34*s), 0, Math.Max(1, Width-(int)(40*s)), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}
