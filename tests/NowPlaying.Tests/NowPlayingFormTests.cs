using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class NowPlayingFormTests
    {
        private const int GwlExStyle = -20;
        private const int WsExTopmost = 0x00000008;
        private const int HwndNotTopMost = -2;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        private static bool IsTopMost(IntPtr handle)
        {
            return (GetWindowLong(handle, GwlExStyle) & WsExTopmost) != 0;
        }

        private static void DropTopMost(IntPtr handle)
        {
            Assert.True(SetWindowPos(handle, (IntPtr)HwndNotTopMost, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate));
            Assert.False(IsTopMost(handle));
        }

        private static AppConfig Config()
        {
            return new AppConfig
            {
                UseAlbumArtTrayIcon = false,
                LookUpReleaseYear = false,
                Opacity = 90
            };
        }

        private static TextBlock Block(NowPlayingForm form, int x, int y)
        {
            return form.Controls.OfType<TextBlock>()
                .Single(block => block.Location.X == x && block.Location.Y == y);
        }

        private static TransportButton Transport(NowPlayingForm form, TransportAction action)
        {
            return form.Controls.OfType<TransportButton>().Single(button => button.Action == action);
        }

        private static TrackInfo PlayingTrack()
        {
            return new TrackInfo
            {
                HasSession = true,
                Source = "api",
                Title = "Praise The Lord (Da Shine)",
                Artist = "A$AP Rocky, Skepta",
                Album = "TESTING",
                Year = 2018,
                IsPlaying = true,
                Progress = 0.43,
                CanTogglePlayPause = true,
                CanSkipNext = true,
                CanSkipPrevious = false
            };
        }

        [Fact]
        public void PinnedAtStartupSetsTopMostWindowStyle()
        {
            AppConfig config = Config();
            config.PinWindow = true;

            using (var form = new NowPlayingForm(config))
            {
                int exStyle = GetWindowLong(form.Handle, GwlExStyle);

                Assert.NotEqual(0, exStyle & WsExTopmost);
            }
        }

        [Fact]
        public void UnpinnedAtStartupDoesNotSetTopMostWindowStyle()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                int exStyle = GetWindowLong(form.Handle, GwlExStyle);

                Assert.Equal(0, exStyle & WsExTopmost);
            }
        }

        [Fact]
        public void EnsureTopMostRestoresAStyleWindowsDropped()
        {
            AppConfig config = Config();
            config.PinWindow = true;

            using (var form = new NowPlayingForm(config))
            {
                IntPtr handle = form.Handle;
                DropTopMost(handle);

                // Control.TopMost has not noticed the external change, so assigning it again
                // would be a no-op. EnsureTopMost is what brings the card back to the top.
                Assert.True(form.TopMost);

                form.EnsureTopMost();

                Assert.True(IsTopMost(handle));
            }
        }

        [Fact]
        public void EnablingAnAlreadyPinnedCardRestoresADroppedStyle()
        {
            AppConfig config = Config();
            config.PinWindow = true;

            using (var form = new NowPlayingForm(config))
            {
                IntPtr handle = form.Handle;
                DropTopMost(handle);

                form.Pinned = true;

                Assert.True(IsTopMost(handle));
            }
        }

        [Fact]
        public void EnsureTopMostDoesNotPinAnUnpinnedCard()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                IntPtr handle = form.Handle;

                form.EnsureTopMost();

                Assert.False(IsTopMost(handle));
            }
        }

        [Fact]
        public void Card_HasMenuLikeAndPlaylistButtons()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                IconButton[] buttons = form.Controls.OfType<IconButton>().ToArray();

                Assert.Equal(3, buttons.Length);
                Assert.Single(buttons, button => button.Text == "\u22EE");
                Assert.Single(buttons, button => button.Text == "+");
                Assert.Single(buttons, button => button.Text == "\u2661");
            }
        }

        [Fact]
        public void SetLikeState_FillsTheHeartWithTheAccentColor()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                IconButton heart = form.Controls.OfType<IconButton>()
                    .Single(button => button.Location.Y == 38);

                form.SetLikeState(true);
                Assert.Equal("\u2665", heart.Text);
                Assert.True(heart.Accent);

                form.SetLikeState(false);
                Assert.Equal("\u2661", heart.Text);
                Assert.False(heart.Accent);
            }
        }

        [Fact]
        public void SetPlaylistMembership_TurnsThePlusIntoACircleCheck()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                IconButton plus = form.Controls.OfType<IconButton>()
                    .Single(button => button.Location.Y == 68);

                form.SetPlaylistMembership(new[] { "one" });
                Assert.True(plus.CircleCheck);

                form.SetPlaylistMembership(Array.Empty<string>());
                Assert.False(plus.CircleCheck);
            }
        }

        [Fact]
        public void PlaylistMenu_ChecksEveryPlaylistThatContainsTheTrack()
        {
            var playlists = new[]
            {
                new PlaylistInfo { Id = "one", Name = "One", Editable = true },
                new PlaylistInfo { Id = "two", Name = "Two", Editable = true },
                new PlaylistInfo { Id = "three", Name = "Three", Editable = true }
            };

            using (var form = new NowPlayingForm(Config()))
            {
                form.SetPlaylistMembership(new[] { "one", "three" });
                form.PopulatePlaylistMenu(playlists);

                ToolStripMenuItem[] items = form.PlaylistMenu.Items.OfType<ToolStripMenuItem>()
                    .Where(item => item.Tag is string)
                    .ToArray();

                Assert.Equal(3, items.Length);
                Assert.True(items.Single(item => (string)item.Tag == "one").Checked);
                Assert.False(items.Single(item => (string)item.Tag == "two").Checked);
                Assert.True(items.Single(item => (string)item.Tag == "three").Checked);

                form.SetPlaylistMembership(new[] { "two" });

                Assert.False(items.Single(item => (string)item.Tag == "one").Checked);
                Assert.True(items.Single(item => (string)item.Tag == "two").Checked);
                Assert.False(items.Single(item => (string)item.Tag == "three").Checked);
            }
        }

        [Fact]
        public void CardMenu_OpenSpotifyRaisesTheRequest()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                ToolStripMenuItem item = form.CardMenu.Items
                    .OfType<ToolStripMenuItem>()
                    .Single(menuItem => menuItem.Text == "Open Spotify");
                bool requested = false;
                form.OpenSpotifyRequested += delegate { requested = true; };

                item.PerformClick();

                Assert.True(requested);
            }
        }

        [Fact]
        public void TitleBlock_HasRoomForTwoLines()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                TextBlock title = Block(form, 162, 16);
                Size measured = TextRenderer.MeasureText(
                    "Tia Tamera (feat. Rico Nasty)",
                    title.Font,
                    new Size(title.Width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                Assert.True(measured.Height <= title.Height,
                    "two-line title needs " + measured.Height + "px but the control is " + title.Height + "px");
            }
        }

        [Fact]
        public void UpdateTrack_ShowsTrackMetadataAndControls()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                form.UpdateTrack(PlayingTrack());

                Assert.Equal("Praise The Lord (Da Shine)", Block(form, 162, 16).Text);
                Assert.Equal("A$AP Rocky, Skepta", Block(form, 162, 70).Text);
                Assert.Equal("TESTING  \u00B7  2018", Block(form, 162, 94).Text);
                Assert.Equal("\u25CF  PLAYING  \u00B7  API", Block(form, 274, 122).Text);
                Assert.Equal(0.43, form.Controls.OfType<ProgressLine>().Single().Value, 6);
                Assert.False(Transport(form, TransportAction.Previous).Enabled);
                Assert.True(Transport(form, TransportAction.PlayPause).Enabled);
                Assert.True(Transport(form, TransportAction.PlayPause).IsPlaying);
                Assert.True(Transport(form, TransportAction.Next).Enabled);
            }
        }

        [Fact]
        public void UpdateTrack_WhenNothingIsPlayingShowsLocalWaitingState()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                form.UpdateTrack(TrackInfo.Empty());

                Assert.Equal("Nothing playing", Block(form, 162, 16).Text);
                Assert.Equal("Start a song in Spotify", Block(form, 162, 70).Text);
                Assert.Equal("Waiting for Spotify", Block(form, 162, 94).Text);
                Assert.Equal("NOT DETECTED", Block(form, 274, 122).Text);
                Assert.False(Transport(form, TransportAction.PlayPause).Enabled);
                Assert.False(Transport(form, TransportAction.PlayPause).IsPlaying);
            }
        }

        [Fact]
        public void UpdateTrack_WhenApiHasNoPlaybackShowsApiWaitingState()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                TrackInfo info = TrackInfo.Empty();
                info.Source = "api";
                form.UpdateTrack(info);

                Assert.Equal("NO PLAYBACK", Block(form, 274, 122).Text);
            }
        }

        [Theory]
        [InlineData("RATE LIMITED")]
        [InlineData("API UNAVAILABLE")]
        public void UpdateTrack_WhenApiIsUnavailableShowsFallbackNotice(string statusMessage)
        {
            using (var form = new NowPlayingForm(Config()))
            {
                TrackInfo info = TrackInfo.Empty();
                info.Source = "api";
                info.StatusMessage = statusMessage;
                form.UpdateTrack(info);

                Assert.Equal("Spotify unavailable", Block(form, 162, 16).Text);
                Assert.Equal("Retrying automatically", Block(form, 162, 70).Text);
                Assert.Equal("Local desktop fallback is used when available", Block(form, 162, 94).Text);
                Assert.Equal(statusMessage, Block(form, 274, 122).Text);
                Assert.Equal(Color.FromArgb(230, 190, 90), Block(form, 274, 122).ForeColor);
                Assert.False(Transport(form, TransportAction.Previous).Enabled);
                Assert.False(Transport(form, TransportAction.PlayPause).Enabled);
                Assert.False(Transport(form, TransportAction.Next).Enabled);
            }
        }

        [Fact]
        public void UpdateTrack_WithoutTitleShowsAdvertisementPlaceholder()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                form.UpdateTrack(new TrackInfo
                {
                    HasSession = true,
                    Source = "local",
                    Title = "",
                    Artist = "",
                    Album = null,
                    IsPlaying = false
                });

                Assert.Equal("Advertisement", Block(form, 162, 16).Text);
                Assert.Equal("Unknown artist", Block(form, 162, 70).Text);
                Assert.Equal(string.Empty, Block(form, 162, 94).Text);
                Assert.Equal("\u25CF  PAUSED  \u00B7  LOCAL", Block(form, 274, 122).Text);
            }
        }

        [Fact]
        public void UpdateTrack_ShowsYearWithoutAlbum()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                TrackInfo info = PlayingTrack();
                info.Album = "";
                form.UpdateTrack(info);

                Assert.Equal("2018", Block(form, 162, 94).Text);
            }
        }

        [Fact]
        public void UpdateTrack_WithoutYearDoesNotAppendADot()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                TrackInfo info = PlayingTrack();
                info.Year = null;
                form.UpdateTrack(info);

                Assert.Equal("TESTING", Block(form, 162, 94).Text);
            }
        }

        [Fact]
        public void UpdateTrack_LoadsAndClearsAlbumCover()
        {
            byte[] png;
            using (var bitmap = new Bitmap(4, 4))
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                png = stream.ToArray();
            }

            using (var form = new NowPlayingForm(Config()))
            {
                TrackInfo info = PlayingTrack();
                info.CoverBytes = png;
                form.UpdateTrack(info);
                var cover = form.Controls.OfType<CoverView>().Single();
                Assert.NotNull(cover.ImageKey);

                form.UpdateTrack(PlayingTrack());
                Assert.Null(cover.ImageKey);
            }
        }

        [Theory]
        [InlineData(0, 0.0)]
        [InlineData(50, 0.5)]
        [InlineData(100, 1.0)]
        [InlineData(-10, 0.0)]
        [InlineData(150, 1.0)]
        public void SetOpacity_MapsPercentToWindowOpacity(int percent, double expected)
        {
            using (var form = new NowPlayingForm(Config()))
            {
                form.SetOpacity(percent);

                Assert.Equal(expected, form.Opacity, 6);
            }
        }

        [Fact]
        public void RestorePosition_KeepsASavedPositionOnScreen()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            AppConfig config = Config();
            config.WindowX = area.Left + 40;
            config.WindowY = area.Top + 40;

            using (var form = new NowPlayingForm(config))
            {
                form.RestorePosition();

                Assert.Equal(area.Left + 40, form.Left);
                Assert.Equal(area.Top + 40, form.Top);
            }
        }

        [Fact]
        public void RestorePosition_ReplacesASavedPositionThatIsOffScreen()
        {
            AppConfig config = Config();
            config.WindowX = 50000;
            config.WindowY = 50000;

            using (var form = new NowPlayingForm(config))
            {
                form.RestorePosition();

                Rectangle virtualScreen = SystemInformation.VirtualScreen;
                Rectangle visible = Rectangle.Intersect(virtualScreen, form.Bounds);
                Assert.True(visible.Width * visible.Height >= form.Width * form.Height / 2,
                    "card was placed at " + form.Location + " and is not visible on " + virtualScreen);
            }
        }

        [Fact]
        public void ConstructorHonorsPinAndSuppressHideSettings()
        {
            AppConfig config = Config();
            config.PinWindow = true;

            using (var form = new NowPlayingForm(config))
            {
                Assert.True(form.Pinned);
                Assert.True(form.TopMost);

                form.SuppressHide = true;
                Assert.True(form.SuppressHide);
                form.SuppressHide = false;
                Assert.False(form.SuppressHide);
            }
        }
    }
}
