using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed class DarkCheckBox : CheckBox
    {
        private bool _hover;

        public DarkCheckBox()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.SmallFont;
            Cursor = Cursors.Hand;
            Size = new Size(240, 24);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            float scale = Theme.DpiScale(DeviceDpi);
            float size = Math.Max(14f, 16f * scale);
            var box = new RectangleF(1f, (Height - size) / 2f, size - 1f, size - 1f);

            Color border = !Enabled
                ? Theme.DisabledBorder
                : (_hover || Focused ? Theme.Accent : Color.FromArgb(105, 105, 105));
            Color fill = Checked ? (Enabled ? Theme.Accent : Theme.AccentDim) : Theme.Surface;

            Theme.FillRounded(e.Graphics, box, 3f * scale, fill);
            Theme.DrawRoundedBorder(e.Graphics, box, 3f * scale, border, 1f);

            if (Checked)
            {
                using (var pen = new Pen(Theme.OnAccent, 1.8f * scale))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    e.Graphics.DrawLines(pen, new[]
                    {
                        new PointF(box.Left + 3.5f * scale, box.Top + 8f * scale),
                        new PointF(box.Left + 6.5f * scale, box.Top + 11f * scale),
                        new PointF(box.Left + 12f * scale, box.Top + 4.5f * scale)
                    });
                }
            }

            int textLeft = (int)Math.Ceiling(size + 6f * scale);
            var textBounds = new Rectangle(textLeft, 0, Math.Max(0, Width - textLeft), Height);
            TextRenderer.DrawText(e.Graphics, Text ?? string.Empty, Font, textBounds,
                Enabled ? ForeColor : Theme.Faint,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
