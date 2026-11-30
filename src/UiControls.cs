using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace NowPlaying
{
    internal sealed class TextBlock : Control
    {
        public TextBlock()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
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

    internal sealed class CoverView : Control
    {
        private Image _image;
        private string _imageKey;

        public CoverView()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
        }

        public string ImageKey
        {
            get { return _imageKey; }
        }

        public void SetCover(string key, Image image)
        {
            if (string.Equals(_imageKey, key, StringComparison.Ordinal) && image == null) return;
            if (string.Equals(_imageKey, key, StringComparison.Ordinal) && _image != null)
            {
                if (image != null) image.Dispose();
                return;
            }

            var old = _image;
            _image = image;
            _imageKey = key;
            if (old != null) old.Dispose();
            Invalidate();
        }

        public void ClearCover()
        {
            var old = _image;
            _image = null;
            _imageKey = null;
            if (old != null) old.Dispose();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float radius = Math.Max(6f, Width * 0.055f);
            using (var path = Theme.RoundedRect(bounds, radius))
            {
                using (var brush = new LinearGradientBrush(bounds,
                           Color.FromArgb(48, 48, 48), Color.FromArgb(25, 25, 25), 45f))
                {
                    e.Graphics.FillPath(brush, path);
                }

                if (_image != null)
                {
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(path, CombineMode.Intersect);
                    DrawImageCover(e.Graphics, _image, bounds);
                    e.Graphics.Restore(state);
                }
                else
                {
                    using (var font = new Font("Segoe UI Symbol", Math.Max(22f, Width * 0.24f), FontStyle.Regular, GraphicsUnit.Point))
                    using (var brush = new SolidBrush(Color.FromArgb(150, Theme.Accent)))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        e.Graphics.DrawString("\u266B", font, brush, bounds, format);
                    }
                }

                using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
                {
                    e.Graphics.DrawPath(pen, path);
                }
            }
        }

        private static void DrawImageCover(Graphics g, Image image, RectangleF bounds)
        {
            float scale = Math.Max(bounds.Width / image.Width, bounds.Height / image.Height);
            float width = image.Width * scale;
            float height = image.Height * scale;
            float x = bounds.X + (bounds.Width - width) / 2f;
            float y = bounds.Y + (bounds.Height - height) / 2f;
            g.DrawImage(image, x, y, width, height);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _image != null)
            {
                _image.Dispose();
                _image = null;
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ProgressLine : Control
    {
        private double _value;

        public ProgressLine()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public double Value
        {
            get { return _value; }
            set
            {
                double next = Math.Max(0, Math.Min(1, value));
                if (Math.Abs(next - _value) < 0.001) return;
                _value = next;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Track);
            int width = (int)Math.Round(Width * _value);
            if (width > 0)
            {
                using (var brush = new SolidBrush(Theme.Accent))
                {
                    e.Graphics.FillRectangle(brush, 0, 0, width, Height);
                }
            }
        }
    }

    internal sealed class IconButton : Control
    {
        private bool _hover;

        public IconButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Muted;
            Font = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
            Cursor = Cursors.Hand;
        }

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
            ForeColor = Theme.Muted;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (_hover)
            {
                Theme.FillRounded(e.Graphics, new RectangleF(0, 0, Width, Height),
                    Math.Max(4, Height / 4f), Color.FromArgb(45, 255, 255, 255));
            }

            TextRenderer.DrawText(e.Graphics, Text ?? string.Empty, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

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

            float scale = DeviceDpi / 96f;
            float size = Math.Max(14f, 16f * scale);
            var box = new RectangleF(1f, (Height - size) / 2f, size - 1f, size - 1f);

            Color border = !Enabled
                ? Theme.Faint
                : (_hover || Focused ? Theme.Accent : Color.FromArgb(105, 105, 105));
            Color fill = Checked ? Theme.Accent : Theme.Surface;

            Theme.FillRounded(e.Graphics, box, 3f * scale, fill);
            Theme.DrawRoundedBorder(e.Graphics, box, 3f * scale, border, 1f);

            if (Checked)
            {
                using (var pen = new Pen(Color.FromArgb(8, 35, 18), 1.8f * scale))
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

    internal enum TransportAction
    {
        Previous,
        PlayPause,
        Next
    }

    internal sealed class TransportButton : Control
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
            TabStop = false;
            Cursor = Cursors.Hand;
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

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = Width / 2f;
            float cy = Height / 2f;

            if (Action == TransportAction.PlayPause)
            {
                float radius = Math.Min(Width, Height) / 2f - 1f;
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
                        e.Graphics.FillRectangle(brush, cx - 5.5f, cy - 7f, 4f, 14f);
                        e.Graphics.FillRectangle(brush, cx + 1.5f, cy - 7f, 4f, 14f);
                    }
                    else
                    {
                        var points = new[]
                        {
                            new PointF(cx - 4.5f, cy - 8f),
                            new PointF(cx - 4.5f, cy + 8f),
                            new PointF(cx + 8f, cy)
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
                    e.Graphics.FillEllipse(brush, cx - 14f, cy - 14f, 28f, 28f);
                }
            }

            Color color = !Enabled
                ? Color.FromArgb(70, 255, 255, 255)
                : (_pressed ? Theme.Accent : Theme.Text);

            using (var brush = new SolidBrush(color))
            {
                if (Action == TransportAction.Previous)
                {
                    e.Graphics.FillRectangle(brush, cx - 8f, cy - 7f, 2.5f, 14f);
                    var points = new[]
                    {
                        new PointF(cx + 7f, cy - 7f),
                        new PointF(cx + 7f, cy + 7f),
                        new PointF(cx - 4.5f, cy)
                    };
                    e.Graphics.FillPolygon(brush, points, FillMode.Winding);
                }
                else
                {
                    e.Graphics.FillRectangle(brush, cx + 5.5f, cy - 7f, 2.5f, 14f);
                    var points = new[]
                    {
                        new PointF(cx - 7f, cy - 7f),
                        new PointF(cx - 7f, cy + 7f),
                        new PointF(cx + 4.5f, cy)
                    };
                    e.Graphics.FillPolygon(brush, points, FillMode.Winding);
                }
            }
        }
    }

    internal sealed class PinButton : Control
    {
        private bool _hover;
        private bool _pinned;

        public PinButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
            Size = new Size(18, 18);
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Pinned
        {
            get { return _pinned; }
            set
            {
                if (_pinned == value) return;
                _pinned = value;
                Invalidate();
            }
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

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = Width / 2f;
            float cy = Height / 2f;

            if (_pinned || _hover)
            {
                using (var brush = new SolidBrush(Color.FromArgb(_pinned ? 34 : 24, Theme.Accent)))
                {
                    e.Graphics.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
                }
            }

            Color color = _pinned ? Theme.Accent : (_hover ? Theme.Text : Theme.Muted);
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, 1.6f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;

                // A small vertical pushpin: cap, tapered body, needle.
                e.Graphics.FillRectangle(brush, cx - 4.5f, cy - 6.8f, 9f, 2.6f);
                var body = new[]
                {
                    new PointF(cx - 2.4f, cy - 4.2f),
                    new PointF(cx + 2.4f, cy - 4.2f),
                    new PointF(cx + 1.3f, cy + 1.6f),
                    new PointF(cx - 1.3f, cy + 1.6f)
                };
                e.Graphics.FillPolygon(brush, body, FillMode.Winding);
                e.Graphics.DrawLine(pen, cx, cy + 1.6f, cx, cy + 7f);
            }
        }
    }

    internal sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(28, 28, 28); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(28, 28, 28); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(28, 28, 28); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(28, 28, 28); } }
        public override Color MenuBorder { get { return Color.FromArgb(56, 56, 56); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(56, 56, 56); } }
        public override Color MenuItemSelected { get { return Color.FromArgb(48, 48, 48); } }
        public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(48, 48, 48); } }
        public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(48, 48, 48); } }
        public override Color SeparatorDark { get { return Color.FromArgb(48, 48, 48); } }
        public override Color SeparatorLight { get { return Color.FromArgb(48, 48, 48); } }
        public override Color CheckBackground { get { return Color.FromArgb(28, 28, 28); } }
        public override Color CheckSelectedBackground { get { return Color.FromArgb(48, 48, 48); } }
    }

    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable())
        {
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
            if (bounds.Width <= 4 || bounds.Height <= 4) bounds = new Rectangle(6, 4, 14, 16);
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
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.DrawLines(pen, points);
            }
        }
    }
}
