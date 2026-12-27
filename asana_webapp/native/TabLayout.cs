using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    readonly TabCommand direction = new TabCommand(TabCommand.Symbol.Vertical);
    readonly TabCommand collapse = new TabCommand(TabCommand.Symbol.Collapse);
    readonly TabCommand more = new TabCommand(TabCommand.Symbol.More);
    readonly Label tabCount = new Label { TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(79, 81, 89),
        Font = new Font("Yu Gothic UI", 9.5F, FontStyle.Bold), AutoEllipsis = true, UseMnemonic = false };
    // autoCollapse is the saved mode. compactTabs is only the current visual state.
    bool verticalTabs, compactTabs, autoCollapse, groupClosing, tabsShown;
    readonly Timer sidebarWatch = new Timer { Interval = 50 };
    const int HoverDelay = 300, FoldDelay = 1000;
    readonly Stopwatch pointerClock = Stopwatch.StartNew(), blankPress = new Stopwatch();
    long? hoverSince, awaySince;
    Point lastBlank;
    bool waitForExit;

    bool OverSidebar()
    {
        return Visible && hubView == null && header.ClientRectangle.Contains(header.PointToClient(Cursor.Position));
    }

    void TrackSidebar()
    {
        if (!autoCollapse || closing || IsDisposed) return;
        // Child controls send their own leave/enter pair. Only crossing the
        // outside edge breaks a continuous hover, even between timer ticks.
        CheckSidebar(OverSidebar(), pointerClock.ElapsedMilliseconds);
    }

    void CheckSidebar(bool over, long now)
    {
        if (!over) waitForExit = false;
        bool busy = dragging != null || insertion >= 0 || appMenu.Visible ||
            tabs.Any(t => t.Header.ContextMenuStrip.Visible);
        if (!sidebarOpen) {
            if (!over || waitForExit || busy) {
                hoverSince = null;
                if (!over) sidebarWatch.Stop();
                return;
            }
            if (!hoverSince.HasValue) hoverSince = now;
            sidebarWatch.Interval = 16;
            sidebarWatch.Start();
            if (now - hoverSince.Value < HoverDelay) return;
            hoverSince = null;
            MoveSidebar(true);
        }

        sidebarWatch.Interval = 50;
        sidebarWatch.Start();
        if (over || busy) { awaySince = null; return; }
        if (!awaySince.HasValue) awaySince = now;
        if (Visible && now - awaySince.Value < FoldDelay) return;
        sidebarWatch.Stop();
        awaySince = null;
        MoveSidebar(false);
    }

    void ToggleSidebar()
    {
        if (verticalTabs && dragging == null) ChangeLayout(true, !autoCollapse);
    }

    // Count presses in screen coordinates. During a reveal, the two clicks can
    // land on different child controls and never raise a native DoubleClick.
    void SidebarMouseDown(object sender, MouseEventArgs e)
    {
        if (!verticalTabs || e.Button != MouseButtons.Left || dragging != null) { blankPress.Reset(); return; }
        Point point = ((Control)sender).PointToScreen(e.Location);
        Size tolerance = SystemInformation.DoubleClickSize;
        if (blankPress.IsRunning && blankPress.ElapsedMilliseconds <= SystemInformation.DoubleClickTime &&
            Math.Abs(point.X-lastBlank.X) <= tolerance.Width/2 && Math.Abs(point.Y-lastBlank.Y) <= tolerance.Height/2) {
            blankPress.Reset();
            ToggleSidebar();
        } else {
            lastBlank = point;
            blankPress.Restart();
        }
    }

    int TabPx(int units) { return (int)Math.Round(units * DeviceDpi / 96.0); }

    internal void ApplyChrome()
    {
        if (closing || IsDisposed) return;
        if (IsHandleCreated) UiTheme.ApplyTitleBar(Handle);
        if (tabsShown != UiTheme.Tabs) ApplyTabLayout(session.Data.Settings.vertical, session.Data.Settings.compact);
        if (!UiTheme.Animations) {
            StopTabMotion();
            if (sidebarClock.IsRunning) FinishSidebarMotion();
        }
        BackColor = content.BackColor = UiTheme.Window;
        SyncApiBanner();
        tabSpace.BackColor = header.BackColor = strip.BackColor = TabButton.Band;
        tabCount.ForeColor = UiTheme.Dark ? UiTheme.Muted : Color.FromArgb(79, 81, 89);
        foreach (var button in new [] { direction, collapse, more, plus }) button.ApplyColors();
        foreach (var tab in tabs) {
            tab.Header.ApplyColors();
            tab.CloseButton.ApplyColors();
            tab.Error.BackColor = UiTheme.ErrorBackground;
            tab.Error.ForeColor = UiTheme.ErrorText;
        }
        if (clipboardBar != null) {
            clipboardBar.BackColor = UiTheme.ClipboardBackground;
            foreach (Control item in clipboardBar.Controls)
                if (item is Label || item.Dock == DockStyle.Right && item.Text == "×") item.ForeColor = UiTheme.ClipboardText;
        }
        header.Invalidate(true);
    }

    void InstallTabBar()
    {
        tabSpace.Dock = DockStyle.Top;
        header.BackColor = strip.BackColor = TabButton.Band;
        tabSpace.Height = 40;
        strip.WrapContents = false;
        strip.AutoScroll = true;
        InstallTabMotion();
        strip.Paint += DrawTabInsert;
        sidebarWatch.Tick += delegate { TrackSidebar(); };
        Disposed += delegate { sidebarWatch.Dispose(); };
        foreach (Control part in new Control[] { header, strip, direction, collapse, more, tabCount, plus }) {
            part.MouseEnter += delegate { TrackSidebar(); };
            part.MouseLeave += delegate { TrackSidebar(); };
        }
        foreach (Control blank in new Control[] { header, strip, tabCount })
            blank.MouseDown += SidebarMouseDown;
        foreach (Control command in new Control[] { direction, collapse, more, plus })
            command.MouseDown += delegate { blankPress.Reset(); };
        Deactivate += delegate { blankPress.Reset(); };
        plus.Enabled = false;
        plus.Click += async delegate { await OpenHome(); };
        direction.Click += delegate { ChangeLayout(!verticalTabs, true); };
        collapse.Click += delegate { ToggleSidebar(); };
        // A click outside a ContextMenuStrip can dismiss it before the
        // underlying Button receives MouseDown. Consume that same press.
        bool closedByMore = false;
        appMenu.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs e) {
            closedByMore = e.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                more.ClientRectangle.Contains(more.PointToClient(Cursor.Position));
        };
        more.MouseLeave += delegate { closedByMore = false; };
        more.KeyDown += delegate { closedByMore = false; };
        more.Click += delegate {
            if (closedByMore || appMenu.Visible) {
                closedByMore = false;
                if (appMenu.Visible) appMenu.Close();
                return;
            }
            bool left = verticalTabs && !autoCollapse;
            appMenu.Show(more, new Point(left ? 0 : more.Width, autoCollapse ? 0 : more.Height),
                autoCollapse ? ToolStripDropDownDirection.AboveRight :
                left ? ToolStripDropDownDirection.BelowRight : ToolStripDropDownDirection.BelowLeft);
        };
        strip.Controls.Add(plus);
        header.Controls.AddRange(new Control[] { strip, direction, collapse, more, tabCount });
        HandleCreated += delegate { ApplyChrome(); };
        DpiChanged += delegate { if (!closing) BeginInvoke(new Action(ArrangeHeaders)); };
        ClientSizeChanged += delegate { ArrangeHeaders(); };
        Shown += delegate { ArrangeHeaders(); };
        var homeCommand = appMenu.Items.Add("新しいタブ", null, async delegate { await OpenHome(); });
        appMenu.Items.Add("閲覧履歴", null, delegate { ShowHub("history"); });
        appMenu.Items.Add("コメント定型文", null, delegate { ShowHub("comments"); });
        appMenu.Items.Add("Dashテンプレート", null, delegate { ShowHub("templates"); });
        appMenu.Items.Add(new ToolStripSeparator());
        var toggle = new ToolStripMenuItem("縦型タブ", null, delegate { ChangeLayout(!verticalTabs, true); });
        appMenu.Items.Add(toggle);
        appMenu.Opening += delegate {
            homeCommand.Text = UiTheme.Tabs ? "新しいタブ" : "ホームページ";
            toggle.Available = UiTheme.Tabs;
            toggle.Checked = verticalTabs;
        };
        appMenu.Items.Add("すべてのウィンドウを表示", null, delegate {
            foreach (var window in session.Windows.ToArray()) window.Reveal();
        });
        appMenu.Items.Add(new ToolStripSeparator());
        appMenu.Items.Add("設定…", null, delegate { ShowHub("settings"); });
        session.AddApplicationCommands(appMenu, this);
        ModernMenu.Apply(appMenu, appMenu: true);
        SetCommandTip(more, "アプリメニュー");
        SetCommandTip(plus, "新しいタブ");
        ApplyTabLayout(false, false);
    }

    void SetCommandTip(TabCommand button, string name)
    {
        button.AccessibleName = name;
        titles.SetToolTip(button, name);
        button.Invalidate();
    }

    internal void ApplyTabLayout(bool vertical, bool compact)
    {
        if (closing || IsDisposed) return;
        if (dragging != null) CancelTabDrag();
        tabsShown = UiTheme.Tabs;
        vertical = tabsShown && vertical;
        sidebarWatch.Stop();
        hoverSince = awaySince = null;
        blankPress.Reset();
        bool wasVertical = verticalTabs;
        autoCollapse = vertical && compact;
        // Releasing the pin must visibly fold, even with the cursor still on the rail.
        waitForExit = autoCollapse && OverSidebar();
        if (wasVertical && vertical) {
            SetTabDisplay(true, compactTabs);
            MoveSidebar(!autoCollapse);
        } else {
            StopSidebarMotion();
            sidebarOpen = !autoCollapse;
            sidebarFraction = sidebarOpen ? 1 : 0;
            SetTabDisplay(vertical, autoCollapse);
        }
        if (waitForExit) sidebarWatch.Start();
    }

    void SetTabDisplay(bool vertical, bool compact)
    {
        StopTabMotion();
        bool changeAxis = verticalTabs != vertical;
        verticalTabs = vertical; compactTabs = compact;
        strip.SidebarReveal = (float)sidebarFraction;
        SuspendLayout(); header.SuspendLayout();
        try {
            if (changeAxis) strip.AutoScrollPosition = Point.Empty;
            strip.FlowDirection = vertical ? FlowDirection.TopDown : FlowDirection.LeftToRight;
            tabSpace.Dock = vertical ? DockStyle.Left : DockStyle.Top;
            strip.Visible = tabsShown;
            direction.Visible = tabsShown && !compactTabs;
            direction.Glyph = vertical ? TabCommand.Symbol.Horizontal : TabCommand.Symbol.Vertical;
            SetCommandTip(direction, vertical ? "横型タブに切り替え" : "縦型タブに切り替え");
            collapse.Visible = vertical;
            collapse.Glyph = autoCollapse ? TabCommand.Symbol.Expand : TabCommand.Symbol.Collapse;
            SetCommandTip(collapse, autoCollapse ? "展開したまま固定" : "自動で折りたたむ");
            plus.ShowLabel = vertical && !compactTabs;
            tabCount.Visible = !tabsShown || plus.ShowLabel;
            plus.Invalidate();
        } finally { header.ResumeLayout(); ResumeLayout(); }
        ArrangeHeaders();
        if (tabsShown && changeAxis && selected != null && !selected.Closed) strip.ScrollControlIntoView(selected.Header);
    }

    void ArrangeHeaders()
    {
        if (arranging || closing || IsDisposed) return;
        arranging = true;
        StopTabMotion();
        strip.SuspendLayout();
        try {
            int row = TabPx(32), outer = TabPx(40), gap = TabPx(4), unit = TabPx(1);
            if (!tabsShown) {
                tabSpace.Height = row;
                header.SetBounds(0, 0, ClientSize.Width, row);
                more.SetBounds(header.Width-row-gap, 0, row, row);
                tabCount.SetBounds(3*gap, 0, Math.Max(1, more.Left-4*gap), row);
                tabCount.Text = selected == null || selected.Closed ? "" : selected.Header.Text;
                return;
            }
            int width;
            strip.Padding = new Padding(gap, TabPx(3), gap, TabPx(3));
            var margin = new Padding(unit);
            if (verticalTabs) {
                sidebarWide = Math.Min(TabPx(234), Math.Max(TabPx(165), ClientSize.Width - TabPx(454)));
                int bottom = autoCollapse ? outer : 0;
                int height = Math.Max(1, ClientSize.Height - outer - bottom);
                bool scrolling = (row + margin.Vertical) * (tabs.Count+1) + strip.Padding.Vertical > height;
                int scrollbar = scrolling ? SystemInformation.VerticalScrollBarWidth : 0;
                sidebarNarrow = TabPx(52) + scrollbar;
                tabSpace.Width = autoCollapse ? sidebarNarrow : sidebarWide;
                int layoutWidth = compactTabs ? sidebarNarrow : sidebarWide;
                header.SetBounds(0, 0, SidebarWidth(), ClientSize.Height);
                width = Math.Max(row, layoutWidth - strip.Padding.Horizontal - margin.Horizontal - scrollbar);
                direction.SetBounds(autoCollapse ? layoutWidth-row-gap : layoutWidth-outer-row, gap, row, row);
                tabCount.SetBounds(outer+2*gap, 0, Math.Max(1, layoutWidth-3*outer-2*gap), outer);
                tabCount.Text = "タブ  " + tabs.Count;
                collapse.SetBounds(TabPx(10), gap, row, row);
                more.SetBounds(autoCollapse ? TabPx(10) : layoutWidth-row-gap,
                    autoCollapse ? header.Height-outer+gap : gap, row, row);
                strip.SetBounds(0, outer, layoutWidth, height);
            } else {
                int space = Math.Max(1, ClientSize.Width - 2*outer);
                int available = space - row - strip.Padding.Horizontal - margin.Horizontal;
                width = Math.Max(TabPx(88), Math.Min(TabPx(210), available/Math.Max(1, tabs.Count) - margin.Horizontal));
                int scrollbar = (width + margin.Horizontal)*tabs.Count > available ? SystemInformation.HorizontalScrollBarHeight : 0;
                tabSpace.Height = outer + scrollbar;
                header.SetBounds(0, 0, ClientSize.Width, tabSpace.Height);
                direction.SetBounds(gap, gap, row, row);
                more.SetBounds(header.Width-row-gap, gap, row, row);
                strip.SetBounds(outer, 0, space, header.Height);
            }
            plus.Size = new Size(verticalTabs ? Math.Min(width, TabPx(132)) : row, row);
            plus.Margin = margin;
            for (int i = 0; i < tabs.Count; i++) {
                var tab = tabs[i];
                tab.Header.Margin = margin;
                tab.Header.Size = new Size(width, row);
                tab.Header.Vertical = verticalTabs;
                tab.Header.CompactNumber = compactTabs ? i+1 : 0;
                tab.Header.UpdateCloseButton();
                tab.CloseButton.SetBounds(width-TabPx(28), gap, TabPx(24), TabPx(24));
                tab.Header.Invalidate();
                strip.Controls.SetChildIndex(tab.Header, i);
            }
            strip.Controls.SetChildIndex(plus, tabs.Count);
        } finally { strip.ResumeLayout(); arranging = false; }
        strip.Invalidate();
    }

    void DrawTabInsert(object sender, PaintEventArgs e)
    {
        if (insertion < 0 || tabs.Count == 0) return;
        bool last = insertion >= tabs.Count;
        var h = tabs[last ? tabs.Count-1 : insertion].Header;
        using (var pen = new Pen(Color.FromArgb(232, 60, 78), TabPx(2))) {
            if (verticalTabs) {
                int y = last ? h.Bottom : h.Top-1;
                e.Graphics.DrawLine(pen, h.Left, y, h.Right, y);
            } else {
                int x = last ? h.Right : h.Left-1;
                e.Graphics.DrawLine(pen, x, h.Top, x, h.Bottom);
            }
        }
    }

    static ContextMenuStrip MakeTabMenu(BrowserTab tab)
    {
        var menu = new ContextMenuStrip();
        var detach = menu.Items.Add("別ウィンドウに移動", null, delegate { tab.Owner.DetachTab(tab, Cursor.Position); });
        var previous = menu.Items.Add("左へ移動", null, delegate { tab.Owner.ReorderTab(tab, tab.Owner.tabs.IndexOf(tab)-1); });
        var next = menu.Items.Add("右へ移動", null, delegate { tab.Owner.ReorderTab(tab, tab.Owner.tabs.IndexOf(tab)+1); });
        menu.Items.Add(new ToolStripSeparator());
        var organize = new ToolStripMenuItem("タブを整理");
        menu.Items.Add(organize);
        var after = organize.DropDownItems.Add("以降のタブを閉じる", null, async delegate { await tab.Owner.CloseGroup(tab, TabGroup.After); });
        var others = organize.DropDownItems.Add("以外を閉じる", null, async delegate { await tab.Owner.CloseGroup(tab, TabGroup.Others); });
        var duplicates = organize.DropDownItems.Add("重複を整理", null, async delegate { await tab.Owner.CloseGroup(tab, TabGroup.Duplicates); });
        var close = menu.Items.Add("タブを閉じる", null, async delegate { await tab.Owner.CloseTab(tab); });
        menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            var owner = tab.Owner;
            int index = owner.tabs.IndexOf(tab);
            if (index < 0 || !owner.CanOrganize(tab)) { e.Cancel = true; return; }
            previous.Text = owner.verticalTabs ? "上へ移動" : "左へ移動";
            next.Text = owner.verticalTabs ? "下へ移動" : "右へ移動";
            previous.Enabled = index > 0; next.Enabled = index+1 < owner.tabs.Count;
            detach.Enabled = tab.View.CoreWebView2 != null;
            after.Enabled = next.Enabled;
            others.Enabled = owner.tabs.Count > 1;
            duplicates.Enabled = owner.GroupTargets(tab, TabGroup.Duplicates).Count > 0;
            close.Text = owner.tabs.Count == 1 ? "タブを閉じて常駐" : "タブを閉じる";
        };
        ModernMenu.Apply(menu);
        return menu;
    }

    internal enum TabGroup { After, Others, Duplicates }
    bool CanOrganize(BrowserTab tab)
    {
        return UiTheme.Tabs && !closing && !session.Exiting && !windowClosePending && !groupClosing &&
            !tab.Closed && tab.Owner == this && !tabs.Any(t => t.ClosePending);
    }

    // Exact URLs retain query, fragment and inbox story identity. A title alone is
    // never enough to decide two pages (possibly with distinct edits) are duplicates.
    static string DuplicateKey(BrowserTab tab)
    {
        if (tab.Closed || tab.Crashed || tab.View.CoreWebView2 == null) return null;
        try {
            string url = tab.View.CoreWebView2.Source;
            return NotificationBridge.Trusted(url) ? url : null;
        } catch (InvalidOperationException) { return null; }
          catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    List<BrowserTab> GroupTargets(BrowserTab anchor, TabGroup group)
    {
        if (group == TabGroup.After) return tabs.Skip(tabs.IndexOf(anchor)+1).ToList();
        if (group == TabGroup.Others) return tabs.Where(t => t != anchor).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new List<BrowserTab>();
        foreach (var tab in tabs.OrderBy(t => t == anchor ? 0 : t == selected ? 1 : 2)) {
            string key = DuplicateKey(tab);
            if (key != null && !seen.Add(key)) duplicates.Add(tab);
        }
        return duplicates;
    }

    internal async Task CloseGroup(BrowserTab anchor, TabGroup group)
    {
        if (!CanOrganize(anchor) || !tabs.Contains(anchor)) return;
        var targets = GroupTargets(anchor, group);
        if (targets.Count == 0) return;
        groupClosing = true;
        try {
            if (targets.Contains(selected)) SelectTab(anchor);
            targets.Reverse();
            foreach (var target in targets) {
                if (closing || session.Exiting || anchor.Closed || anchor.Owner != this || tabs.Count <= 1) break;
                if (target.Closed || target.Owner != this) continue;
                if (group == TabGroup.Duplicates && !GroupTargets(anchor, group).Contains(target)) continue;
                if (!await CloseTab(target)) break; // Respect the page's beforeunload cancellation.
            }
        } finally { groupClosing = false; }
    }
}
