using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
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

        [Theory]
        [InlineData(96, 24, 6, 12, 1, 12)]
        [InlineData(192, 48, 11, 24, 4, 24)]
        public void IconButton_CircleCheckInsetScalesWithTheDisplayDpi(
            int simulatedDpi, int size, int insideX, int insideY, int outsideX, int outsideY)
        {
            using (var button = new IconButton
                   {
                       Size = new Size(size, size),
                       CircleCheck = true,
                       SimulatedDpi = simulatedDpi,
                       BackColor = Theme.Background
                   })
            using (var image = new Bitmap(size, size))
            {
                button.CreateControl();
                button.DrawToBitmap(image, new Rectangle(0, 0, size, size));

                Color inside = image.GetPixel(insideX, insideY);
                Color outside = image.GetPixel(outsideX, outsideY);
                Assert.Equal(Theme.Accent, inside);
                Assert.Equal(Theme.Background, outside);
            }
        }

        [Theory]
        [InlineData(96, 30, 11, 15, 11, 10, 15, 15)]
        [InlineData(192, 60, 23, 30, 25, 20, 30, 30)]
        public void TransportButton_PauseBarsScaleWithTheDisplayDpi(
            int simulatedDpi, int size, int barOneX, int barOneY, int barTwoX, int barTwoY,
            int gapX, int gapY)
        {
            using (var button = new TransportButton
                   {
                       Size = new Size(size, size),
                       Action = TransportAction.PlayPause,
                       IsPlaying = true,
                       SimulatedDpi = simulatedDpi,
                       BackColor = Theme.Background
                   })
            using (var image = new Bitmap(size, size))
            {
                button.CreateControl();
                button.DrawToBitmap(image, new Rectangle(0, 0, size, size));

                Assert.Equal(Color.FromArgb(8, 30, 16), image.GetPixel(barOneX, barOneY));
                Assert.Equal(Color.FromArgb(8, 30, 16), image.GetPixel(barTwoX, barTwoY));
                Assert.Equal(Theme.Accent, image.GetPixel(gapX, gapY));
            }
        }

        [Theory]
        [InlineData(96, 30, 13, 15, 26, 12)]
        [InlineData(192, 60, 24, 30, 26, 12)]
        public void TransportButton_PlayGlyphScalesWithTheDisplayDpi(
            int simulatedDpi, int size, int glyphX, int glyphY, int fillX, int fillY)
        {
            using (var button = new TransportButton
                   {
                       Size = new Size(size, size),
                       Action = TransportAction.PlayPause,
                       IsPlaying = false,
                       SimulatedDpi = simulatedDpi,
                       BackColor = Theme.Background
                   })
            using (var image = new Bitmap(size, size))
            {
                button.CreateControl();
                button.DrawToBitmap(image, new Rectangle(0, 0, size, size));

                Assert.Equal(Color.FromArgb(8, 30, 16), image.GetPixel(glyphX, glyphY));
                Assert.Equal(Theme.Accent, image.GetPixel(fillX, fillY));
            }
        }

        [Theory]
        [InlineData(96, 30, 8, 15, 25, 15)]
        [InlineData(192, 60, 16, 30, 40, 12)]
        public void TransportButton_PreviousGlyphScalesWithTheDisplayDpi(
            int simulatedDpi, int size, int glyphX, int glyphY, int backgroundX, int backgroundY)
        {
            using (var button = new TransportButton
                   {
                       Size = new Size(size, size),
                       Action = TransportAction.Previous,
                       SimulatedDpi = simulatedDpi,
                       BackColor = Theme.Background
                   })
            using (var image = new Bitmap(size, size))
            {
                button.CreateControl();
                button.DrawToBitmap(image, new Rectangle(0, 0, size, size));

                Assert.Equal(Theme.Text, image.GetPixel(glyphX, glyphY));
                Assert.Equal(Theme.Background, image.GetPixel(backgroundX, backgroundY));
            }
        }

        [Theory]
        [InlineData(96, 30, 6, 15)]
        [InlineData(192, 60, 6, 30)]
        public void TransportButton_HoverCircleScalesWithTheDisplayDpi(
            int simulatedDpi, int size, int hoverX, int hoverY)
        {
            using (var button = new TransportButton
                   {
                       Size = new Size(size, size),
                       Action = TransportAction.Next,
                       SimulatedDpi = simulatedDpi,
                       BackColor = Theme.Background
                   })
            using (var idle = new Bitmap(size, size))
            using (var hovered = new Bitmap(size, size))
            {
                button.CreateControl();
                button.DrawToBitmap(idle, new Rectangle(0, 0, size, size));
                RaiseMouseEnter(button);
                button.DrawToBitmap(hovered, new Rectangle(0, 0, size, size));

                Assert.True(hovered.GetPixel(hoverX, hoverY).R > idle.GetPixel(hoverX, hoverY).R,
                    "the scaled hover circle should cover (" + hoverX + "," + hoverY + ") at " +
                    simulatedDpi + " DPI");
            }
        }

        private static void RaiseMouseEnter(Control control)
        {
            MethodInfo handler = control.GetType().GetMethod("OnMouseEnter",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(handler);
            handler.Invoke(control, new object[] { EventArgs.Empty });
        }

        [Fact]
        public void DecorativeControls_AreNotTabStopsOrSelectable()
        {
            using (var block = new TextBlock { Text = "Song title" })
            using (var cover = new CoverView())
            using (var progress = new ProgressLine())
            {
                Assert.False(block.TabStop);
                Assert.False(block.CanSelect);
                Assert.Equal(AccessibleRole.StaticText, block.AccessibleRole);
                Assert.Equal("Song title", block.AccessibilityObject.Name);

                Assert.False(cover.TabStop);
                Assert.False(cover.CanSelect);
                Assert.Equal(AccessibleRole.Graphic, cover.AccessibleRole);
                Assert.Equal("Album cover", cover.AccessibleName);

                Assert.False(progress.TabStop);
                Assert.False(progress.CanSelect);
                Assert.Equal(AccessibleRole.ProgressBar, progress.AccessibleRole);
                Assert.Equal("Playback progress", progress.AccessibleName);
            }
        }

        [Fact]
        public void CardButtons_AreTabStopsWithPushButtonRoleAndSharedFont()
        {
            using (var icon = new IconButton { Text = "+" })
            using (var transport = new TransportButton { Action = TransportAction.Next })
            {
                foreach (CardButton button in new CardButton[] { icon, transport })
                {
                    Assert.True(button.TabStop);
                    Assert.True(button.CanSelect);
                    Assert.Equal(AccessibleRole.PushButton, button.AccessibleRole);
                    Assert.Equal(AccessibleRole.PushButton, button.AccessibilityObject.Role);
                    Assert.Equal("Press", button.AccessibilityObject.DefaultAction);
                }

                // The default IconButton font is shared from Theme instead of allocating one per
                // control that the card immediately overwrites with its glyph font.
                Assert.Same(Theme.IconFont, icon.Font);
            }
        }

        [Theory]
        [InlineData(Keys.Space, true)]
        [InlineData(Keys.Enter, true)]
        [InlineData(Keys.A, false)]
        [InlineData(Keys.Escape, false)]
        [InlineData(Keys.Tab, false)]
        public void CardButton_ActivatesOnlyOnSpaceOrEnter(Keys key, bool expected)
        {
            Assert.Equal(expected, CardButton.IsActivationKey(key));
        }

        [Theory]
        [InlineData(Keys.Space)]
        [InlineData(Keys.Enter)]
        public void IconButton_ActivatesFromTheKeyboard(Keys key)
        {
            using (var button = new IconButton { Text = "+" })
            {
                int clicks = 0;
                button.Click += delegate { clicks++; };

                KeyEventArgs args = RaiseKeyDown(button, key);

                Assert.Equal(1, clicks);
                Assert.True(args.Handled);
                Assert.True(RaiseIsInputKey(button, key));
            }
        }

        [Theory]
        [InlineData(Keys.Space)]
        [InlineData(Keys.Enter)]
        public void TransportButton_ActivatesFromTheKeyboard(Keys key)
        {
            using (var button = new TransportButton { Action = TransportAction.Next })
            {
                int clicks = 0;
                button.Click += delegate { clicks++; };

                KeyEventArgs args = RaiseKeyDown(button, key);

                Assert.Equal(1, clicks);
                Assert.True(args.Handled);
                Assert.True(RaiseIsInputKey(button, key));
            }
        }

        [Fact]
        public void CardButtons_IgnoreOtherKeysAndDisabledState()
        {
            using (var icon = new IconButton { Text = "+" })
            using (var transport = new TransportButton { Action = TransportAction.PlayPause })
            {
                int iconClicks = 0;
                int transportClicks = 0;
                icon.Click += delegate { iconClicks++; };
                transport.Click += delegate { transportClicks++; };

                KeyEventArgs other = RaiseKeyDown(icon, Keys.A);
                Assert.Equal(0, iconClicks);
                Assert.False(other.Handled);
                Assert.False(RaiseIsInputKey(icon, Keys.A));

                transport.Enabled = false;
                KeyEventArgs disabledTransport = RaiseKeyDown(transport, Keys.Space);
                Assert.Equal(0, transportClicks);
                Assert.False(disabledTransport.Handled);

                icon.Enabled = false;
                KeyEventArgs disabledIcon = RaiseKeyDown(icon, Keys.Enter);
                Assert.Equal(0, iconClicks);
                Assert.False(disabledIcon.Handled);
            }
        }

        [Theory]
        [InlineData(0.0, "0%")]
        [InlineData(0.43, "43%")]
        [InlineData(1.0, "100%")]
        [InlineData(0.999, "100%")]
        [InlineData(0.004, "0%")]
        public void ProgressLine_ExposesReadableAccessibilityInfo(double value, string expected)
        {
            using (var line = new ProgressLine())
            {
                line.Value = value;

                Assert.Equal("Playback progress", line.AccessibilityObject.Name);
                Assert.Equal(AccessibleRole.ProgressBar, line.AccessibilityObject.Role);
                Assert.Equal(expected, line.AccessibilityObject.Value);
            }
        }

        [Fact]
        public void CoverView_ClearCoverSkipsInvalidationWhenAlreadyEmpty()
        {
            using (var view = new CoverView())
            using (var image = new Bitmap(2, 2))
            {
                view.CreateControl();
                int invalidations = 0;
                view.Invalidated += delegate { invalidations++; };

                view.ClearCover();
                Assert.Equal(0, invalidations);

                view.SetCover("key", image);
                Assert.Equal(1, invalidations);

                view.ClearCover();
                Assert.Equal(2, invalidations);

                view.ClearCover();
                Assert.Equal(2, invalidations);
            }
        }

        [Fact]
        public void CoverView_ReusesAndDisposesItsFallbackGlyphFont()
        {
            var view = new CoverView { Size = new Size(132, 132) };
            try
            {
                using (var first = new Bitmap(132, 132))
                using (var second = new Bitmap(132, 132))
                {
                    view.CreateControl();
                    view.DrawToBitmap(first, new Rectangle(0, 0, 132, 132));
                    Font firstFont = FallbackFont(view);
                    Assert.NotNull(firstFont);

                    view.DrawToBitmap(second, new Rectangle(0, 0, 132, 132));
                    Assert.Same(firstFont, FallbackFont(view));
                }
            }
            finally
            {
                view.Dispose();
            }

            Assert.Null(FallbackFont(view));
        }

        [Fact]
        public void DarkSegmentedControl_DisabledSelectionUsesDimmedFill()
        {
            using (var control = new DarkSegmentedControl
                   {
                       Size = new Size(300, 30),
                       Options = new[] { "One", "Two", "Three" }
                   })
            using (var enabledImage = new Bitmap(300, 30))
            using (var disabledImage = new Bitmap(300, 30))
            {
                control.CreateControl();
                control.SelectedIndex = 0;
                control.DrawToBitmap(enabledImage, new Rectangle(0, 0, 300, 30));

                control.Enabled = false;
                control.DrawToBitmap(disabledImage, new Rectangle(0, 0, 300, 30));

                Assert.Equal(Theme.Accent, enabledImage.GetPixel(20, 15));
                Assert.Equal(Theme.AccentDim, disabledImage.GetPixel(20, 15));
            }
        }

        [Fact]
        public void DarkCheckBox_DisabledCheckedStateUsesDimmedFill()
        {
            using (var box = new DarkCheckBox { Size = new Size(200, 24), Checked = true })
            using (var enabledImage = new Bitmap(200, 24))
            using (var disabledImage = new Bitmap(200, 24))
            {
                box.CreateControl();
                box.DrawToBitmap(enabledImage, new Rectangle(0, 0, 200, 24));

                box.Enabled = false;
                box.DrawToBitmap(disabledImage, new Rectangle(0, 0, 200, 24));

                Assert.Equal(Theme.Accent, enabledImage.GetPixel(7, 6));
                Assert.Equal(Theme.AccentDim, disabledImage.GetPixel(7, 6));
            }
        }

        private static KeyEventArgs RaiseKeyDown(Control control, Keys key)
        {
            MethodInfo handler = typeof(CardButton).GetMethod("OnKeyDown",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(handler);
            var args = new KeyEventArgs(key);
            handler.Invoke(control, new object[] { args });
            return args;
        }

        private static bool RaiseIsInputKey(Control control, Keys key)
        {
            MethodInfo handler = typeof(CardButton).GetMethod("IsInputKey",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(handler);
            return (bool)handler.Invoke(control, new object[] { key });
        }

        private static Font FallbackFont(CoverView view)
        {
            FieldInfo field = typeof(CoverView).GetField("_fallbackFont",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return (Font)field.GetValue(view);
        }

    }
}
