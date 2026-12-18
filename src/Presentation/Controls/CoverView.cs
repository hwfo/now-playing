using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed class CoverView : Control
    {
        private Image _image;
        private string _imageKey;
        private Font _fallbackFont;
        private float _fallbackFontSize = -1f;

        public CoverView()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "Album cover";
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
            if (_image == null && _imageKey == null) return;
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
                    float fontSize = Math.Max(22f, Width * 0.24f);
                    if (_fallbackFont == null || Math.Abs(_fallbackFontSize - fontSize) > 0.01f)
                    {
                        if (_fallbackFont != null) _fallbackFont.Dispose();
                        _fallbackFont = new Font("Segoe UI Symbol", fontSize, FontStyle.Regular, GraphicsUnit.Point);
                        _fallbackFontSize = fontSize;
                    }
                    using (var brush = new SolidBrush(Color.FromArgb(150, Theme.Accent)))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        e.Graphics.DrawString("\u266B", _fallbackFont, brush, bounds, format);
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
            if (disposing)
            {
                if (_image != null)
                {
                    _image.Dispose();
                    _image = null;
                }
                if (_fallbackFont != null)
                {
                    _fallbackFont.Dispose();
                    _fallbackFont = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}
