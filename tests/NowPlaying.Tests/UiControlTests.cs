using System;
using System.Drawing;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class UiControlTests
    {
        [Theory]
        [InlineData(-1.0, 0.0)]
        [InlineData(0.0, 0.0)]
        [InlineData(0.25, 0.25)]
        [InlineData(1.0, 1.0)]
        [InlineData(2.0, 1.0)]
        public void ProgressLine_ClampsValueToUnitRange(double input, double expected)
        {
            using (var line = new ProgressLine())
            {
                line.Value = input;

                Assert.Equal(expected, line.Value, 6);
            }
        }

        [Fact]
        public void CoverView_SetCoverTracksTheImageKey()
        {
            using (var view = new CoverView())
            using (var image = new Bitmap(2, 2))
            {
                view.SetCover("key", image);

                Assert.Equal("key", view.ImageKey);
            }
        }

        [Fact]
        public void CoverView_ClearCoverRemovesTheImage()
        {
            using (var view = new CoverView())
            using (var image = new Bitmap(2, 2))
            {
                view.SetCover("key", image);
                view.ClearCover();

                Assert.Null(view.ImageKey);
            }
        }

        [Fact]
        public void CoverView_SameKeyWithNullKeepsTheCurrentCover()
        {
            using (var view = new CoverView())
            using (var image = new Bitmap(2, 2))
            {
                view.SetCover("key", image);
                view.SetCover("key", null);

                Assert.Equal("key", view.ImageKey);
            }
        }

        [Fact]
        public void TransportButton_ExposesActionAndPlaybackState()
        {
            using (var button = new TransportButton())
            {
                button.Action = TransportAction.Next;
                button.IsPlaying = true;

                Assert.Equal(TransportAction.Next, button.Action);
                Assert.True(button.IsPlaying);

                button.IsPlaying = false;
                Assert.False(button.IsPlaying);
            }
        }

        [Fact]
        public void TextBlock_HasExpectedDefaults()
        {
            using (var block = new TextBlock())
            {
                Assert.Equal(2, block.MaxLines);
                Assert.False(block.SingleLine);
                Assert.Equal(string.Empty, block.Text);

                block.Text = "Title";
                Assert.Equal("Title", block.Text);
            }
        }

        [Fact]
        public void IconButton_KeepsItsText()
        {
            using (var button = new IconButton())
            {
                button.Text = "\u00D7";

                Assert.Equal("\u00D7", button.Text);
            }
        }

        [Fact]
        public void IconButton_CircleCheckRendersAGreenCircle()
        {
            using (var button = new IconButton
                   {
                       Size = new Size(24, 24),
                       CircleCheck = true
                   })
            using (var image = new Bitmap(24, 24))
            {
                button.CreateControl();
                button.DrawToBitmap(image, new Rectangle(0, 0, 24, 24));

                Color center = image.GetPixel(12, 12);
                Assert.True(center.G > center.R);
                Assert.True(center.G > center.B);
            }
        }

        [Fact]
        public void DarkCheckBox_RendersVisibleCheckedState()
        {
            using (var box = new DarkCheckBox { Size = new Size(200, 24) })
            using (var uncheckedImage = new Bitmap(200, 24))
            using (var checkedImage = new Bitmap(200, 24))
            {
                box.CreateControl();
                box.DrawToBitmap(uncheckedImage, new Rectangle(0, 0, 200, 24));

                box.Checked = true;
                box.DrawToBitmap(checkedImage, new Rectangle(0, 0, 200, 24));

                Color uncheckedColor = uncheckedImage.GetPixel(8, 12);
                Color checkedColor = checkedImage.GetPixel(8, 12);
                Assert.NotEqual(uncheckedColor, checkedColor);
                Assert.True(checkedColor.G > checkedColor.R);
                Assert.True(checkedColor.G > checkedColor.B);
            }
        }

        [Fact]
        public void DarkSegmentedControl_ClampsSelectionAndRaisesChange()
        {
            using (var control = new DarkSegmentedControl
                   {
                       Options = new[] { "One", "Two", "Three" }
                   })
            {
                int changes = 0;
                control.SelectedIndexChanged += delegate { changes++; };

                control.SelectedIndex = 2;
                Assert.Equal(2, control.SelectedIndex);

                control.SelectedIndex = 99;
                Assert.Equal(2, control.SelectedIndex);

                control.SelectedIndex = -5;
                Assert.Equal(0, control.SelectedIndex);
                Assert.Equal(2, changes);
            }
        }

        [Fact]
        public void DarkSegmentedControl_RendersTheSelectedSegment()
        {
            using (var control = new DarkSegmentedControl
                   {
                       Size = new Size(300, 30),
                       Options = new[] { "One", "Two", "Three" }
                   })
            using (var firstImage = new Bitmap(300, 30))
            using (var lastImage = new Bitmap(300, 30))
            {
                control.CreateControl();

                control.SelectedIndex = 0;
                control.DrawToBitmap(firstImage, new Rectangle(0, 0, 300, 30));

                control.SelectedIndex = 2;
                control.DrawToBitmap(lastImage, new Rectangle(0, 0, 300, 30));

                Color first = firstImage.GetPixel(20, 15);
                Color last = lastImage.GetPixel(20, 15);
                Assert.NotEqual(first, last);
                Assert.True(first.G > first.R);
                Assert.True(first.G > first.B);
            }
        }

        [Fact]
        public void TrayIconFactory_CreatesDefaultIcon()
        {
            using (Icon icon = TrayIconFactory.CreateDefault())
            {
                Assert.NotNull(icon);
                Assert.True(icon.Width > 0);
                Assert.True(icon.Height > 0);
            }
        }

        [Fact]
        public void TrayIconFactory_AlbumIconFallsBackForInvalidCoverData()
        {
            using (Icon icon = TrayIconFactory.CreateAlbum(new byte[] { 1, 2, 3 }, false))
            {
                Assert.NotNull(icon);
            }
        }

        [Fact]
        public void TrayIconFactory_AlbumIconUsesValidCoverData()
        {
            byte[] png;
            using (var bitmap = new Bitmap(4, 4))
            using (var stream = new System.IO.MemoryStream())
            {
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                png = stream.ToArray();
            }

            using (Icon icon = TrayIconFactory.CreateAlbum(png, true))
            {
                Assert.NotNull(icon);
            }
        }
    }
}
