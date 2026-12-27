using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    // Keep the WebViews and input routing live. Only the header strip participates.
    readonly Timer tabPulse = new Timer { Interval = 16 };
    readonly Stopwatch glide = new Stopwatch(), resize = new Stopwatch();
    RectangleF glideFrom;
    TabButton sizingTab;
    Size finalSize;
    int startWidth;
    bool shrinking;

    bool CanAnimateTabs {
        get { return Visible && !closing && !windowClosePending && !session.Exiting &&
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
        sidebarDuration = Math.Max(90, (open ? 260 : 220) * Math.Sqrt(distance));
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

    // The leading edge moves ahead of the trailing edge, then settles without a bounce.
    internal static RectangleF Slide(RectangleF start, RectangleF end, float t, bool vertical)
    {
        float u = 1 - t, amount = 1 - u*u*u;
        float dx = end.X - start.X, dy = end.Y - start.Y;
        float swell = 4 * t * u * Math.Min(0.12f * Math.Abs(vertical ? dy : dx),
            0.22f * (vertical ? end.Height : end.Width));
        var result = new RectangleF(start.X + dx*amount, start.Y + dy*amount,
            start.Width + (end.Width-start.Width)*amount, start.Height + (end.Height-start.Height)*amount);
        if (vertical) result.Inflate(0, swell/2);
        else result.Inflate(swell/2, 0);
        return result;
    }

    void RenderTabMotion()
    {
        if (!CanAnimateTabs || selected == null || selected.Closed) { StopTabMotion(); return; }
        if (sizingTab != null) {
            float t = Math.Min(1, resize.ElapsedMilliseconds / (shrinking ? 155f : 195f));
            float progress = 1 - (1-t)*(1-t)*(1-t);
            SizeTabFrame(progress);
        }
        if (glide.IsRunning) {
            float t = Math.Min(1, glide.ElapsedMilliseconds / 220f);
            strip.Highlight = Slide(glideFrom, selected.Header.Bounds, t, verticalTabs);
            if (t >= 1) { glide.Reset(); strip.Highlight = RectangleF.Empty; }
        }
        strip.Invalidate(true);
        if (sizingTab == null && !glide.IsRunning) {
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
        if (!tabPulse.Enabled && sizingTab == null && !glide.IsRunning) return;
        tabPulse.Stop();
        glide.Reset();
        strip.Highlight = RectangleF.Empty;
        if (sizingTab != null) SizeTabFrame(1);
        strip.Invalidate(true);
    }
}
