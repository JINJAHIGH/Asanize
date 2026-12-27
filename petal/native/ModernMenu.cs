using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Preserve WinForms keyboard navigation, accessibility, and submenu placement.
internal sealed class ModernMenu : ToolStripProfessionalRenderer
{
    static Color Ink { get { return UiTheme.Ink; } }
    static Color Accent { get { return UiTheme.Dark ? UiTheme.Alert : Color.FromArgb(192, 45, 57); } }
    static Color Line { get { return UiTheme.Dark ? Color.FromArgb(63, 66, 76) : Color.FromArgb(227, 229, 235); } }
    static Color Paper { get { return UiTheme.Dark ? Color.FromArgb(39, 41, 48) : Color.FromArgb(253, 253, 254); } }
    static Color Muted { get { return UiTheme.Muted; } }
    static readonly Font LabelFont = new Font("Yu Gothic UI", 10F);
    // WinForms shares a renderer between a menu and its generated submenus.
    // Track each surface separately so a child never drives the parent's selection.
    readonly Dictionary<ToolStrip, Motion> surfaces = new Dictionary<ToolStrip, Motion>();

    internal static void Apply(ToolStripDropDown menu, bool appMenu = false)
    {
        if (SystemInformation.HighContrast) return;
        new ModernMenu { RoundedEdges = false }.Attach(menu, appMenu);
    }

    void Attach(ToolStripDropDown menu, bool appMenu = false)
    {
        surfaces.Add(menu, new Motion(menu, appMenu));
        menu.Renderer = this;
        menu.BackColor = Paper;
        menu.Font = LabelFont;
        menu.Padding = new Padding(3, 6, 3, 6);
        menu.ShowItemToolTips = false;
        foreach (ToolStripItem item in menu.Items) {
            var entry = item as ToolStripMenuItem;
            if (entry == null) continue;
            entry.Padding = new Padding(8, 7, 11, 7);
            if (entry.HasDropDownItems) Attach(entry.DropDown);
        }
        // A pre-sized menu may never fire SizeChanged after the renderer is attached.
        menu.Opening += delegate { RoundCorners(menu); };
        menu.SizeChanged += delegate { RoundCorners(menu); };
    }

    static void RoundCorners(ToolStripDropDown menu)
    {
        if (menu.IsDisposed || menu.Width < 16 || menu.Height < 16) return;
        using (var shape = TabButton.Rounded(menu.ClientRectangle, 12 * menu.DeviceDpi / 96F))
            menu.Region = new Region(shape);
    }

    sealed class Motion
    {
        readonly ToolStripDropDown popup;
        readonly bool appMenu;
        readonly Stopwatch clock = new Stopwatch();
        Timer pulse;
        ToolStripItem target;
        float from, center;
        long selectedAt;
        bool animate, entering, newHighlight;
        const int FadeMs = 105, RowMs = 145, GlideMs = 125;

        // The native popup keeps its full hit area throughout. Do not delay dismissal,
        // create additional windows or keep any timers running while the menu is idle.
        internal Motion(ToolStripDropDown menu, bool appMenu)
        {
            this.appMenu = appMenu;
            popup = menu;
            menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (e.Cancel) return;
                target = null;
                menu.BackColor = Paper;
                animate = UiTheme.Animations && SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast;
                entering = animate;
                if (animate) clock.Restart();
                menu.Opacity = animate ? .28 : 1;
            };
            menu.Opened += delegate { if (animate) StartPulse(); };
            menu.Closed += delegate { Reset(); };
            menu.Disposed += delegate { Reset(); };
        }

        void Reset()
        {
            if (pulse != null) { pulse.Dispose(); pulse = null; }
            animate = entering = false;
            target = null;
            clock.Reset();
        }

        void StartPulse()
        {
            if (pulse == null) {
                pulse = new Timer { Interval = 16 };
                pulse.Tick += Tick;
            }
            pulse.Start();
        }

        static float Ease(long elapsed, int duration)
        {
            float remaining = 1 - Math.Min(1, Math.Max(0, elapsed / (float)duration));
            return 1 - remaining * remaining * remaining;
        }

        void Tick(object sender, EventArgs args)
        {
            if (!popup.Visible || popup.IsDisposed) { Reset(); return; }
            long now = clock.ElapsedMilliseconds;
            if (entering) {
                if (popup.Opacity < 1) popup.Opacity = .28 + .72 * Ease(now, FadeMs);
                entering = now < RowMs + 9 * Math.Min(8, popup.Items.Count - 1);
            }
            if (!entering && (target == null || now - selectedAt >= GlideMs) && pulse != null) pulse.Stop();
            popup.Invalidate();
        }

        // One highlight shared by pointer, keyboard and submenu activation. Redirect
        // from the last drawn position when the selection changes mid-transition.
        internal void Highlight(Graphics g)
        {
            long now = clock.ElapsedMilliseconds;
            foreach (ToolStripItem row in popup.Items) {
                if (!(row is ToolStripMenuItem) || !row.Enabled || (!row.Selected && !row.Pressed)) continue;
                if (row != target) {
                    newHighlight = target == null;
                    from = newHighlight ? row.Bounds.Top + row.Height / 2F : center;
                    target = row;
                    selectedAt = now;
                    if (animate) StartPulse();
                }
                break;
            }
            if (target == null || !target.Enabled || !target.Available) return;
            float progress = animate ? Ease(now - selectedAt, GlideMs) : 1;
            center = from + (target.Bounds.Top + target.Height / 2F - from) * progress;
            float scale = g.DpiX / 96F;
            var box = new RectangleF(5*scale, center-target.Height/2F+scale,
                Math.Max(1, popup.ClientSize.Width-10*scale), Math.Max(1,target.Height-2*scale));
            var fill = HighlightColor(target.Text, appMenu);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = TabButton.Rounded(box, 8*scale))
            using (var brush = new SolidBrush(newHighlight ? Tint(fill, progress) : fill)) g.FillPath(brush, path);
        }

        internal float RowProgress(ToolStripItem item)
        {
            if (!entering) return 1;
            int index = Math.Min(8, popup.Items.IndexOf(item));
            return Ease(clock.ElapsedMilliseconds - 9 * index, RowMs);
        }
    }

    float RowProgress(ToolStripItem item)
    {
        Motion motion;
        return item.Owner != null && surfaces.TryGetValue(item.Owner, out motion) ? motion.RowProgress(item) : 1;
    }

    static Color Tint(Color ink, float opacity)
    {
        if (opacity >= 1) return ink;
        return Color.FromArgb((int)(Paper.R + (ink.R - Paper.R) * opacity),
            (int)(Paper.G + (ink.G - Paper.G) * opacity), (int)(Paper.B + (ink.B - Paper.B) * opacity));
    }

    internal static Color HighlightColor(string label, bool appMenu)
    {
        bool dark = UiTheme.Dark;
        if (label == "終了") return dark ? Color.FromArgb(84, 43, 52) : Color.FromArgb(255, 233, 235);
        if (appMenu) switch (label) {
            case "再起動": return dark ? Color.FromArgb(91, 72, 32) : Color.FromArgb(255, 243, 191);
            case "コメント定型文": return dark ? Color.FromArgb(40, 75, 98) : Color.FromArgb(196, 234, 255);
            case "Dashテンプレート": return dark ? Color.FromArgb(69, 64, 102) : Color.FromArgb(239, 237, 255);
        }
        return dark ? Color.FromArgb(65, 68, 78) : Color.FromArgb(233, 235, 240);
    }

    static string Symbol(string label)
    {
        switch (label) {
            case "新しいタブ": return "add";
            case "閲覧履歴": return "history";
            case "Dashテンプレート": return "layer-group";
            case "別ウィンドウに移動": return "open";
            case "左へ移動": return "arrow-left";
            case "右へ移動": return "arrow-right";
            case "上へ移動": return "arrow-up";
            case "下へ移動": return "arrow-down";
            case "タブを整理": return "layer-group";
            case "以降のタブを閉じる": return "right-long";
            case "以外を閉じる": return "square-minus";
            case "重複を整理": return "clone";
            case "タブを閉じる":
            case "タブを閉じて常駐": return "close";
            case "縦型タブ": return "vertical";
            case "すべてのウィンドウを表示": return "window-restore";
            case "コメント定型文": return "comment";
            case "設定…": return "settings";
            case "ホームページ":
            case "Petalを表示": return "house";
            case "接続テスト": return "connectivity";
            case "再起動": return "restart";
            case "終了": return "power-off";
            default: return null;
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(Paper);
        Motion motion;
        if (surfaces.TryGetValue(e.ToolStrip, out motion)) motion.Highlight(e.Graphics);
    }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var bounds = e.ToolStrip.ClientRectangle;
        if (bounds.Width < 2 || bounds.Height < 2) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shape = TabButton.Rounded(new RectangleF(0, 0, bounds.Width-1, bounds.Height-1), 12*e.Graphics.DpiX/96F))
        using (var pen = new Pen(Line)) e.Graphics.DrawPath(pen, shape);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int margin = (int)(12 * e.Graphics.DpiX / 96F);
        using (var pen = new Pen(Tint(Line, RowProgress(e.Item)))) e.Graphics.DrawLine(pen, margin, e.Item.Height/2, e.Item.Width-margin, e.Item.Height/2);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) { }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        float scale = e.Graphics.DpiX / 96F;
        float progress = RowProgress(e.Item);
        int offset = (int)Math.Round((1 - progress)*8*scale);
        int left = e.TextRectangle.Left;
        e.TextColor = Tint(!e.Item.Enabled ? SystemColors.GrayText : e.Item.Text == "終了" ? Accent : Ink, progress);
        // ToolStrip computes a baseline before applying the extra row padding.
        e.TextRectangle = new Rectangle(left+offset, 0, e.TextRectangle.Width, e.Item.Height);
        e.TextFormat |= TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        base.OnRenderItemText(e);
        var item = e.Item as ToolStripMenuItem;
        if (item == null || e.Text != item.Text) return;
        int size = (int)Math.Round(14*scale);
        var rect = new Rectangle(offset + (left-size)/2 + (int)(2*scale), (item.Height-size)/2, size, size);
        var color = !item.Enabled ? SystemColors.GrayText : item.Text == "終了" ? Accent : Muted;
        FontIcons.Draw(e.Graphics, item.Tag as string ?? Symbol(item.Text), rect, Tint(color, progress));
        if (item.Checked) {
            rect.X = e.ToolStrip.ClientSize.Width - size - (int)(12*scale);
            var tick = !item.Enabled ? SystemColors.GrayText :
                UiTheme.Dark ? Color.FromArgb(137, 188, 255) : Color.FromArgb(20, 99, 218);
            FontIcons.Draw(e.Graphics, "check", rect, Tint(tick, progress));
        }
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (e.Direction != ArrowDirection.Right || e.Item == null) { base.OnRenderArrow(e); return; }
        float scale = e.Graphics.DpiX / 96F;
        int size = (int)Math.Round(10*scale);
        var rect = new Rectangle(e.ArrowRectangle.Left-(int)(3*scale), (e.Item.Height-size)/2, size, size);
        FontIcons.Draw(e.Graphics, "chevron-right", rect, Tint(e.Item.Enabled ? Muted : SystemColors.GrayText, RowProgress(e.Item)));
    }
}
