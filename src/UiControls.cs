using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace NowPlaying
{
    // Base for the owner-drawn controls whose paint metrics are authored at 96 DPI and
    // multiplied by the display scale. SimulatedDpi is a test seam that paints the control for
    // a simulated display DPI on any machine; zero (the default) uses DeviceDpi.
    internal abstract class DpiAwareControl : Control
    {
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal int SimulatedDpi { get; set; }

        protected int PaintDpi
        {
            get { return SimulatedDpi > 0 ? SimulatedDpi : DeviceDpi; }
        }

        protected float PaintScale
        {
            get { return Theme.DpiScale(PaintDpi); }
        }
    }

    // Shared behaviour for the card's clickable owner-drawn controls. They are real tab stops
    // with a visible focus ring, a PushButton accessibility role, and Space/Enter activation
    // (the mouse click path is unchanged). Activation runs on key down and is ignored for other
    // keys and for disabled controls.
    internal abstract class CardButton : DpiAwareControl
    {
        protected CardButton()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleDefaultActionDescription = "Press";
            Cursor = Cursors.Hand;
        }

        internal static bool IsActivationKey(Keys keyCode)
        {
            return keyCode == Keys.Space || keyCode == Keys.Enter;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys keyCode = keyData & Keys.KeyCode;
            if (keyCode == Keys.Space || keyCode == Keys.Enter) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && IsActivationKey(e.KeyCode))
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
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

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        // Drawn last so the cue stays visible on top of the hover fill, the accent play/pause
        // circle and the circle-check.
        protected void PaintFocusCue(Graphics g)
        {
            if (!Focused || !Enabled) return;
            float scale = PaintScale;
            var bounds = new RectangleF(0.75f * scale, 0.75f * scale,
                Width - 1.5f * scale, Height - 1.5f * scale);
            Theme.DrawRoundedBorder(g, bounds, 4f * scale, Theme.Text, Math.Max(1.5f, 1.5f * scale));
        }
    }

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

    internal sealed class ProgressLine : Control
    {
        private double _value;

        public ProgressLine()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleName = "Playback progress";
            AccessibleRole = AccessibleRole.ProgressBar;
            AccessibleDescription = "Track playback progress";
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
                if (Math.Abs(next - _value) < 0.0001) return;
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

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ProgressLineAccessibleObject(this);
        }

        private sealed class ProgressLineAccessibleObject : ControlAccessibleObject
        {
            private readonly ProgressLine _owner;

            public ProgressLineAccessibleObject(ProgressLine owner) : base(owner)
            {
                _owner = owner;
            }

            public override string Value
            {
                get { return ((int)Math.Round(_owner.Value * 100)).ToString(CultureInfo.InvariantCulture) + "%"; }
                set { base.Value = value; }
            }
        }
    }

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
                PaintFocusCue(e.Graphics);
                return;
            }

            Color color = !Enabled ? Theme.Faint : (_accent ? Theme.Accent : ForeColor);
            TextRenderer.DrawText(e.Graphics, Text ?? string.Empty, Font, ClientRectangle, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            PaintFocusCue(e.Graphics);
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

    internal sealed class DarkSegmentedControl : DpiAwareControl
    {
        private string[] _options = Array.Empty<string>();
        private int _selectedIndex = -1;
        private int _hoverIndex = -1;

        public DarkSegmentedControl()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint |
                     ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Font = Theme.SmallFont;
            Cursor = Cursors.Hand;
            TabStop = true;
            Size = new Size(300, 30);
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string[] Options
        {
            get { return _options; }
            set
            {
                _options = value ?? Array.Empty<string>();
                if (_selectedIndex >= _options.Length) _selectedIndex = _options.Length - 1;
                Invalidate();
            }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int next = _options.Length == 0
                    ? -1
                    : Math.Max(0, Math.Min(_options.Length - 1, value));
                if (next == _selectedIndex) return;
                _selectedIndex = next;
                Invalidate();
                var handler = SelectedIndexChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public event EventHandler SelectedIndexChanged;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index = IndexAt(e.X);
            if (index != _hoverIndex)
            {
                _hoverIndex = index;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIndex = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                SelectedIndex = IndexAt(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                    return true;
                default:
                    return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up)
            {
                SelectedIndex--;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down)
            {
                SelectedIndex++;
                e.Handled = true;
            }
            base.OnKeyDown(e);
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

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (_options.Length == 0) return;

            float scale = PaintScale;
            var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = Theme.RoundedRect(bounds, 4f * scale))
            {
                using (var brush = new SolidBrush(Color.FromArgb(32, 32, 32)))
                {
                    e.Graphics.FillPath(brush, path);
                }

                var state = e.Graphics.Save();
                e.Graphics.SetClip(path, CombineMode.Intersect);
                float segmentWidth = Width / (float)_options.Length;
                for (int i = 0; i < _options.Length; i++)
                {
                    bool selected = i == _selectedIndex;
                    if (!selected && (!Enabled || i != _hoverIndex)) continue;
                    using (var brush = new SolidBrush(selected
                               ? (Enabled ? Theme.Accent : Theme.AccentDim)
                               : Color.FromArgb(48, 48, 48)))
                    {
                        e.Graphics.FillRectangle(brush, i * segmentWidth, 0, segmentWidth, Height);
                    }
                }
                e.Graphics.Restore(state);

                Theme.DrawRoundedBorder(e.Graphics, bounds, 4f * scale,
                    Focused && Enabled ? Theme.Accent : Theme.Border, 1f);
            }

            float width = Width / (float)_options.Length;
            for (int i = 0; i < _options.Length; i++)
            {
                bool selected = i == _selectedIndex;
                var textBounds = new Rectangle((int)(i * width), 0, (int)width, Height);
                Color textColor = !Enabled
                    ? (selected ? Theme.OnAccent : Theme.Faint)
                    : (selected ? Theme.OnAccent : Theme.Text);
                TextRenderer.DrawText(e.Graphics, _options[i], Font, textBounds,
                    textColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        private int IndexAt(int x)
        {
            if (_options.Length == 0 || Width <= 0 || x < 0 || x > Width) return -1;
            int index = (int)(x / (Width / (float)_options.Length));
            return Math.Max(0, Math.Min(_options.Length - 1, index));
        }
    }

    internal enum TransportAction
    {
        Previous,
        PlayPause,
        Next
    }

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
                PaintFocusCue(e.Graphics);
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
            PaintFocusCue(e.Graphics);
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
