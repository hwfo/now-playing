using System.ComponentModel;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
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
}
