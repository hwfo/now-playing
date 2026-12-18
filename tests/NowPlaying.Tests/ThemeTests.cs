using System.Drawing;
using System.Globalization;
using Xunit;
using NowPlaying.Presentation.Controls;

namespace NowPlaying.Tests
{
    public sealed class ThemeTests
    {
        [Theory]
        [InlineData("A$AP Rocky", "aap rocky")]
        [InlineData("Praise The Lord (Da Shine)", "praise the lord da shine")]
        [InlineData("  Multiple   spaces  ", "multiple spaces")]
        [InlineData("Beyoncé", "beyonce")]
        [InlineData("Motörhead", "motorhead")]
        [InlineData("AC/DC", "acdc")]
        [InlineData("Don't Stop Me Now", "don t stop me now")]
        [InlineData("Don\u2019t Stop Me Now", "don t stop me now")]
        [InlineData("Twenty-One Pilots", "twenty one pilots")]
        [InlineData("Track_01", "track 01")]
        [InlineData("", "")]
        [InlineData("   ", "")]
        [InlineData(null, "")]
        public void Normalize_LowercasesAndRemovesPunctuation(string input, string expected)
        {
            Assert.Equal(expected, Theme.Normalize(input));
        }

        [Theory]
        [InlineData("abcdefghij", 6, "abcde\u2026")]
        [InlineData("abcdef", 6, "abcdef")]
        [InlineData("abc", 3, "abc")]
        [InlineData("abc", 1, "a")]
        [InlineData("abc", 0, "")]
        [InlineData("abc\r\ndef", 20, "abc  def")]
        [InlineData("   padded   ", 20, "padded")]
        [InlineData("", 5, "")]
        [InlineData(null, 5, "")]
        public void Truncate_RespectsLimitAndNormalizesWhitespace(string input, int maxLength, string expected)
        {
            Assert.Equal(expected, Theme.Truncate(input, maxLength));
        }

        [Fact]
        public void Truncate_TrimsTrailingSpaceBeforeAddingEllipsis()
        {
            Assert.Equal("ab\u2026", Theme.Truncate("ab cdef", 4));
        }

        [Fact]
        public void RoundedRect_ReturnsRectangleWhenRadiusIsZero()
        {
            using (var path = Theme.RoundedRect(new System.Drawing.RectangleF(0, 0, 10, 10), 0))
            {
                Assert.True(path.GetBounds().Width >= 9.9f);
                Assert.True(path.GetBounds().Height >= 9.9f);
            }
        }

        [Fact]
        public void RoundedRect_ReturnsFourArcFigureForPositiveRadius()
        {
            using (var path = Theme.RoundedRect(new System.Drawing.RectangleF(0, 0, 20, 20), 4))
            {
                Assert.True(path.PointCount > 4);
                Assert.Equal(0f, path.GetBounds().X, 1);
                Assert.Equal(0f, path.GetBounds().Y, 1);
            }
        }

        [Theory]
        [InlineData(0, 1f)]
        [InlineData(-96, 1f)]
        [InlineData(96, 1f)]
        [InlineData(120, 1.25f)]
        [InlineData(144, 1.5f)]
        [InlineData(192, 2f)]
        public void DpiScale_IsRelativeToThe96DpiDesign(int dpi, float expected)
        {
            Assert.Equal(expected, Theme.DpiScale(dpi), 6);
        }

        [Theory]
        [InlineData(96, 3f, 3f)]
        [InlineData(120, 3f, 3.75f)]
        [InlineData(144, 3f, 4.5f)]
        [InlineData(192, 3f, 6f)]
        [InlineData(192, 15f, 30f)]
        [InlineData(192, 7f, 14f)]
        [InlineData(192, 14f, 28f)]
        public void Scale_MultipliesPaintMetricsByTheDisplayScale(int dpi, float value, float expected)
        {
            Assert.Equal(expected, Theme.Scale(dpi, value), 4);
        }

        [Theory]
        [InlineData(96, 3f, 3)]
        [InlineData(120, 3f, 4)]
        [InlineData(144, 3f, 4)]
        [InlineData(192, 3f, 6)]
        [InlineData(192, 7f, 14)]
        [InlineData(192, 8f, 16)]
        public void ScaleInt_RoundsLikeWinFormsAutoScaling(int dpi, float value, int expected)
        {
            Assert.Equal(expected, Theme.ScaleInt(dpi, value));
        }

        [Theory]
        [InlineData(0, 96f, 96f)]
        [InlineData(0, 144f, 96f)]
        [InlineData(96, 96f, 96f)]
        [InlineData(144, 96f, 64f)]
        [InlineData(144, 144f, 96f)]
        [InlineData(192, 96f, 48f)]
        [InlineData(192, 120f, 60f)]
        [InlineData(120, 96f, 76.8f)]
        public void AutoScaleDimensionsFor_ProducesTheRequestedScaleOnAnyHostDpi(
            int simulatedDpi, float currentDpi, float expected)
        {
            SizeF dimensions = Theme.AutoScaleDimensionsFor(simulatedDpi, new SizeF(currentDpi, currentDpi));

            Assert.Equal(expected, dimensions.Width, 3);
            Assert.Equal(expected, dimensions.Height, 3);
        }

        [Fact]
        public void Faint_MeetsWcagAaOnEveryInformationalBackground()
        {
            // Faint is used for Settings hints, About facts, the card's paused/not-detected
            // status, disabled labels, palette menus and the segmented control background.
            AssertAa(Theme.Faint, Theme.Background);
            AssertAa(Theme.Faint, Theme.BackgroundTop);
            AssertAa(Theme.Faint, Color.FromArgb(32, 32, 32));
        }

        [Fact]
        public void InformationalColors_MeetWcagAa()
        {
            AssertAa(Theme.Muted, Theme.Background);
            AssertAa(Theme.Muted, Theme.BackgroundTop);
            AssertAa(Theme.Text, Theme.Background);
            AssertAa(Theme.Text, Theme.BackgroundTop);
            AssertAa(Theme.Accent, Theme.Background);
            AssertAa(Theme.Accent, Theme.BackgroundTop);
            AssertAa(Theme.StatusPlaying, Theme.Background);
            AssertAa(Theme.StatusPlaying, Theme.BackgroundTop);
            AssertAa(Theme.Warning, Theme.Background);
            AssertAa(Theme.Warning, Theme.BackgroundTop);
        }

        [Fact]
        public void AccentText_MeetsWcagAaOnEnabledAndDisabledAccentFills()
        {
            AssertAa(Theme.OnAccent, Theme.Accent);
            AssertAa(Theme.OnAccent, Theme.AccentDim);
        }

        [Fact]
        public void StatusPlaying_IsOpaqueAndDistinctFromAccentAndWarning()
        {
            Assert.Equal(255, Theme.StatusPlaying.A);
            Assert.Equal(255, Theme.Warning.A);
            Assert.NotEqual(Theme.Accent, Theme.StatusPlaying);
            Assert.NotEqual(Theme.Faint, Theme.StatusPlaying);
            Assert.NotEqual(Theme.Warning, Theme.StatusPlaying);
        }

        private static void AssertAa(Color foreground, Color background)
        {
            double ratio = WcagContrast.Ratio(foreground, background);
            Assert.True(ratio >= 4.5,
                "contrast " + ratio.ToString("0.00", CultureInfo.InvariantCulture) + ":1 between " +
                foreground + " and " + background + " is below WCAG AA 4.5:1");
        }
    }
}
