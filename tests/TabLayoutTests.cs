using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Real controls and real WebViews on the isolated fixture. These checks call
// the layout and grouping methods without emulating a mouse or keyboard.
internal static class TabLayoutTests
{
    static T Field<T>(BrowserForm form, string name)
    {
        return (T)typeof(BrowserForm).GetField(name, System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(form);
    }

    internal static void CheckCaption(BrowserForm form, bool popup)
    {
        var icon = Field<TabCommand>(form, "appIcon");
        var minimize = Field<Button>(form, "minimizeButton");
        var maximize = Field<Button>(form, "maximizeButton");
        var close = Field<Button>(form, "closeWindowButton");
        int top = form.OverlayBounds.Top;
        TransferTests.Check(icon.Parent == form && icon.Visible && icon.Enabled != popup &&
            icon.Glyph == TabCommand.Symbol.AppIcon && icon.AccessibleName == "アプリメニュー" &&
            icon.Left >= 0 && icon.Left < icon.Width && icon.Bottom <= top,
            "Left application icon missing, misplaced or incorrectly enabled");
        TransferTests.Check(new[] { minimize, maximize, close }.All(b => b.Parent == form && b.Visible &&
            b.Enabled && b.Width > 0 && b.Height > 0 && b.Top >= 0 && b.Bottom <= top) &&
            minimize.AccessibleName == "最小化" && close.AccessibleName == "閉じる" &&
            maximize.AccessibleName == (form.WindowState == FormWindowState.Maximized ? "元に戻す" : "最大化") &&
            minimize.Right == maximize.Left &&
            maximize.Right == close.Left && close.Right == form.ClientSize.Width,
            "Window controls unavailable, overlapping or detached from the right edge");
    }

    static void VerifyMenu(BrowserForm form, bool vertical)
    {
        CheckCaption(form, false);
        var icon = Field<TabCommand>(form, "appIcon");
        var menu = Field<ContextMenuStrip>(form, "appMenu");
        try {
            icon.PerformClick();
            TransferTests.Check(menu.Visible && menu.SourceControl == icon &&
                menu.Items.OfType<ToolStripMenuItem>().Any(i => i.Available && i.Text == "Asanize 設定") &&
                menu.Items.OfType<ToolStripMenuItem>().Any(i => i.Available && i.Text == "縦型タブ" && i.Checked == vertical),
                "Application icon did not open the tab menu with the current layout");
            icon.PerformClick();
            TransferTests.Check(!menu.Visible, "A second application icon click should dismiss the menu");
        } finally { if (menu.Visible) menu.Close(); }
    }

    static async Task ClickWindowButton(BrowserForm form, string field, FormWindowState expected)
    {
        Field<Button>(form, field).PerformClick();
        for (int i=0; i<50 && form.WindowState!=expected; i++) await Task.Delay(20);
        TransferTests.Check(form.Visible && form.WindowState == expected, field + " failed to enter " + expected);
    }

    static async Task VerifyWindowButtons(BrowserForm form, BrowserTab tab)
    {
        var core = tab.View.CoreWebView2;
        var initial = form.WindowState;
        var normal = initial == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
        try {
            form.WindowState = FormWindowState.Normal;
            VerifyMenu(form, false);
            var before = form.Bounds;
            for (int i = 0; i < 2; i++) {
                await ClickWindowButton(form, "maximizeButton", FormWindowState.Maximized);
                CheckCaption(form, false);
                await ClickWindowButton(form, "maximizeButton", FormWindowState.Normal);
                TransferTests.Check(form.Bounds == before,
                    "Maximize/restore changed window bounds: " + before + " -> " + form.Bounds);
            }
            await ClickWindowButton(form, "minimizeButton", FormWindowState.Minimized);
            form.Reveal();
            TransferTests.Check(form.WindowState == FormWindowState.Normal && form.Visible && form.Bounds == before,
                "Minimize/restore changed window bounds: " + before + " -> " + form.Bounds);
            Field<Button>(form, "closeWindowButton").PerformClick();
            for (int i=0; i<50 && form.Visible; i++) await Task.Delay(20);
            TransferTests.Check(!form.IsDisposed && !form.Visible && !tab.Closed, "Window close must hide to tray");
            form.Reveal();
            TransferTests.Check(tab.View.Visible && tab.View.CoreWebView2 == core && tab.Header.Selected,
                "Restoring the window lost the active WebView");
        } finally {
            if (!form.IsDisposed) {
                if (!form.Visible) form.Reveal();
                form.WindowState = FormWindowState.Normal;
                if (form.Bounds != normal) form.Bounds = normal;
                form.WindowState = initial;
            }
        }
        Program.Log("verify-caption-window-controls-maximize-restore-minimize-tray");
    }

    static void Press(Control target, Point screen)
    {
        Point p = target.PointToClient(screen);
        typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance).Invoke(target, new object[] {
                new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0)
            });
    }

    static async Task VerifySidebar(BrowserForm form, BrowserTab tab)
    {
        var strip = tab.Header.Parent;
        var header = strip.Parent;
        var page = tab.View.Parent;
        var core = tab.View.CoreWebView2;
        int narrow = header.Width;
        var original = page.Bounds;
        TransferTests.Check(page.Left==narrow && form.Controls.GetChildIndex(header)<form.Controls.GetChildIndex(page),
            "Sidebar must be in front and reserve only the rail");
        string width = await core.ExecuteScriptAsync("window.sidebarResizes=0;window.addEventListener('resize',()=>window.sidebarResizes++);innerWidth");
        int pageChanges = 0;
        EventHandler changed = delegate { pageChanges++; };
        page.SizeChanged += changed;
        // Feed the same monotonic times as the pointer handlers, without moving the real cursor.
        Action<bool,long> hover = (inside,ms) => TransferTests.Call(form,"CheckSidebar",inside,ms);
        hover(false,0);
        hover(true,1);
        hover(true,290);
        hover(false,299);
        TransferTests.Check(header.Width==narrow && tab.Header.CompactNumber!=0,
            "A brief pass over the sidebar opened it");
        hover(true,310);
        hover(true,420); // moving between child controls must not restart the clock
        hover(true,609);
        TransferTests.Check(header.Width==narrow && tab.Header.CompactNumber!=0,
            "Separate hovers accumulated or opened before 300ms");
        hover(true,610);
        TransferTests.Check(tab.Header.CompactNumber==0,"Continuous 300ms hover did not open the sidebar");
        await Task.Delay(100);
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(header.Width>narrow && header.Width<strip.Width,"Sidebar did not expand smoothly");
        await Task.Delay(240);
        int wide = header.Width;
        TransferTests.Check(wide>narrow && header.Right>page.Left && page.Bounds==original && tab.CloseButton.Visible,
            "Auto expansion changed the page bounds or failed to overlap it");
        hover(true,1000);
        hover(false,1100);
        hover(true,2099);
        hover(false,2200);
        hover(false,3199);
        TransferTests.Check(header.Width==wide && tab.Header.CompactNumber==0,
            "Re-entry did not cancel the fold deadline");
        hover(false,3200);
        await Task.Delay(90);
        int during = header.Width;
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(during>narrow && during<wide,"Sidebar did not shrink smoothly");
        TransferTests.Call(form,"MoveSidebar",true);
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(header.Width==during,"Reversal jumped to an endpoint");
        await Task.Delay(300);
        TransferTests.Check(header.Width==wide,"Reversal did not settle");
        TransferTests.Call(form,"MoveSidebar",false);
        await Task.Delay(320);
        page.SizeChanged -= changed;
        TransferTests.Check(header.Width==narrow && pageChanges==0 && page.Bounds==original &&
            await core.ExecuteScriptAsync("innerWidth")==width && await core.ExecuteScriptAsync("window.sidebarResizes")=="0",
            "Hover animation resized WebView2");
        TransferTests.Check(form.DropIndex(header.PointToScreen(new Point(narrow+8,strip.Top+12)))==-1,
            "Hidden portion accepted drops");

        // Simulate two single presses on adjacent blank surfaces, including while moving.
        var point = strip.PointToScreen(new Point(9,strip.Height-16));
        Press(strip,point);
        TransferTests.Call(form,"MoveSidebar",true);
        Press(header,point);
        await Task.Delay(340);
        TransferTests.Check(header.Width==wide && page.Left==wide && tab.Header.CompactNumber==0,
            "Cross-control double press did not pin the sidebar");
        Press(strip,point);
        Press(strip,point);
        await Task.Delay(320);
        TransferTests.Check(header.Width==narrow && page.Left==narrow && tab.Header.CompactNumber!=0,
            "Unpin did not fold immediately");
        Program.Log("verify-hover-300ms-pass-cancel-fold-1s-overlay-no-resize-reverse-blank-double-press");
    }

    static void VerifyCorners(ToolStripDropDown menu)
    {
        if (SystemInformation.HighContrast) return;
        var region = menu.Region;
        int right = menu.ClientSize.Width-1, bottom = menu.ClientSize.Height-1;
        TransferTests.Check(region != null && region.IsVisible(right/2,bottom/2) &&
            !region.IsVisible(0,0) && !region.IsVisible(right,0) &&
            !region.IsVisible(0,bottom) && !region.IsVisible(right,bottom), "Tab menu has square corners");
    }

    static void VerifyGlide(RectangleF start, RectangleF end)
    {
        var previous = start;
        const int duration = BrowserForm.SelectionDurationMs;
        for (int i = 0; i <= duration; i++) {
            var frame = BrowserForm.Slide(start, end, i / (float)duration);
            TransferTests.Check(frame.Size == start.Size, "Selection stretched during a page switch");
            TransferTests.Check(frame.X >= Math.Min(previous.X, end.X) && frame.X <= Math.Max(previous.X, end.X) &&
                frame.Y >= Math.Min(previous.Y, end.Y) && frame.Y <= Math.Max(previous.Y, end.Y),
                "Selection overshot or reversed direction");
            if (i == 0) TransferTests.Check(frame == start, "Selection jumped on the first frame");
            if (i == duration / 2) TransferTests.Check(frame != start && frame != end, "Missing selection slide");
            previous = frame;
        }
        TransferTests.Check(previous == end, "Selection missed the destination");
    }

    static async Task VerifySinglePage(BrowserForm form, BrowserTab first, BrowserTab active)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var strip = (TabStrip)active.Header.Parent;
        var icon = Field<TabCommand>(form, "appIcon");
        var menu = Field<ContextMenuStrip>(form, "appMenu");
        var session = Field<AppSession>(form, "session");
        var saved = session.Data.Settings.Copy();
        var single = saved.Copy();
        single.tabs = single.animations = false;
        single.theme = "dark";
        var core = active.View.CoreWebView2;
        try {
            TransferTests.Call(form, "SaveSettings", single);
            CheckCaption(form, false);
            TransferTests.Check(!UiTheme.Animations && UiTheme.Dark && !strip.Visible && icon.Visible &&
                strip.Parent.BackColor.GetBrightness() < .5f, "Single page must retain the dark app menu button");
            icon.PerformClick();
            TransferTests.Check(menu.Visible && menu.Items[0].Text == "ホームページ" &&
                !menu.Items.Cast<ToolStripItem>().Any(i => i.Available && i.Text == "縦型タブ"), "Tab commands still visible");
            icon.PerformClick();
            TransferTests.Check(!menu.Visible, "Pressing the icon again did not dismiss the menu");
            TransferTests.Call(form, "QueueShortcut", Keys.Control | Keys.Tab);
            await Task.Yield();
            TransferTests.Check(active.View.Visible && !first.View.Visible, "Ctrl+Tab selected a hidden page");
            await core.ExecuteScriptAsync("history.replaceState(null,'','?single=1')");
            for (int i=0; i<80 && !core.Source.EndsWith("?single=1"); i++) await Task.Delay(20);
            TransferTests.Check(core.Source.EndsWith("?single=1"), "Failed to prepare single-page navigation");
            TransferTests.Call(form, "QueueShortcut", Keys.Control | Keys.T);
            for (int i=0; i<100 && core.Source.EndsWith("?single=1"); i++) await Task.Delay(20);
            TransferTests.Check(!core.Source.EndsWith("?single=1") && active.View.CoreWebView2 == core &&
                TransferTests.Tabs(form).SequenceEqual(new[]{first,active}), "Ctrl+T must reuse the selected WebView");
            await TransferTests.Ready(active);
        } finally {
            if (menu.Visible) menu.Close();
            TransferTests.Call(form, "SaveSettings", saved);
        }
        TransferTests.Check(strip.Visible && active.CloseButton.Visible && active.Header.Selected, "Tab controls not restored");
        // Use a tab outside the actual pointer so the synthetic leave cannot
        // represent a transfer from the header to its close button.
        var inactive = first.Header.ClientRectangle.Contains(first.Header.PointToClient(Cursor.Position)) ? active : first;
        if (inactive == active) form.SelectTab(first);
        var enter = typeof(TabButton).GetMethod("OnMouseEnter", flags);
        var leave = typeof(TabButton).GetMethod("OnMouseLeave", flags);
        enter.Invoke(inactive.Header, new object[]{ EventArgs.Empty });
        TransferTests.Check(inactive.CloseButton.Visible, "Inactive hovered tab has no close button");
        leave.Invoke(inactive.Header, new object[]{ EventArgs.Empty });
        TransferTests.Check(!inactive.CloseButton.Visible, "Inactive tab retained an invisible close target");
        if (inactive == active) form.SelectTab(active);
        Program.Log("verify-single-page-shortcuts-icon-menu-dark-tab-controls-hover-close");
    }

    internal static async Task Verify(BrowserForm form)
    {
        var origin = new RectangleF(0,0,100,32);
        foreach (var target in new[] { new RectangleF(300,0,100,32), new RectangleF(0,34,100,32) }) {
            VerifyGlide(origin, target);
            VerifyGlide(target, origin);
        }
        var tabs = TransferTests.Tabs(form);
        var anchor = tabs.Single();
        await VerifyWindowButtons(form, anchor);
        await form.OpenHome();
        var other = tabs.Last();
        await TransferTests.Ready(other);
        var core = other.View.CoreWebView2;
        await core.ExecuteScriptAsync("history.replaceState(null,'','?task=2'); document.querySelector('input').value='preserved'");
        for (int i = 0; i < 100 && !core.Source.EndsWith("?task=2"); i++) await Task.Delay(20);
        TransferTests.Check(core.Source.EndsWith("?task=2"), "The fixture did not navigate to a distinct URL");

        form.ApplyTabLayout(true, false);
        await Task.Yield();
        var first = anchor.Header;
        var second = other.Header;
        var strip = (TabStrip)first.Parent;
        VerifyMenu(form, true);
        TransferTests.Check(strip.Parent.Top == form.OverlayBounds.Top && other.View.Parent.Top >= strip.Parent.Top,
            "Vertical sidebar or page overlaps the window controls");
        form.SelectTab(anchor);
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast) {
            TransferTests.Check(!strip.Highlight.IsEmpty,"Missing vertical slide");
            await Task.Delay(65);
            TransferTests.Check(strip.Highlight.Top<second.Top && strip.Highlight.Top>=first.Top,"Vertical motion");
        }
        form.SelectTab(other);
        await Task.Delay(BrowserForm.SelectionDurationMs + 50);
        TransferTests.Check(strip.Highlight.IsEmpty && second.Selected,"Slide did not settle");
        int expandedWidth = first.Width;
        TransferTests.Check(first.Left == second.Left && second.Top >= first.Bottom && other.CloseButton.Visible,
            "Expanded tabs must stack vertically and retain close controls");
        TransferTests.Check(form.DropIndex(second.PointToScreen(new Point(8, 1))) == 1 &&
            form.DropIndex(second.PointToScreen(new Point(8, second.Height-2))) == 2, "Vertical drop targets ignore the Y axis");
        TransferTests.Check(first.Parent.Parent.Right <= other.View.Parent.Left,
            "Vertical bar overlaps the selected page");
        var press = new MouseEventArgs(MouseButtons.Left, 1, 8, 8, 0);
        // DropWindow hit-tests the desktop. Keep the synthetic drag target
        // unobstructed even when the test process cannot take foreground focus.
        bool wasTopMost = form.TopMost;
        var priorLocation = form.Location;
        try {
            form.Location = new Point(180, 130);
            form.TopMost = true;
            form.BringToFront();
            form.Activate();
            await Task.Delay(230);
            TransferTests.Call(form, "StartTabDrag", other, press);
            var offset = second.PointToClient(first.PointToScreen(new Point(8, 4)));
            TransferTests.Call(form, "MoveTabDrag", other, new MouseEventArgs(MouseButtons.Left, 0, offset.X, offset.Y, 0));
            TransferTests.Check(tabs[0] == other && second.Capture, "Order must change before release");
            await Task.Delay(220);
            TransferTests.Check(second.Top < first.Top && other.View.CoreWebView2 == core, "Animated drag lost target or view");
            TransferTests.Call(form, "CancelTabDrag", true);
        } finally {
            form.TopMost = wasTopMost;
            form.Location = priorLocation;
        }
        TransferTests.Check(tabs[0] == anchor && first.Top < second.Top, "Drag cancellation");
        Program.Log("verify-live-reorder-before-release");
        var organize = first.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "タブを整理");
        TransferTests.Check(organize.DropDownItems.Cast<ToolStripItem>().Select(i => i.Text)
            .SequenceEqual(new[] { "以降のタブを閉じる", "以外を閉じる", "重複を整理" }), "Incorrect bulk actions");

        first.ContextMenuStrip.Show(first, Point.Empty);
        VerifyCorners(first.ContextMenuStrip);
        organize.ShowDropDown();
        VerifyCorners(organize.DropDown);
        first.ContextMenuStrip.Close();

        form.ApplyTabLayout(true, true);
        await Task.Delay(320);
        await VerifySidebar(form, other);
        VerifyMenu(form, true);
        TransferTests.Check(first.Width < expandedWidth && second.CompactNumber == 2 && !other.CloseButton.Visible &&
            !String.IsNullOrEmpty(second.AccessibleName), "Collapsed tab identity or control visibility failed");
        await form.OpenHome();
        var duplicate = tabs.Last();
        await TransferTests.Ready(duplicate);
        TransferTests.Check(duplicate.Header.CompactNumber == 3, "Collapsed tabs lost numbering when adding a tab");
        await form.CloseGroup(anchor, BrowserForm.TabGroup.Duplicates);
        TransferTests.Check(duplicate.Closed && tabs.SequenceEqual(new[] { anchor, other }),
            "Duplicate cleanup failed to preserve the clicked tab and the same-titled distinct URL");
        await form.OpenHome();
        var tail = tabs.Last();
        await TransferTests.Ready(tail);
        await form.CloseGroup(other, BrowserForm.TabGroup.After);
        TransferTests.Check(tail.Closed && tabs.SequenceEqual(new[] { anchor, other }) && other.Header.Selected,
            "Closing later tabs changed the clicked tab or the prefix");

        form.ChangeLayout(false, true);
        await Task.Yield();
        CheckCaption(form, false);
        var box = form.RectangleToClient(strip.RectangleToScreen(strip.ClientRectangle));
        TransferTests.Check(box.Left >= Field<TabCommand>(form, "appIcon").Right &&
            box.Right <= Field<Button>(form, "minimizeButton").Left && box.Top < form.OverlayBounds.Top &&
            other.View.Parent.Top >= form.OverlayBounds.Top, "Tabs and window controls do not share one row");
        TransferTests.Check(first.Top == second.Top && first.Right <= second.Left && other.CloseButton.Visible &&
            second.CompactNumber == 0, "Switching back to horizontal tabs failed");
        TransferTests.Check(core == other.View.CoreWebView2 &&
            await core.ExecuteScriptAsync("document.querySelector('input').value") == "\"preserved\"",
            "Tab layout or cleanup replaced a retained WebView");
        await form.CloseGroup(anchor, BrowserForm.TabGroup.Others);
        await form.CloseGroup(anchor, BrowserForm.TabGroup.Others);
        TransferTests.Check(other.Closed && tabs.Single() == anchor && anchor.Header.Selected && form.Visible,
            "Closing other tabs must leave the clicked tab visible, even when it is the only one");
        var opening = form.OpenHome();
        var added = tabs.Last();
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(added.Header.Reveal<1,"Missing open animation");
        await opening;
        await TransferTests.Ready(added);
        await Task.Delay(270);
        TransferTests.Check(added.Header.Reveal==1 && added.Header.Width==first.Width,"Opening did not settle");
        await VerifySinglePage(form, anchor, added);
        var close = (Task<bool>)typeof(BrowserForm).GetMethod("CloseTab",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(form,new object[]{added});
        TransferTests.Check(await close && added.Closed && anchor.Header.Selected,"Animated close failed");
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(strip.Controls.Count==3,"No closing animation");
        await Task.Delay(290);
        TransferTests.Check(strip.Controls.Count==2 && strip.Highlight.IsEmpty && first.Width>0,"Header cleanup after close");
        Program.Log("verify-tab-layout-compact-drop-bulk-actions-and-motion");
    }
}
