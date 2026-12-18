using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly bool _circleChecks;

        public DarkMenuRenderer(bool circleChecks = false) : base(new DarkColorTable())
        {
            _circleChecks = circleChecks;
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Faint;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var bounds = e.ImageRectangle;
            if (bounds.Width <= 4 || bounds.Height <= 4) bounds = new Rectangle(4, 4, 16, 16);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            // The playlist menu uses the same circle-check as the card's plus button.
            if (_circleChecks)
            {
                float diameter = Math.Max(10f, Math.Min(bounds.Width, bounds.Height));
                var circle = new RectangleF(
                    bounds.Left + (bounds.Width - diameter) / 2f,
                    bounds.Top + (bounds.Height - diameter) / 2f,
                    diameter, diameter);
                Theme.DrawCircleCheck(e.Graphics, circle, Theme.Accent,
                    Color.FromArgb(8, 35, 18));
                return;
            }

            using (var pen = new Pen(Theme.Accent, 2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                var points = new[]
                {
                    new PointF(bounds.Left + 2, bounds.Top + bounds.Height / 2f),
                    new PointF(bounds.Left + bounds.Width / 2f - 1, bounds.Bottom - 4),
                    new PointF(bounds.Right - 2, bounds.Top + 4)
                };
                e.Graphics.DrawLines(pen, points);
            }
        }
    }
}
