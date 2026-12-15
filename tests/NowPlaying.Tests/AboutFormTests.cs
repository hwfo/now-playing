using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class AboutFormTests
    {
        [Theory]
        [InlineData("1.1.1-alpha.0.5+3683cd848e95ae90553732cf93944c7148902ca1", "1.1.1-alpha.0.5")]
        [InlineData("1.0.0", "1.0.0")]
        [InlineData("v1.2.0", "1.2.0")]
        [InlineData("  2.0.0-beta.1  ", "2.0.0-beta.1")]
        [InlineData("", "")]
        [InlineData("   ", "")]
        [InlineData(null, "")]
        public void FormatVersion_StripsBuildMetadataAndTagPrefix(string input, string expected)
        {
            Assert.Equal(expected, AboutForm.FormatVersion(input));
        }

        [Theory]
        [InlineData("1.1.1", "Version 1.1.1")]
        [InlineData("1.1.1-alpha.0.5+3683cd8", "Version 1.1.1-alpha.0.5")]
        [InlineData(null, "Version unknown")]
        public void VersionLine_ReadsNaturally(string input, string expected)
        {
            Assert.Equal(expected, AboutForm.VersionLine(input));
        }

        [Fact]
        public void AboutForm_ShowsTheProductVersion()
        {
            using (var form = new AboutForm())
            {
                string expected = AboutForm.VersionLine(Application.ProductVersion);

                Assert.Contains(form.Controls.OfType<Label>(),
                    label => label.Text == expected);
            }
        }

        [Fact]
        public void AboutForm_ListsTheProjectLinksInOrder()
        {
            using (var form = new AboutForm())
            {
                LinkLabel[] links = form.Controls.OfType<LinkLabel>().ToArray();

                Assert.Equal(AboutForm.LinkUrls.Length, links.Length);
                Assert.Equal(AboutForm.LinkUrls, links.Select(link => (string)link.Tag).ToArray());
                Assert.All(links, link => Assert.StartsWith("https://", (string)link.Tag));
                Assert.Equal("https://github.com/hwfo/now-playing", (string)links[0].Tag);
            }
        }

        [Fact]
        public void AboutForm_KeepsItsLayoutAt96Dpi()
        {
            using (var form = new AboutForm(96))
            {
                Assert.Equal(new Size(480, 422), form.ClientSize);
                Assert.Equal(new Rectangle(24, 24, 64, 64),
                    form.Controls.OfType<PictureBox>().Single().Bounds);

                Button close = form.Controls.OfType<Button>().Single();
                Assert.Equal(new Rectangle(354, 374, 102, 34), close.Bounds);
                Assert.Equal(24, form.ClientSize.Width - close.Right);
                Assert.Equal(14, form.ClientSize.Height - close.Bottom);
            }
        }

        [Theory]
        [InlineData(120)]
        [InlineData(144)]
        [InlineData(192)]
        public void AboutForm_ChildControlsScaleWithTheForm(int simulatedDpi)
        {
            using (var baseline = new AboutForm(96))
            using (var scaled = new AboutForm(simulatedDpi))
            {
                Assert.Equal(Scaled(480, simulatedDpi), scaled.ClientSize.Width);
                Assert.Equal(Scaled(422, simulatedDpi), scaled.ClientSize.Height);
                Assert.Equal(baseline.Controls.Count, scaled.Controls.Count);

                for (int i = 0; i < baseline.Controls.Count; i++)
                {
                    Control expected = baseline.Controls[i];
                    Control actual = scaled.Controls[i];
                    Assert.Equal(expected.GetType(), actual.GetType());
                    Assert.Equal(Scaled(expected.Left, simulatedDpi), actual.Left);
                    Assert.Equal(Scaled(expected.Top, simulatedDpi), actual.Top);
                    Assert.Equal(Scaled(expected.Width, simulatedDpi), actual.Width);
                    Assert.Equal(Scaled(expected.Height, simulatedDpi), actual.Height);
                }

                Button close = scaled.Controls.OfType<Button>().Single();
                Assert.Equal(new Rectangle(Scaled(354, simulatedDpi), Scaled(374, simulatedDpi),
                    Scaled(102, simulatedDpi), Scaled(34, simulatedDpi)), close.Bounds);
                Assert.Equal(Scaled(24, simulatedDpi), scaled.ClientSize.Width - close.Right);
                Assert.Equal(Scaled(14, simulatedDpi), scaled.ClientSize.Height - close.Bottom);
            }
        }

        private static int Scaled(int value, int simulatedDpi)
        {
            return (int)Math.Round(value * (simulatedDpi / 96f));
        }
    }
}
