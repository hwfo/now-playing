using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed class IconButton : CardButton
    {
        private bool _hover;
        private bool _accent;
        private bool _circleCheck;

        public IconButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Muted;
            RestColor = Theme.Muted;
            Font = Theme.IconFont;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Accent
        {
            get { return _accent; }
            set
            {
                if (_accent == value) return;
                _accent = value;
                Invalidate();
            }
        }

        // Replaces the text glyph with the green circle-check sign. Used by the playlist button
        // once the current track is known to be in at least one of the user's playlists.
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool CircleCheck
        {
            get { return _circleCheck; }
            set
            {
                if (_circleCheck == value) return;
                _circleCheck = value;
                Invalidate();
            }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color RestColor { get; set; }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            ForeColor = Theme.Text;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            ForeColor = RestColor;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = PaintScale;
            if (_hover)
            {
                Theme.FillRounded(e.Graphics, new RectangleF(0, 0, Width, Height),
                    Math.Max(4f * scale, Height / 4f), Color.FromArgb(45, 255, 255, 255));
            }

            if (_circleCheck)
            {
                // Match the visual size of the 17 pt heart and plus glyphs. The old 22 px badge
                // made the playlist button look much heavier than the heart next to it.
                float diameter = Math.Max(8f * scale, Math.Min(Width, Height) - 7f * scale);
                var circle = new RectangleF((Width - diameter) / 2f, (Height - diameter) / 2f,
                    diameter, diameter);
                Theme.DrawCircleCheck(e.Graphics, circle,
                    Enabled ? Theme.Accent : Theme.DisabledBorder,
                    Enabled ? Theme.OnAccent : Color.FromArgb(24, 24, 24));
                return;
            }

            Color color = !Enabled ? Theme.Faint : (_accent ? Theme.Accent : ForeColor);
            TextRenderer.DrawText(e.Graphics, Text ?? string.Empty, Font, ClientRectangle, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }
}
