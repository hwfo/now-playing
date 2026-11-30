using Xunit;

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
    }
}
