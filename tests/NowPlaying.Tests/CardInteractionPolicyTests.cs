using System.Collections.Generic;
using System.Drawing;
using Xunit;
using NowPlaying.Presentation.Forms;
using NowPlaying.Presentation.Tray;

namespace NowPlaying.Tests
{
    // Pure decisions behind the card's tray, pin, display and modal-dialog behaviour. The form
    // and tray context only translate these decisions into Show/Hide/Activate calls, so every
    // combination can be covered without a real tray icon, a shown window or an interactive
    // desktop.
    public sealed class CardInteractionPolicyTests
    {
        private static readonly Rectangle PrimaryScreen = new Rectangle(0, 0, 1920, 1080);

        // All 64 combinations of button, double-click, visibility, pin, just-hidden and
        // suppress-hide.
        public static IEnumerable<object[]> TrayClickCases()
        {
            foreach (bool left in new[] { false, true })
            foreach (bool doubleClick in new[] { false, true })
            foreach (bool visible in new[] { false, true })
            foreach (bool pinned in new[] { false, true })
            foreach (bool justHidden in new[] { false, true })
            foreach (bool suppressHide in new[] { false, true })
            {
                TrayClickAction expected;
                if (!left) expected = TrayClickAction.None;
                else if (doubleClick) expected = visible && !suppressHide ? TrayClickAction.ActivateCard : TrayClickAction.None;
                else if (visible) expected = TrayClickAction.HideCard;
                else if (justHidden || suppressHide) expected = TrayClickAction.None;
                else expected = TrayClickAction.ShowCard;
                yield return new object[] { left, doubleClick, visible, pinned, justHidden, suppressHide, (int)expected };
            }
        }

        [Theory]
        [MemberData(nameof(TrayClickCases))]
        public void DecideTrayClick_CoversEveryCombination(bool isLeftButton, bool isDoubleClick,
            bool cardVisible, bool pinned, bool justHiddenByDeactivation, bool suppressHide,
            int expected)
        {
            Assert.Equal((TrayClickAction)expected, TrayAppContext.DecideTrayClick(isLeftButton, isDoubleClick,
                cardVisible, pinned, justHiddenByDeactivation, suppressHide));
        }

        [Fact]
        public void ShouldAutoHide_OnlyAllowsAnUnpinnedVisibleInactiveCard()
        {
            for (int mask = 0; mask < 32; mask++)
            {
                bool pinned = (mask & 1) != 0;
                bool visible = (mask & 2) != 0;
                bool active = (mask & 4) != 0;
                bool suppressHide = (mask & 8) != 0;
                bool menuOpen = (mask & 16) != 0;
                bool expected = visible && !pinned && !active && !suppressHide && !menuOpen;

                Assert.True(expected == NowPlayingForm.ShouldAutoHide(pinned, visible, active, suppressHide, menuOpen),
                    "pinned=" + pinned + " visible=" + visible + " active=" + active +
                    " suppressHide=" + suppressHide + " menuOpen=" + menuOpen);
            }
        }

        [Fact]
        public void ShouldHideOnUnpin_OnlyHidesWhenAPinnedVisibleInactiveCardLosesItsPin()
        {
            for (int mask = 0; mask < 64; mask++)
            {
                bool wasPinned = (mask & 1) != 0;
                bool nowPinned = (mask & 2) != 0;
                bool visible = (mask & 4) != 0;
                bool active = (mask & 8) != 0;
                bool suppressHide = (mask & 16) != 0;
                bool menuOpen = (mask & 32) != 0;
                bool expected = wasPinned && !nowPinned && visible && !active && !suppressHide && !menuOpen;

                Assert.True(expected == NowPlayingForm.ShouldHideOnUnpin(wasPinned, nowPinned, visible, active,
                        suppressHide, menuOpen),
                    "wasPinned=" + wasPinned + " nowPinned=" + nowPinned + " visible=" + visible +
                    " active=" + active + " suppressHide=" + suppressHide + " menuOpen=" + menuOpen);
            }
        }

        [Fact]
        public void DisplayChange_KeepsAUserChosenPositionThatIsStillMostlyOnScreen()
        {
            Assert.False(NowPlayingForm.ShouldRepositionForDisplayChange(true,
                new Rectangle(100, 100, 408, 164), PrimaryScreen));
            // Exactly half visible still counts as mostly on screen.
            Assert.False(NowPlayingForm.ShouldRepositionForDisplayChange(true,
                new Rectangle(PrimaryScreen.Right - 204, 100, 408, 164), PrimaryScreen));
        }

        [Fact]
        public void DisplayChange_BringsBackAVisibleCardThatIsOffScreen()
        {
            Assert.True(NowPlayingForm.ShouldRepositionForDisplayChange(true,
                new Rectangle(50000, 50000, 408, 164), PrimaryScreen));
            Assert.True(NowPlayingForm.ShouldRepositionForDisplayChange(true,
                new Rectangle(PrimaryScreen.Right - 100, 100, 408, 164), PrimaryScreen));
        }

        [Fact]
        public void DisplayChange_HandlesAMultiMonitorVirtualScreen()
        {
            var virtualScreen = new Rectangle(-1920, 0, 3840, 1080);

            Assert.False(NowPlayingForm.ShouldRepositionForDisplayChange(true,
                new Rectangle(-1800, 100, 408, 164), virtualScreen));
            Assert.True(NowPlayingForm.ShouldRepositionForDisplayChange(true,
                new Rectangle(-2500, 100, 408, 164), virtualScreen));
        }

        [Fact]
        public void DisplayChange_PositionsAHiddenCardAsBefore()
        {
            // Hidden cards are always positioned near the tray, even when their old bounds are
            // still on screen; showing the card later re-validates any saved user position.
            Assert.True(NowPlayingForm.ShouldRepositionForDisplayChange(false,
                new Rectangle(100, 100, 408, 164), PrimaryScreen));
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void MayShowOrActivate_IsGatedBySuppressHide(bool suppressHide, bool expected)
        {
            Assert.Equal(expected, NowPlayingForm.MayShowOrActivate(suppressHide));
        }
    }
}
