using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    // Keep the WebViews and input routing live. Only the header strip participates.
    internal const int SelectionDurationMs = 160;
    readonly Timer tabPulse = new Timer { Interval = 16 };
    readonly Stopwatch glide = new Stopwatch(), resize = new Stopwatch();
    RectangleF glideFrom;
    TabButton sizingTab;
    Size finalSize;
    int startWidth;
    bool shrinking;

    bool CanAnimateTabs {
        get { return UiTheme.Tabs && UiTheme.Animations && Visible && !closing && !windowClosePending && !session.Exiting &&
            WindowState != FormWindowState.Minimized && SystemInformation.IsMenuAnimationEnabled &&
            !SystemInformation.HighContrast; }
    }

    // Animate the clipping edge, not the tab list or the page. The full-width
    // buttons remain in place throughout a reveal and never reflow per frame.
    readonly Timer sidebarPulse = new Timer { Interval = 16 };
    readonly Stopwatch sidebarClock = new Stopwatch();
    int sidebarNarrow, sidebarWide;
    bool sidebarOpen;
    double sidebarFraction, sidebarFrom, sidebarDuration;

    int SidebarWidth()
    {
        return sidebarNarrow + (int)Math.Round((sidebarWide-sidebarNarrow)*sidebarFraction);
    }

    void StopSidebarMotion()
    {
        sidebarPulse.Stop();
        sidebarClock.Reset();
    }

    void MoveSidebar(bool open)
    {
        if (!verticalTabs || closing || IsDisposed) return;
        sidebarOpen = open;
        sidebarFrom = sidebarFraction;
        double distance = open ? 1-sidebarFrom : sidebarFrom;
        if (open && compactTabs) SetTabDisplay(true, false);
        if (distance < .001 || !CanAnimateTabs) { FinishSidebarMotion(); return; }
        sidebarDuration = Math.Max(90, (open ? 190 : 160) * Math.Sqrt(distance));
        sidebarClock.Restart();
        sidebarPulse.Start();
    }

    void RenderSidebar()
    {
        if (closing || !verticalTabs || IsDisposed) { StopSidebarMotion(); return; }
        double t = sidebarClock.Elapsed.TotalMilliseconds / sidebarDuration;
        if (t >= 1 || !CanAnimateTabs) { FinishSidebarMotion(); return; }
        // Both directions start and finish at rest.
        double eased = t*t*(3-2*t);
        sidebarFraction = sidebarFrom + ((sidebarOpen ? 1 : 0)-sidebarFrom)*eased;
        PaintSidebarFrame();
    }

    void PaintSidebarFrame()
    {
        strip.SidebarReveal = (float)sidebarFraction;
        header.Width = SidebarWidth();
        // Paint the exposed edge and its children in the same frame.
        header.Refresh();
    }

    void FinishSidebarMotion()
    {
        StopSidebarMotion();
        sidebarFraction = sidebarOpen ? 1 : 0;
        if (compactTabs == sidebarOpen) SetTabDisplay(true, !sidebarOpen);
        PaintSidebarFrame();
    }

    void InstallTabMotion()
    {
        sidebarPulse.Tick += delegate { RenderSidebar(); };
        Disposed += delegate { sidebarPulse.Dispose(); };
        tabPulse.Tick += delegate { RenderTabMotion(); };
        strip.Scroll += delegate { StopTabMotion(); };
        VisibleChanged += delegate { if (!Visible) StopTabMotion(); };
        Disposed += delegate { tabPulse.Dispose(); };
    }

    RectangleF SelectionBounds()
    {
        if (glide.IsRunning) return strip.Highlight;
        if (selected == null || selected.Closed || selected.Owner != this) return RectangleF.Empty;
        return selected.Header.Bounds;
    }

    void AnimateSelection(RectangleF origin)
    {
        if (!CanAnimateTabs || origin.IsEmpty || !origin.IntersectsWith(strip.ClientRectangle)) return;
        glideFrom = strip.Highlight = origin;
        glide.Restart();
        tabPulse.Start();
    }

    void AnimateTabSize(TabButton button, int previousWidth, bool removing)
    {
        if (!CanAnimateTabs) { if (removing) button.Dispose(); return; }
        sizingTab = button;
        finalSize = tabs[0].Header.Size;
        startWidth = previousWidth;
        shrinking = removing;
        resize.Restart();
        RenderTabMotion();
        tabPulse.Start();
    }

    // Use the same progress for both edges so neither overshoots the destination.
    internal static RectangleF Slide(RectangleF start, RectangleF end, float t)
    {
        float u = 1 - t, amount = 1 - u*u*u;
        return new RectangleF(start.X + (end.X-start.X)*amount, start.Y + (end.Y-start.Y)*amount,
            start.Width + (end.Width-start.Width)*amount, start.Height + (end.Height-start.Height)*amount);
    }

    readonly Stopwatch reorderClock = new Stopwatch();
    readonly Dictionary<BrowserTab, Rectangle> slots = new Dictionary<BrowserTab, Rectangle>();
    Dictionary<BrowserTab, Rectangle> origins;

    Rectangle Slot(BrowserTab tab)
    {
        Rectangle target;
        return slots.TryGetValue(tab, out target) ? target : tab.Header.Bounds;
    }

    void SlideReorder(BrowserTab tab, int old, int index)
    {
        var previous = tabs.ToDictionary(t => t, t => t.Header.Bounds);
        tabs.RemoveAt(old);
        tabs.Insert(index, tab);
        for (int i=0; i<tabs.Count; i++) tabs[i].Header.Divider = i+1 != index;
        ArrangeHeaders();
        Program.Log("tab-order " + String.Join(",", tabs.Select(t => t.Id.ToString())));
        if (!CanAnimateTabs) return;
        origins = previous;
        foreach (var t in tabs) slots[t] = t.Header.Bounds;
        reorderClock.Restart();
        RenderReorder(0);
        tabPulse.Start();
    }

    void RenderReorder(float progress)
    {
        // FlowLayoutPanel still owns the final slots. Interpolate only the child bounds.
        strip.SuspendLayout();
        try {
            foreach (var pair in slots)
                if (!pair.Key.Header.IsDisposed && pair.Key.Owner == this)
                    pair.Key.Header.Bounds = Rectangle.Round(Slide(origins[pair.Key], pair.Value, progress));
        } finally { strip.ResumeLayout(false); }
        if (progress >= 1) {
            reorderClock.Reset();
            slots.Clear();
            origins = null;
        }
    }

    void RenderTabMotion()
    {
        if (!CanAnimateTabs || selected == null || selected.Closed) { StopTabMotion(); return; }
        if (sizingTab != null) {
            float t = Math.Min(1, resize.ElapsedMilliseconds / (shrinking ? 155f : 195f));
            float progress = 1 - (1-t)*(1-t)*(1-t);
            SizeTabFrame(progress);
        }
        if (reorderClock.IsRunning) RenderReorder(Math.Min(1, reorderClock.ElapsedMilliseconds / 160f));
        if (glide.IsRunning) {
            float t = Math.Min(1, glide.ElapsedMilliseconds / (float)SelectionDurationMs);
            strip.Highlight = Slide(glideFrom, selected.Header.Bounds, t);
            if (t >= 1) { glide.Reset(); strip.Highlight = RectangleF.Empty; }
        }
        strip.Invalidate(true);
        if (sizingTab == null && !glide.IsRunning && !reorderClock.IsRunning) {
            tabPulse.Stop();
            if (dragging == null) strip.ScrollControlIntoView(selected.Header);
        }
    }

    void SizeTabFrame(float progress)
    {
        strip.SuspendLayout();
        try {
            int width = (int)Math.Round(startWidth + (finalSize.Width-startWidth)*progress);
            if (!verticalTabs && startWidth != finalSize.Width)
                foreach (var tab in tabs) tab.Header.Width = width;
            float fraction = shrinking ? 1-progress : progress;
            sizingTab.Reveal = fraction;
            if (verticalTabs) sizingTab.Height = Math.Max(1, (int)Math.Round(finalSize.Height*fraction));
            else sizingTab.Width = Math.Max(1, (int)Math.Round((shrinking ? startWidth : finalSize.Width)*fraction));
            if (progress >= 1) {
                if (shrinking) sizingTab.Dispose();
                sizingTab = null;
                resize.Reset();
            }
        } finally { strip.ResumeLayout(); }
    }

    void StopTabMotion()
    {
        if (reorderClock.IsRunning) RenderReorder(1);
        if (!tabPulse.Enabled && sizingTab == null && !glide.IsRunning) return;
        tabPulse.Stop();
        glide.Reset();
        strip.Highlight = RectangleF.Empty;
        if (sizingTab != null) SizeTabFrame(1);
        strip.Invalidate(true);
    }
}
