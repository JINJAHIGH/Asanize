using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;

// Font Awesome Free 6.7.2, © 2024 Fonticons, Inc. (CC BY 4.0).
// Both the local WebView and the WinForms controls use the same embedded artwork.
internal static class FontIcons
{
    // Original speech bubble shared by the native menus and settings.
    const string CommentPath =
        "M 4 1 L 12 1 C 14.2 1 16 2.8 16 5 L 16 9 C 16 11.2 14.2 13 12 13 L 7 13 " +
        "L 2.5 15.8 L 3 12.9 C 1.2 12.4 0 11 0 9 L 0 5 C 0 2.8 1.8 1 4 1 Z " +
        "M 3.5 4.7 L 3.5 6.1 L 12.5 6.1 L 12.5 4.7 Z M 3.5 8 L 3.5 9.4 L 10 9.4 L 10 8 Z";
    internal static readonly string Json;
    static readonly Dictionary<string, Glyph> Glyphs;

    static FontIcons()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("fontawesome-icons.json"))
        using (var reader = new StreamReader(stream)) Json = reader.ReadToEnd();
        var serializer = new JavaScriptSerializer();
        Glyphs = serializer.Deserialize<Dictionary<string, Glyph>>(Json);
        Glyphs["comment"] = new Glyph { width = 16, height = 16, path = CommentPath };
        Json = serializer.Serialize(Glyphs);
        // Original menu-only symbols, drawn on a 16-unit grid.
        Glyphs["connectivity"] = new Glyph { width = 16, height = 16, path =
            "M 0 5 C 4 1 12 1 16 5 L 14.5 6.5 C 11 3.3 5 3.3 1.5 6.5 Z " +
            "M 3 8 C 6 5.5 10 5.5 13 8 L 11.5 9.5 C 9.5 7.8 6.5 7.8 4.5 9.5 Z " +
            "M 5.8 11.2 C 7 10 9 10 10.2 11.2 L 8 14 Z" };
        Glyphs["restart"] = new Glyph { width = 16, height = 16, path =
            "M 15 1 L 15 7 L 9 7 L 11.3 4.7 C 8.4 1.8 3.2 3.7 3.2 8 " +
            "C 3.2 13.8 11.4 14.6 12.7 9.1 L 14.9 9.6 C 13 17.8 1 16.4 1 8 " +
            "C 1 1.8 8.5 -1.3 12.9 3.1 Z" };
    }

    sealed class Glyph
    {
        public int width { get; set; }
        public int height { get; set; }
        public string path { get; set; }
        GraphicsPath outline;

        // The UI thread only builds a path the first time a native control uses it.
        internal GraphicsPath Outline
        {
            get { return outline ?? (outline = ReadOutline(path)); }
        }
    }

    static PointF ReadPoint(string[] tokens, ref int index)
    {
        return new PointF(Single.Parse(tokens[index++], CultureInfo.InvariantCulture),
                          Single.Parse(tokens[index++], CultureInfo.InvariantCulture));
    }

    // The bundled paths are normalized to absolute M/L/C/Z. Never parse external SVGs.
    static GraphicsPath ReadOutline(string path)
    {
        var result = new GraphicsPath(FillMode.Winding);
        var tokens = path.Split(' ');
        var current = PointF.Empty;
        int i = 0;
        while (i < tokens.Length) {
            switch (tokens[i++]) {
                case "M":
                    result.StartFigure();
                    current = ReadPoint(tokens, ref i);
                    break;
                case "L":
                    var next = ReadPoint(tokens, ref i);
                    result.AddLine(current, next);
                    current = next;
                    break;
                case "C":
                    var control1 = ReadPoint(tokens, ref i);
                    var control2 = ReadPoint(tokens, ref i);
                    var end = ReadPoint(tokens, ref i);
                    result.AddBezier(current, control1, control2, end);
                    current = end;
                    break;
                case "Z":
                    result.CloseFigure();
                    break;
                default:
                    result.Dispose();
                    throw new InvalidDataException("Unexpected icon path command");
            }
        }
        return result;
    }

    internal static void Draw(Graphics g, string key, Rectangle bounds, Color color)
    {
        Glyph icon;
        if (key == null || bounds.Width <= 0 || bounds.Height <= 0 || !Glyphs.TryGetValue(key, out icon)) return;
        float scale = Math.Min((float)bounds.Width / icon.width, (float)bounds.Height / icon.height);
        var state = g.Save();
        try {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TranslateTransform(bounds.X + (bounds.Width - scale * icon.width) / 2,
                                 bounds.Y + (bounds.Height - scale * icon.height) / 2);
            g.ScaleTransform(scale, scale);
            using (var brush = new SolidBrush(color)) g.FillPath(brush, icon.Outline);
        } finally { g.Restore(state); }
    }
}
