using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Compiled into both the launcher and the browser.
internal sealed class OpeningAnimation : Control
{
    // The launcher and host share an AppDomain, but each compiles this control.
    internal const string LocationKey = "Asanize.OpeningLocation";
    internal const string WindowKey = "Asanize.OpeningWindow";
    internal const string BrowserShownKey = "Asanize.BrowserShown";
    internal Point? DraggedLocation { get; private set; }
    Size? dragOffset;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    internal static void SetBorder(IntPtr handle, bool visible)
    {
        // Older versions of Windows ignore this Windows 11 attribute.
        const int DWMWA_BORDER_COLOR = 34, DWMWA_COLOR_NONE = -2, DWMWA_COLOR_DEFAULT = -1;
        int color = visible ? DWMWA_COLOR_DEFAULT : DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref color, sizeof(int));
    }

    const int PetalIntervalMs = 160, PetalTravelMs = 620;
    const int GatherMs = 5 * PetalIntervalMs + PetalTravelMs;
    const int SpinMs = 1500, HoldMs = 140, FallMs = 1800;
    const int RevealDelayMs = 140, SpreadMs = 1100;
    const int TurnEndMs = GatherMs + SpinMs, FallStartMs = TurnEndMs + HoldMs;
    const int CycleMs = FallStartMs + FallMs;
    readonly Stopwatch clock = new Stopwatch();
    readonly Timer pulse = new Timer { Interval = 15 };
    readonly bool loop;
    TaskCompletionSource<bool> finalPose;
    readonly Random random = new Random();
    readonly PetalFlight[] flights = new PetalFlight[6];
    int cycle = -1;
    double frameMs, startAt, spreadAt;

    internal OpeningAnimation(bool dark, bool loop)
    {
        this.loop = loop;
        spreadAt = loop ? double.PositiveInfinity : FallStartMs;
        if (loop) Dock = DockStyle.Fill;
        else Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        BackColor = dark ? Color.Black : Color.White;
        DoubleBuffered = ResizeRedraw = true;
        pulse.Tick += delegate {
            // Creating the window and showing the browser can take time.
            // Count only the animation, starting on its first visible tick.
            if (!clock.IsRunning) {
                if (!IsHandleCreated || !Visible) return;
                clock.Start();
            }
            Advance(clock.Elapsed.TotalMilliseconds);
        };
        pulse.Start();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var form = FindForm();
        if (e.Button != MouseButtons.Left || form == null || form.WindowState != FormWindowState.Normal) return;
        var point = PointToScreen(e.Location);
        dragOffset = new Size(point.X - form.Left, point.Y - form.Top);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragOffset.HasValue || !Capture) return;
        var form = FindForm();
        if (form == null || form.WindowState != FormWindowState.Normal) return;
        var position = PointToScreen(e.Location) - dragOffset.Value;
        // A drag from the middle can otherwise leave the entire title bar
        // off screen once the animation disappears. Allow spanning monitors.
        int row = 40 * DeviceDpi / 96;
        var area = Screen.FromPoint(new Point(position.X + form.Width/2, position.Y + row/2)).WorkingArea;
        int visible = Math.Min(form.Width/2, 5 * row);
        position.X = Math.Max(area.Left + visible - form.Width, Math.Min(position.X, area.Right - visible));
        position.Y = Math.Max(area.Top, Math.Min(position.Y, area.Bottom - row));
        form.Location = position;
        DraggedLocation = form.Location;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) dragOffset = null;
        base.OnMouseUp(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) dragOffset = null;
        base.OnMouseCaptureChanged(e);
    }

    void Advance(double elapsedMs)
    {
        double next = startAt + elapsedMs;
        // Even if the UI thread missed the entire pause, show the completed
        // turn once before handing off to the browser.
        if (loop && next >= spreadAt && frameMs < spreadAt - HoldMs)
            next = spreadAt - HoldMs;
        double end = spreadAt + (loop ? 0 : SpreadMs);
        // Never tear down the window under a held pointer. Keep the last
        // pose until release, even if the browser has already signalled ready.
        if (next >= end) {
            if (!dragOffset.HasValue || !Capture) {
                if (!loop) { Dispose(); return; }
                // Keep the final flower painted until the browser takes its place.
                pulse.Stop();
                finalPose.TrySetResult(true);
                return;
            }
            if (frameMs == end) return;
            next = end;
        }
        frameMs = next;
        if (loop && cycle != (int)(frameMs / CycleMs)) {
            cycle = (int)(frameMs / CycleMs);
            for (int i = 0; i < flights.Length; i++) flights[i] = new PetalFlight(random, i);
        }
        if (!loop) UpdateReveal();
        if (Parent != null && Parent.Controls.GetChildIndex(this) != 0) BringToFront();
        Invalidate();
    }

    internal Task Finish()
    {
        if (!loop) throw new InvalidOperationException();
        if (finalPose != null) return finalPose.Task;
        finalPose = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Use the current frame so a ready signal during the pause can still
        // take this turn. Once a fall starts, wait for the next complete turn.
        spreadAt = frameMs - CycleTime + FallStartMs;
        if (CycleTime > FallStartMs) spreadAt += CycleMs;
        return finalPose.Task;
    }

    // Resume the launcher's final pose on the actual browser's surface.
    internal void StartSpread()
    {
        if (loop) throw new InvalidOperationException();
        startAt = spreadAt;
        clock.Reset();
        Advance(0);
    }

    static double Ease(double t)
    {
        t = Math.Max(0, Math.Min(1, t));
        return t*t*t*(10+t*(-15+6*t));
    }

    double CycleTime { get { return loop ? frameMs % CycleMs : frameMs; } }
    double SpreadTime { get { return Math.Max(0, frameMs - spreadAt); } }
    float CornerDistance {
        get { return (float)Math.Sqrt((double)Width*Width + (double)Height*Height)/2; }
    }

    float Rotation()
    {
        int direction = loop && cycle % 2 == 1 ? -1 : 1;
        return (float)(direction * 360 * Ease((CycleTime - GatherMs) / SpinMs));
    }

    void UpdateReveal()
    {
        if (SpreadTime <= RevealDelayMs || Width == 0 || Height == 0) return;
        // Cut through the control itself so the live WebView shows through.
        double t = (SpreadTime - RevealDelayMs) / (SpreadMs - RevealDelayMs);
        float radius = (CornerDistance + 1) * (float)(t*t*(3-2*t));
        if (radius < 1) return;
        using (var circle = new GraphicsPath()) {
            circle.AddEllipse(Width/2f-radius, Height/2f-radius, radius*2, radius*2);
            var cover = new Region(ClientRectangle);
            cover.Exclude(circle);
            Region = cover;
        }
    }

    // Randomize once per cycle, never per frame. Each petal leaves its original
    // location, flutters around its center, and clears the bottom before the cut.
    struct PetalFlight
    {
        readonly double delay, drift, lift, tumble, flutter, sway;

        internal PetalFlight(Random random, int index)
        {
            delay = random.Next(270);
            drift = .22 * Math.Sin(index * Math.PI / 3) + .48 * (random.NextDouble() - .5);
            lift = .28 + .48 * random.NextDouble();
            tumble = random.Next(190, 520) * (random.Next(2) == 0 ? -1 : 1);
            flutter = random.Next(8, 16);
            sway = random.Next(12, 35) * (random.Next(2) == 0 ? -1 : 1);
        }

        internal void Transform(Graphics g, int index, double elapsed, double height)
        {
            double t = Math.Max(0, elapsed - delay) / (FallMs - delay);
            double x = drift * height * t + sway * Math.Sin(flutter * t);
            double y = (height / 2 + 120) * t*t - lift * height * t * (1-t);
            g.TranslateTransform((float)x, (float)y);
            g.RotateTransform(index * 60);
            g.TranslateTransform(0, -38);
            g.RotateTransform((float)(tumble * t));
            g.ScaleTransform((float)(.12 + .88 * Math.Abs(Math.Cos(flutter * t))), 1);
            g.TranslateTransform(0, 38);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double ms = CycleTime;
        bool falling = loop && CycleTime >= FallStartMs;
        float scale = Math.Min(Math.Min(Width, Height)/420f, g.DpiX/96f);
        if (scale <= 0) return;
        g.TranslateTransform(Width/2f, Height/2f);
        g.RotateTransform(Rotation());
        g.ScaleTransform(scale, scale);
        float radius = CornerDistance/scale + 64;
        double t = SpreadTime / SpreadMs;
        double spread = t*t*(3-2*t);
        using (var flower = new GraphicsPath())
        using (var red = new SolidBrush(Color.FromArgb(250, 55, 70))) {
            flower.AddBezier(0,-12, -11,-12, -24,-64, 0,-64);
            flower.AddBezier(0,-64, 24,-64, 11,-12, 0,-12);
            for (int i=0; i<6; i++) {
                var state = g.Save();
                if (falling) {
                    flights[i].Transform(g, i, CycleTime - FallStartMs, Height / scale);
                } else {
                    double remaining = 1-Ease((ms-i*PetalIntervalMs)/PetalTravelMs);
                    g.RotateTransform(i*60);
                    g.TranslateTransform(0, -(float)(remaining+spread)*radius);
                    g.RotateTransform((float)(-35*remaining + 24*spread));
                }
                g.FillPath(red, flower);
                g.Restore(state);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) pulse.Dispose();
        base.Dispose(disposing);
    }
}
