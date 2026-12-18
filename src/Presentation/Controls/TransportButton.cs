using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed class TransportButton : CardButton
    {
        private bool _hover;
        private bool _pressed;

        public TransportButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
            Size = new Size(30, 30);
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public TransportAction Action { get; set; }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsPlaying
        {
            get { return _isPlaying; }
            set
            {
                if (_isPlaying == value) return;
                _isPlaying = value;
                Invalidate();
            }
        }

        private bool _isPlaying;

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _pressed = true;
            Invalidate();
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = PaintScale;
            float cx = Width / 2f;
            float cy = Height / 2f;

            if (Action == TransportAction.PlayPause)
            {
                float radius = Math.Min(Width, Height) / 2f - scale;
                Color fill;
                if (!Enabled)
                {
                    fill = Color.FromArgb(42, 42, 42);
                }
                else
                {
                    fill = _pressed ? Theme.AccentDim : (_hover ? Color.FromArgb(42, 235, 112) : Theme.Accent);
                }

                using (var brush = new SolidBrush(fill))
                {
                    e.Graphics.FillEllipse(brush, cx - radius, cy - radius, radius * 2f, radius * 2f);
                }

                Color iconColor = Enabled ? Color.FromArgb(8, 30, 16) : Color.FromArgb(100, 255, 255, 255);
                using (var brush = new SolidBrush(iconColor))
                {
                    if (IsPlaying)
                    {
                        e.Graphics.FillRectangle(brush, cx - 5.5f * scale, cy - 7f * scale, 4f * scale, 14f * scale);
                        e.Graphics.FillRectangle(brush, cx + 1.5f * scale, cy - 7f * scale, 4f * scale, 14f * scale);
                    }
                    else
                    {
                        var points = new[]
                        {
                            new PointF(cx - 4.5f * scale, cy - 8f * scale),
                            new PointF(cx - 4.5f * scale, cy + 8f * scale),
                            new PointF(cx + 8f * scale, cy)
                        };
                        e.Graphics.FillPolygon(brush, points, FillMode.Winding);
                    }
                }
                return;
            }

            if (_hover && Enabled)
            {
                using (var brush = new SolidBrush(Color.FromArgb(32, 255, 255, 255)))
                {
                    e.Graphics.FillEllipse(brush, cx - 14f * scale, cy - 14f * scale, 28f * scale, 28f * scale);
                }
            }

            Color color = !Enabled
                ? Color.FromArgb(70, 255, 255, 255)
                : (_pressed ? Theme.Accent : Theme.Text);

            using (var brush = new SolidBrush(color))
            {
                if (Action == TransportAction.Previous)
                {
                    e.Graphics.FillRectangle(brush, cx - 8f * scale, cy - 7f * scale, 2.5f * scale, 14f * scale);
                    var points = new[]
                    {
                        new PointF(cx + 7f * scale, cy - 7f * scale),
                        new PointF(cx + 7f * scale, cy + 7f * scale),
                        new PointF(cx - 4.5f * scale, cy)
                    };
                    e.Graphics.FillPolygon(brush, points, FillMode.Winding);
                }
                else
                {
                    e.Graphics.FillRectangle(brush, cx + 5.5f * scale, cy - 7f * scale, 2.5f * scale, 14f * scale);
                    var points = new[]
                    {
                        new PointF(cx - 7f * scale, cy - 7f * scale),
                        new PointF(cx - 7f * scale, cy + 7f * scale),
                        new PointF(cx + 4.5f * scale, cy)
                    };
                    e.Graphics.FillPolygon(brush, points, FillMode.Winding);
                }
            }
        }
    }
}
