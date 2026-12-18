using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed class TextBlock : Control
    {
        public TextBlock()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Font = Theme.BodyFont;
            MaxLines = 2;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int MaxLines { get; set; }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool SingleLine { get; set; }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ContentAlignment TextAlign { get; set; }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnForeColorChanged(EventArgs e)
        {
            base.OnForeColorChanged(e);
            Invalidate();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            if (SingleLine)
            {
                flags |= TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            }
            else
            {
                flags |= TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis;
                if (MaxLines == 1) flags |= TextFormatFlags.SingleLine;
            }

            if (TextAlign == ContentAlignment.MiddleLeft)
            {
                flags |= TextFormatFlags.VerticalCenter;
            }
            else if (TextAlign == ContentAlignment.MiddleCenter)
            {
                flags |= TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
            }

            TextRenderer.DrawText(e.Graphics, Text ?? string.Empty, Font, ClientRectangle, ForeColor, flags);
        }
    }
}
