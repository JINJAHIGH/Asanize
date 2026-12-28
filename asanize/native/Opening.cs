using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class BrowserForm
{
    Opening opening;
    void PlayOpening()
    {
        if (opening != null && !opening.IsDisposed) opening.Dispose();
        opening = new Opening { Bounds = ClientRectangle };
        Controls.Add(opening);
        opening.BringToFront();
        opening.Focus();
    }

    sealed class Opening : Control
    {
        const int DurationMs = 5000;
        const int PetalIntervalMs = 265, PetalTravelMs = 1040;
        const int GatherMs = 5 * PetalIntervalMs + PetalTravelMs;
        const int SpinMs = 1300, SpreadMs = DurationMs - GatherMs - SpinMs;
        const int RevealDelayMs = 165;
        double frameMs;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Timer pulse = new Timer { Interval = 15 };

        internal Opening()
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            BackColor = UiTheme.Dark ? Color.Black : Color.White;
            DoubleBuffered = ResizeRedraw = true;
            pulse.Tick += delegate {
                frameMs = clock.Elapsed.TotalMilliseconds;
                if (frameMs >= DurationMs) { Dispose(); return; }
                UpdateReveal();
                if (Parent != null && Parent.Controls.GetChildIndex(this) != 0) BringToFront();
                Invalidate();
            };
            pulse.Start();
        }

        static double Ease(double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return t*t*t*(10+t*(-15+6*t));
        }

        double SpreadTime { get { return frameMs - GatherMs - SpinMs; } }
        float CornerDistance {
            get { return (float)Math.Sqrt((double)Width*Width + (double)Height*Height)/2; }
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            double ms = frameMs;
            float scale = Math.Min(Math.Min(Width, Height)/420f, g.DpiX/96f);
            if (scale <= 0) return;
            g.TranslateTransform(Width/2f, Height/2f);
            g.RotateTransform((float)(360*Ease((ms-GatherMs)/SpinMs)));
            g.ScaleTransform(scale, scale);
            float radius = CornerDistance/scale + 64;
            double t = Math.Max(0, SpreadTime/SpreadMs);
            double spread = t*t*(3-2*t);
            using (var flower = new GraphicsPath())
            using (var red = new SolidBrush(Color.FromArgb(250, 55, 70))) {
                flower.AddBezier(0,-12, -11,-12, -24,-64, 0,-64);
                flower.AddBezier(0,-64, 24,-64, 11,-12, 0,-12);
                for (int i=0; i<6; i++) {
                    var state = g.Save();
                    double remaining = 1-Ease((ms-i*PetalIntervalMs)/PetalTravelMs);
                    g.RotateTransform(i*60);
                    g.TranslateTransform(0, -(float)(remaining+spread)*radius);
                    g.RotateTransform((float)(-35*remaining + 24*spread));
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
}
