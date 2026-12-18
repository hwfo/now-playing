using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    internal sealed partial class ProgressLine : Control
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
    }
}
