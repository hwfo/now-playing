using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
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
}
