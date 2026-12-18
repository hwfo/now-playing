using System.Drawing;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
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
}
