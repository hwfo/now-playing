using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using NowPlaying.Properties;

namespace NowPlaying.Presentation.Controls
{
    internal static class Theme
    {
        private static RuntimeOptions.ThemeOptions Options => RuntimeOptions.Defaults.Theme;

        public static readonly Color Background = ColorTranslator.FromHtml(Options.Colors.Background);
        public static readonly Color BackgroundTop = ColorTranslator.FromHtml(Options.Colors.BackgroundTop);
        public static readonly Color Surface = ColorTranslator.FromHtml(Options.Colors.Surface);
        public static readonly Color Border = ColorTranslator.FromHtml(Options.Colors.Border);
        public static readonly Color Text = ColorTranslator.FromHtml(Options.Colors.Text);
        public static readonly Color Muted = ColorTranslator.FromHtml(Options.Colors.Muted);
        // 138,138,138 keeps small informational text (Settings hints, About facts, card
        // status, disabled labels) at or above WCAG AA 4.5:1 on #111111, #1C1C1C and #202020.
        public static readonly Color Faint = ColorTranslator.FromHtml(Options.Colors.Faint);
        // Dark text and glyphs drawn on Accent / AccentDim fills (selected segment, check mark,
        // circle-check). OnAccent on AccentDim is 4.67:1, so a disabled selected segment stays
        // readable instead of pairing a dim text colour with a bright accent fill.
        public static readonly Color OnAccent = ColorTranslator.FromHtml(Options.Colors.OnAccent);
        // The playing status used to pass Color.FromArgb(176, Theme.Accent) to TextRenderer,
        // which ignores the alpha byte. This is that 69% accent pre-blended over the card's
        // dark background, kept opaque and above WCAG AA on the card gradient.
        public static readonly Color StatusPlaying = ColorTranslator.FromHtml(Options.Colors.StatusPlaying);
        // "Rate limited" / "API unavailable" status and reconnect notices.
        public static readonly Color Warning = ColorTranslator.FromHtml(Options.Colors.Warning);
        // Outline/fill for disabled controls that would otherwise use the brighter enabled
        // border or the accent fill, so a disabled state stays distinguishable.
        public static readonly Color DisabledBorder = ColorTranslator.FromHtml(Options.Colors.DisabledBorder);
        public static readonly Color Accent = ColorTranslator.FromHtml(Options.Colors.Accent);
        public static readonly Color AccentDim = ColorTranslator.FromHtml(Options.Colors.AccentDim);
        public static readonly Color Track = ColorTranslator.FromHtml(Options.Colors.Track);

        // Layout and paint metrics are authored at 96 DPI. WinForms scales control bounds from
        // the display DPI; owner-drawn paint has to apply the same factor to its device-pixel
        // constants, and the rounded-corner region has to match the painted radius.
        public const float DesignDpi = 96f;

        public static readonly Font TitleFont = MakeFont(Options.Fonts.TitleFont);
        public static readonly Font ArtistFont = MakeFont(Options.Fonts.ArtistFont);
        public static readonly Font BodyFont = MakeFont(Options.Fonts.BodyFont);
        public static readonly Font SmallFont = MakeFont(Options.Fonts.SmallFont);
        public static readonly Font TinyFont = MakeFont(Options.Fonts.TinyFont);
        public static readonly Font HeadingFont = MakeFont(Options.Fonts.HeadingFont);
        public static readonly Font SectionFont = MakeFont(Options.Fonts.SectionFont);
        // Shared per-control fonts: they live for the process, like the text fonts above, so
        // controls never own (or double-dispose) a Font. IconButton's default and the card's
        // heart/plus glyphs, plus the tray menu's bold "Show now playing" item, use these.
        public static readonly Font IconFont = MakeFont(Options.Fonts.IconFont);
        public static readonly Font SymbolFont = MakeFont(Options.Fonts.SymbolFont);
        public static readonly Font BodyBoldFont = MakeFont(Options.Fonts.BodyBoldFont);

        private static Font MakeFont(RuntimeOptions.FontOptions font)
        {
            try
            {
                return new Font(font.Family, font.Size, font.Style, GraphicsUnit.Point);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Could not create the {Family} font; using the fallback font", font.Family);
                return new Font(Options.FallbackFontFamily, font.Size, font.Style, GraphicsUnit.Point);
            }
        }

        public static float DpiScale(int dpi)
        {
            return dpi <= 0 ? 1f : dpi / DesignDpi;
        }

        public static float Scale(int dpi, float value)
        {
            return value * DpiScale(dpi);
        }

        // Rounds like WinForms' own auto-scaling (midpoint to even) so a scaled control and a
        // scaled paint metric land on the same device pixels.
        public static int ScaleInt(int dpi, float value)
        {
            return (int)Math.Round(value * DpiScale(dpi));
        }

        // A form declares its design DPI and WinForms multiplies by currentDpi / AutoScaleDimensions.
        // A test can lay a form out for a simulated display DPI on any machine by asking for the
        // AutoScaleDimensions that produce targetDpi / DesignDpi; zero keeps the normal design DPI.
        public static SizeF AutoScaleDimensionsFor(int simulatedDpi, SizeF currentAutoScaleDimensions)
        {
            if (simulatedDpi <= 0) return new SizeF(DesignDpi, DesignDpi);
            double currentWidth = currentAutoScaleDimensions.Width > 0 ? currentAutoScaleDimensions.Width : DesignDpi;
            double currentHeight = currentAutoScaleDimensions.Height > 0 ? currentAutoScaleDimensions.Height : DesignDpi;
            return new SizeF(
                (float)(currentWidth * DesignDpi / simulatedDpi),
                (float)(currentHeight * DesignDpi / simulatedDpi));
        }

        public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float diameter = Math.Max(1f, radius * 2f);
            if (radius <= 0.1f)
            {
                path.AddRectangle(bounds);
                path.CloseFigure();
                return path;
            }

            var arc = new RectangleF(bounds.X, bounds.Y, diameter, diameter);
            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRounded(Graphics g, RectangleF bounds, float radius, Color color)
        {
            using (var path = RoundedRect(bounds, radius))
            using (var brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        public static void DrawRoundedBorder(Graphics g, RectangleF bounds, float radius, Color color, float width)
        {
            using (var path = RoundedRect(bounds, radius))
            using (var pen = new Pen(color, width))
            {
                g.DrawPath(pen, path);
            }
        }

        // The "already in your library" sign: a filled green circle with a dark check. The plus
        // button and the playlist menu both use it so the meaning stays the same in both places.
        public static void DrawCircleCheck(Graphics g, RectangleF bounds, Color fill, Color check)
        {
            float diameter = Math.Min(bounds.Width, bounds.Height);
            if (diameter <= 1f) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;

            var circle = new RectangleF(
                bounds.X + (bounds.Width - diameter) / 2f,
                bounds.Y + (bounds.Height - diameter) / 2f,
                diameter, diameter);

            using (var brush = new SolidBrush(fill))
            {
                g.FillEllipse(brush, circle);
            }

            using (var pen = new Pen(check, Math.Max(1.5f, diameter * 0.10f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLines(pen, new[]
                {
                    new PointF(circle.Left + diameter * 0.27f, circle.Top + diameter * 0.52f),
                    new PointF(circle.Left + diameter * 0.44f, circle.Top + diameter * 0.69f),
                    new PointF(circle.Left + diameter * 0.74f, circle.Top + diameter * 0.33f)
                });
            }
        }

        public static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            value = value.Replace("\r", " ").Replace("\n", " ").Trim();
            if (value.Length <= maxLength) return value;
            if (maxLength <= 1) return value.Substring(0, maxLength);
            return value.Substring(0, maxLength - 1).TrimEnd() + "\u2026";
        }

        public static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string decomposed = value.Normalize(System.Text.NormalizationForm.FormD);
            var builder = new System.Text.StringBuilder(decomposed.Length);
            bool space = false;
            foreach (char c in decomposed)
            {
                var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
                if (category == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c))
                {
                    if (space && builder.Length > 0) builder.Append(' ');
                    space = false;
                    builder.Append(char.ToLowerInvariant(c));
                }
                else if (char.IsWhiteSpace(c) || c == '-' || c == '_' || c == '\'' || c == '\u2019')
                {
                    space = true;
                }
            }
            return builder.ToString().Trim();
        }
    }
}
