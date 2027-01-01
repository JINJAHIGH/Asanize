using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class TrayBadge
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    // The caller owns the returned icon. The launcher icon is shared by all windows.
    internal static Icon Create(Icon original, int count, int side)
    {
        if (count <= 0) return (Icon)original.Clone();
        side = Math.Max(16, side);
        string label = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
        using (var bitmap = new Bitmap(side, side)) {
            // .NET Framework can mistake a PNG frame in an ICO for raw DIB
            // pixels. Borrow the HICON that Windows has already decoded.
            using (var mark = Icon.FromHandle(original.Handle))
            using (var source = mark.ToBitmap())
            using (var g = Graphics.FromImage(bitmap)) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                int size = side * 7 / 8;
                g.DrawImage(source, 0, 0, size, size);
                g.ScaleTransform(side / 16f, side / 16f);
                DrawBadge(g, label, side == 16);
            }
            // FromHandle borrows the HICON created by GetHicon.
            IntPtr handle = bitmap.GetHicon();
            try {
                using (var borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
            } finally { DestroyIcon(handle); }
        }
    }

    static void DrawBadge(Graphics g, string label, bool small)
    {
        int width = label.Length == 1 ? 9 : label.Length == 2 ? 11 : 15;
        var box = new RectangleF(16 - width, 7, width, 9);
        box.Inflate(-.4f, -.4f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pill = TabButton.Rounded(box, label.Length == 1 ? 4.1f : 2.7f))
        using (var navy = new SolidBrush(Color.FromArgb(17, 34, 63)))
        using (var edge = new Pen(Color.White, .8f)) {
            g.FillPath(navy, pill);
            g.DrawPath(edge, pill);
        }

        if (small) {
            // At 96 DPI a glyph can be only three pixels wide. Keep every stroke on the grid.
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            int x = 16 - (width + label.Length * 4 - 1) / 2;
            foreach (char c in label) {
                string rows = Glyphs[c == '+' ? 10 : c - '0'];
                for (int i = 0; i < rows.Length; i++)
                    if (rows[i] == '#') g.FillRectangle(Brushes.White, x + i % 4, 9 + i / 4, 1, 1);
                x += 4;
            }
            return;
        }

        using (var text = new GraphicsPath())
        using (var family = new FontFamily("Segoe UI"))
        using (var format = StringFormat.GenericTypographic) {
            text.AddString(label, family, (int)FontStyle.Bold, 32, PointF.Empty, format);
            var bounds = text.GetBounds();
            float sy = 5.5f / bounds.Height, sx = Math.Min(sy, (width - 3.5f) / bounds.Width);
            g.TranslateTransform(16 - width / 2f, 11.5f);
            g.ScaleTransform(sx, sy);
            g.TranslateTransform(-bounds.X - bounds.Width / 2, -bounds.Y - bounds.Height / 2);
            g.FillPath(Brushes.White, text);
        }
    }

    static readonly string[] Glyphs = {
        "### #.# #.# #.# ###", // 0
        ".#. ##. .#. .#. ###", // 1
        "### ..# ### #.. ###", // 2
        "### ..# ### ..# ###", // 3
        "#.# #.# ### ..# ..#", // 4
        "### #.. ### ..# ###", // 5
        "### #.. ### #.# ###", // 6
        "### ..# ..# .#. .#.", // 7
        "### #.# ### #.# ###", // 8
        "### #.# ### ..# ###", // 9
        "... .#. ### .#. ..."  // +
    };
}
