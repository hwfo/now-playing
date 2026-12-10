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
    }
}
