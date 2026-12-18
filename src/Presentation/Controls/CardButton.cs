using System;
using System.Windows.Forms;

namespace NowPlaying.Presentation.Controls
{
    // Shared behaviour for the card's clickable owner-drawn controls. The card is mouse-only:
    // these controls are not selectable, are not tab stops, and have no keyboard activation or
    // focus ring. Their mouse click path is unchanged; the PushButton accessibility role and
    // names remain for screen readers.
    internal abstract class CardButton : DpiAwareControl
    {
        protected CardButton()
        {
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleDefaultActionDescription = "Press";
            Cursor = Cursors.Hand;
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }
    }
}
