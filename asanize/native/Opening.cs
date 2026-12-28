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
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Timer pulse = new Timer { Interval = 15 };

        internal Opening()
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            BackColor = UiTheme.Dark ? Color.Black : Color.White;
            DoubleBuffered = ResizeRedraw = true;
            pulse.Tick += delegate {
                if (clock.ElapsedMilliseconds >= 3000) { Dispose(); return; }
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            double ms = clock.Elapsed.TotalMilliseconds;
            float scale = Math.Min(Math.Min(Width, Height)/420f, g.DpiX/96f);
            if (scale <= 0) return;
            g.TranslateTransform(Width/2f, Height/2f);
            g.RotateTransform((float)(360*Ease((ms-1880)/1030)));
            g.ScaleTransform(scale, scale);
            float radius = (float)Math.Sqrt((double)Width*Width+(double)Height*Height)/(2*scale)+64;
            using (var flower = new GraphicsPath())
            using (var red = new SolidBrush(Color.FromArgb(250, 55, 70))) {
                flower.AddBezier(0,-12, -11,-12, -24,-64, 0,-64);
                flower.AddBezier(0,-64, 24,-64, 11,-12, 0,-12);
                for (int i=0; i<6; i++) {
                    var state = g.Save();
                    double remaining = 1-Ease((ms-i*218)/790);
                    g.RotateTransform(i*60);
                    g.TranslateTransform(0, -(float)remaining*radius);
                    g.RotateTransform((float)(-35*remaining));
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
