using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Properties;
using NowPlaying.Presentation.Controls;
using NowPlaying.Presentation.Forms;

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

        private static UserSettings Config()
        {
            return new UserSettings
            {
                UseAlbumArtTrayIcon = false,
                LookUpReleaseYear = false,
                Opacity = 90
            };
        }

        // Geometry tests build the card for a deterministic 96-DPI layout. The zero-argument
        // helper uses the real display DPI for the tests that exercise real Windows behaviour.
        private static NowPlayingForm Card()
        {
            return new NowPlayingForm(Config(), 96);
        }

        private static NowPlayingForm CardAt(int simulatedDpi)
        {
            return new NowPlayingForm(Config(), simulatedDpi);
        }

        private static int Scaled(int value, int simulatedDpi)
        {
            return (int)Math.Round(value * (simulatedDpi / 96f));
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

        private static IconButton PlaylistButton(NowPlayingForm form)
        {
            return form.Controls.OfType<IconButton>().Single();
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

        private static Dictionary<string, PlaylistMembershipState> Membership(
            params (string Id, PlaylistMembershipState State)[] entries)
        {
            var states = new Dictionary<string, PlaylistMembershipState>(StringComparer.Ordinal);
            foreach ((string id, PlaylistMembershipState state) in entries)
            {
                states[id] = state;
            }
            return states;
        }

        [Fact]
        public void PinnedAtStartupSetsTopMostWindowStyle()
        {
            UserSettings config = Config();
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
            UserSettings config = Config();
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
            UserSettings config = Config();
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
        public void Card_KeepsTheAgentsGeometryAt96Dpi()
        {
            using (var form = Card())
            {
                Assert.Equal(new Size(408, 164), form.ClientSize);
                Assert.Equal(new Rectangle(16, 16, 132, 132),
                    form.Controls.OfType<CoverView>().Single().Bounds);

                TextBlock title = Block(form, 162, 16);
                Assert.Equal(new Rectangle(162, 16, 208, 52), title.Bounds);
                Assert.Equal(370, title.Right);
                Assert.Equal(370, Block(form, 162, 70).Right);
                Assert.Equal(370, Block(form, 162, 94).Right);
                Assert.Equal(new Rectangle(274, 122, 100, 18), Block(form, 274, 122).Bounds);

                Assert.Equal(new Rectangle(162, 116, 30, 30),
                    Transport(form, TransportAction.Previous).Bounds);
                Assert.Equal(new Rectangle(198, 116, 30, 30),
                    Transport(form, TransportAction.PlayPause).Bounds);
                Assert.Equal(new Rectangle(234, 116, 30, 30),
                    Transport(form, TransportAction.Next).Bounds);

                IconButton plus = PlaylistButton(form);
                Assert.Equal("+", plus.Text);
                Assert.Equal(new Rectangle(372, 16, 28, 28), plus.Bounds);

                Assert.Equal(new Rectangle(0, 161, 408, 3),
                    form.Controls.OfType<ProgressLine>().Single().Bounds);

                // The card has no close button or per-card menu button.
                Assert.Empty(form.Controls.OfType<Button>());
            }
        }

        [Theory]
        [InlineData(120)]
        [InlineData(144)]
        [InlineData(192)]
        public void Card_ChildControlsScaleWithTheForm(int simulatedDpi)
        {
            using (var baseline = Card())
            using (var scaled = CardAt(simulatedDpi))
            {
                Assert.Equal(Scaled(408, simulatedDpi), scaled.ClientSize.Width);
                Assert.Equal(Scaled(164, simulatedDpi), scaled.ClientSize.Height);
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
            }
        }

        [Fact]
        public void Card_RoundedCornerRegionScalesWithTheDisplay()
        {
            using (var at96 = Card())
            using (var at200 = CardAt(192))
            {
                Assert.NotNull(at96.Region);
                Assert.NotNull(at200.Region);

                // 15 px radius at 96 DPI: (5,5) is inside the top-left corner arc.
                Assert.True(at96.Region.IsVisible(new Point(5, 5)));
                // 30 px radius at 200%: (8,8) is outside the scaled corner (a fixed 15-18 px
                // radius would have put it inside), while the card body is still in the region.
                Assert.False(at200.Region.IsVisible(new Point(8, 8)));
                Assert.True(at200.Region.IsVisible(new Point(20, 20)));
                Assert.True(at200.Region.IsVisible(new Point(408, 164)));
            }
        }

        [Fact]
        public void LibraryMenu_LikedSongsChecksTheRowAndButtonWithoutPlaylistAccess()
        {
            using (var form = Card())
            {
                form.SetLibraryState(true, true, false);
                form.UpdateTrack(LibraryTrack());
                form.PopulatePlaylistMenu(null);
                IconButton plus = PlaylistButton(form);
                var liked = Assert.IsType<ToolStripMenuItem>(Assert.Single(form.PlaylistMenu.Items.Cast<ToolStripItem>()));
                Assert.True(plus.Enabled);
                Assert.Contains("checking", liked.Text);

                int requests = 0;
                form.LikeRequested += delegate { requests++; };
                liked.PerformClick();
                Assert.Equal(1, requests);

                form.SetLikeState(true);
                Assert.Equal("Liked Songs", liked.Text);
                Assert.True(liked.Checked);
                Assert.True(plus.CircleCheck);

                form.SetLikeBusy(true);
                Assert.False(liked.Enabled);
                Assert.True(plus.Enabled);

                form.SetLikeState(false);
                Assert.False(liked.Checked);
                Assert.False(plus.CircleCheck);
            }
        }

        [Fact]
        public void LibraryMenu_KeepsLikedSongsFirstAndUsableWhilePlaylistsLoad()
        {
            using var form = Card();
            form.SetLibraryState(true, true, true);
            form.UpdateTrack(LibraryTrack());
            form.SetLikeState(true);

            form.PopulatePlaylistMenu(null);

            var liked = Assert.IsType<ToolStripMenuItem>(form.PlaylistMenu.Items[0]);
            Assert.Equal("Liked Songs", liked.Text);
            Assert.True(liked.Enabled);
            Assert.True(liked.Checked);
            var loading = Assert.IsType<ToolStripMenuItem>(form.PlaylistMenu.Items[2]);
            Assert.Contains("Loading playlists", loading.Text);
            Assert.False(loading.Enabled);
        }

        [Fact]
        public void SetPlaylistMembership_TurnsThePlusIntoACircleCheck()
        {
            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.UpdateTrack(LibraryTrack());
                IconButton plus = PlaylistButton(form);

                form.SetPlaylistMembership(Membership(("one", PlaylistMembershipState.KnownContains)));
                Assert.True(plus.CircleCheck);
                Assert.Equal("In 1 of your playlists", plus.AccessibleName);

                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownNotContains),
                    ("two", PlaylistMembershipState.Unknown)));
                Assert.False(plus.CircleCheck);
                Assert.Equal("Checking your playlists", plus.AccessibleName);

                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownNotContains),
                    ("two", PlaylistMembershipState.KnownNotContains)));
                Assert.False(plus.CircleCheck);
                Assert.Equal("Open Liked Songs and playlists", plus.AccessibleName);

                form.SetPlaylistMembership(Membership(("one", PlaylistMembershipState.KnownContains)));
                form.SetLikeState(true);
                form.SetLikeState(false);
                Assert.True(plus.CircleCheck);
            }
        }

        [Fact]
        public void PlaylistMenu_ChecksEveryPlaylistThatContainsTheTrack()
        {
            var playlists = new[]
            {
                new PlaylistInfo { Id = "one", Name = "One" },
                new PlaylistInfo { Id = "two", Name = "Two" },
                new PlaylistInfo { Id = "three", Name = "Three" }
            };

            using (var form = new NowPlayingForm(Config()))
            {
                form.SetLibraryState(true, true, true);
                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownContains),
                    ("two", PlaylistMembershipState.KnownNotContains),
                    ("three", PlaylistMembershipState.KnownContains)));
                form.PopulatePlaylistMenu(playlists);

                ToolStripMenuItem[] items = form.PlaylistMenu.Items.OfType<ToolStripMenuItem>()
                    .Where(item => item.Tag is string)
                    .ToArray();

                Assert.Equal(3, items.Length);
                Assert.True(items.Single(item => (string)item.Tag == "one").Checked);
                Assert.False(items.Single(item => (string)item.Tag == "two").Checked);
                Assert.True(items.Single(item => (string)item.Tag == "three").Checked);
                Assert.All(items, item => Assert.True(item.Enabled));

                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownNotContains),
                    ("two", PlaylistMembershipState.KnownContains),
                    ("three", PlaylistMembershipState.KnownNotContains)));

                Assert.False(items.Single(item => (string)item.Tag == "one").Checked);
                Assert.True(items.Single(item => (string)item.Tag == "two").Checked);
                Assert.False(items.Single(item => (string)item.Tag == "three").Checked);
            }
        }

        [Fact]
        public void PlaylistMenu_ShowsUnknownMembershipAsCheckingAndDisabled()
        {
            var playlists = new[]
            {
                new PlaylistInfo { Id = "one", Name = "One" },
                new PlaylistInfo { Id = "two", Name = "Two" },
                new PlaylistInfo { Id = "three", Name = "Three" }
            };

            using (var form = new NowPlayingForm(Config()))
            {
                form.SetLibraryState(true, true, true);
                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownContains),
                    ("two", PlaylistMembershipState.KnownNotContains),
                    ("three", PlaylistMembershipState.Unknown)));
                form.PopulatePlaylistMenu(playlists);

                ToolStripMenuItem[] items = form.PlaylistMenu.Items.OfType<ToolStripMenuItem>()
                    .Where(item => item.Tag is string)
                    .ToArray();
                ToolStripMenuItem unknown = items.Single(item => (string)item.Tag == "three");
                ToolStripMenuItem known = items.Single(item => (string)item.Tag == "two");

                Assert.False(unknown.Checked);
                Assert.False(unknown.Enabled);
                Assert.Contains("checking", unknown.Text);
                Assert.NotNull(unknown.ToolTipText);
                Assert.True(known.Enabled);
                Assert.DoesNotContain("checking", known.Text);

                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownContains),
                    ("two", PlaylistMembershipState.KnownNotContains),
                    ("three", PlaylistMembershipState.KnownNotContains)));

                Assert.True(unknown.Enabled);
                Assert.False(unknown.Checked);
                Assert.DoesNotContain("checking", unknown.Text);
            }
        }

        [Fact]
        public void PlaylistMenu_ClickReportsTheStateTheMenuItemShowed()
        {
            var playlists = new[]
            {
                new PlaylistInfo { Id = "one", Name = "One" },
                new PlaylistInfo { Id = "two", Name = "Two" },
                new PlaylistInfo { Id = "three", Name = "Three" }
            };

            using (var form = new NowPlayingForm(Config()))
            {
                form.SetLibraryState(true, true, true);
                PlaylistChoice chosen = null;
                form.PlaylistChosen += delegate(object sender, PlaylistChoice choice) { chosen = choice; };
                form.SetPlaylistMembership(Membership(
                    ("one", PlaylistMembershipState.KnownContains),
                    ("two", PlaylistMembershipState.KnownNotContains),
                    ("three", PlaylistMembershipState.Unknown)));
                form.PopulatePlaylistMenu(playlists);

                ToolStripMenuItem items = form.PlaylistMenu.Items.OfType<ToolStripMenuItem>()
                    .Single(item => (string)item.Tag == "two");
                items.PerformClick();

                Assert.NotNull(chosen);
                Assert.Equal("two", chosen.Playlist.Id);
                Assert.Equal(PlaylistMembershipState.KnownNotContains, chosen.State);

                chosen = null;
                ToolStripMenuItem checkedItem = form.PlaylistMenu.Items.OfType<ToolStripMenuItem>()
                    .Single(item => (string)item.Tag == "one");
                checkedItem.PerformClick();
                Assert.NotNull(chosen);
                Assert.Equal("one", chosen.Playlist.Id);
                Assert.Equal(PlaylistMembershipState.KnownContains, chosen.State);

                chosen = null;
                ToolStripMenuItem unknown = form.PlaylistMenu.Items.OfType<ToolStripMenuItem>()
                    .Single(item => (string)item.Tag == "three");
                unknown.PerformClick();
                Assert.Null(chosen);
            }
        }

        [Fact]
        public void TitleBlock_HasRoomForTwoLines()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                TextBlock title = form.Controls.OfType<TextBlock>().Single(block => !block.SingleLine);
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

        [Theory]
        [InlineData("Lune", true)]
        [InlineData("A considerably long title that needs both lines", false)]
        public void UpdateTrack_WrapsALongArtistListWithoutOverlapping(string name, bool albumStays)
        {
            using (var form = Card())
            {
                TextBlock title = Block(form, 162, 16);
                TextBlock artist = Block(form, 162, 70);
                TextBlock album = Block(form, 162, 94);
                Rectangle defaultArtist = artist.Bounds;
                int defaultTitleHeight = title.Height;
                TrackInfo info = PlayingTrack();
                info.Title = name;
                info.Artist = "Lorien Testard, Alice Duport-Percier";

                form.UpdateTrack(info);

                Assert.False(artist.SingleLine);
                Assert.True(artist.Height > defaultArtist.Height);
                Assert.True(title.Bottom <= artist.Top);
                Assert.Equal(albumStays, artist.Bottom <= album.Top);
                Assert.True(artist.Bottom <= Transport(form, TransportAction.PlayPause).Top);

                info.Artist = "Skepta";
                form.UpdateTrack(info);

                Assert.True(artist.SingleLine);
                Assert.Equal(defaultArtist, artist.Bounds);
                Assert.Equal(defaultTitleHeight, title.Height);
            }
        }

        [Fact]
        public void UpdateTrack_ShowsTrackMetadataAndControls()
        {
            using (var form = Card())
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
        public void UpdateTrack_EnablesLibraryActionsForAnApiTrackWithId()
        {
            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.UpdateTrack(new TrackInfo
                {
                    HasSession = true,
                    Source = "api",
                    ItemKind = PlaybackItemKind.Track,
                    SpotifyId = "track-1",
                    Title = "Song",
                    Artist = "Artist",
                    Album = "Album"
                });

                Assert.True(PlaylistButton(form).Enabled);
                Assert.False(PlaylistButton(form).CircleCheck);
                Assert.Equal("Open Liked Songs and playlists", PlaylistButton(form).AccessibleName);
            }
        }

        [Fact]
        public void UpdateTrack_EnablesLibraryActionsForALocalSessionTrackWithoutId()
        {
            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.UpdateTrack(new TrackInfo
                {
                    HasSession = true,
                    Source = "local",
                    ItemKind = PlaybackItemKind.Track,
                    Title = "Song",
                    Artist = "Artist"
                });

                Assert.True(PlaylistButton(form).Enabled);
            }
        }

        [Fact]
        public void UpdateTrack_DisablesLibraryActionsAndClearsStateForAnEpisode()
        {
            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.UpdateTrack(LibraryTrack());
                form.SetLikeState(true);
                form.SetPlaylistMembership(Membership(("one", PlaylistMembershipState.KnownContains)));
                IconButton plus = PlaylistButton(form);
                Assert.True(plus.CircleCheck);

                form.UpdateTrack(new TrackInfo
                {
                    HasSession = true,
                    Source = "api",
                    ItemKind = PlaybackItemKind.Episode,
                    Title = "Episode 12",
                    Artist = "Podcast Publisher",
                    Album = "A Podcast"
                });

                Assert.False(plus.Enabled);
                Assert.False(plus.CircleCheck);
                Assert.Null(form.LikeState);
                Assert.Equal("Episode 12", Block(form, 162, 16).Text);
                Assert.Equal("Podcast Publisher", Block(form, 162, 70).Text);
                Assert.Equal("A Podcast", Block(form, 162, 94).Text);
                Assert.Equal("Library actions are available for tracks only", plus.AccessibleName);

                form.UpdateTrack(new TrackInfo
                {
                    HasSession = true,
                    Source = "local",
                    ItemKind = PlaybackItemKind.Track,
                    Title = "Song",
                    Artist = "Artist"
                });
                Assert.True(plus.Enabled);
            }
        }

        [Fact]
        public void UpdateTrack_DisablesLibraryActionsForAdsLocalFilesAndIdlessApiTracks()
        {
            var unsupported = new[]
            {
                new TrackInfo
                {
                    HasSession = true, Source = "api", ItemKind = PlaybackItemKind.Advertisement,
                    Title = "Advertisement", Artist = "Spotify"
                },
                new TrackInfo
                {
                    HasSession = true, Source = "api", ItemKind = PlaybackItemKind.LocalFile,
                    Title = "Local Song", Artist = "Artist", Album = "Album"
                },
                new TrackInfo
                {
                    HasSession = true, Source = "api", ItemKind = PlaybackItemKind.Track,
                    SpotifyId = string.Empty, Title = "Song", Artist = "Artist", Album = "Album"
                },
                new TrackInfo
                {
                    HasSession = true, Source = "api", ItemKind = PlaybackItemKind.Unknown,
                    Title = "Something", Artist = "Unknown"
                }
            };

            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                foreach (TrackInfo info in unsupported)
                {
                    form.UpdateTrack(info);

                    Assert.False(PlaylistButton(form).Enabled);
                    Assert.Equal("Library actions are available for tracks only", PlaylistButton(form).AccessibleName);
                }
            }
        }

        [Fact]
        public void UpdateTrack_WhenNothingIsPlayingShowsLocalWaitingState()
        {
            using (var form = Card())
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
            using (var form = Card())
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
            using (var form = Card())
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
            using (var form = Card())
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
            using (var form = Card())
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
            using (var form = Card())
            {
                TrackInfo info = PlayingTrack();
                info.Year = null;
                form.UpdateTrack(info);

                Assert.Equal("TESTING", Block(form, 162, 94).Text);
            }
        }

        [Fact]
        public void UpdateYear_RefreshesTheAlbumLineWithoutTouchingProgress()
        {
            using (var form = Card())
            {
                TrackInfo info = PlayingTrack();
                info.Year = null;
                form.UpdateTrack(info);
                Assert.Equal("TESTING", Block(form, 162, 94).Text);

                form.UpdateYear(2018);

                Assert.Equal("TESTING  \u00B7  2018", Block(form, 162, 94).Text);
                Assert.Equal(0.43, form.Controls.OfType<ProgressLine>().Single().Value, 6);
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
            UserSettings config = Config();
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
            UserSettings config = Config();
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
            UserSettings config = Config();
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

        [Fact]
        public void ShowCard_DoesNotShowWhileAModalDialogOwnsTheForeground()
        {
            using (var form = Card())
            {
                form.SuppressHide = true;

                form.ShowCard();

                Assert.False(form.Visible);
            }
        }

        [Fact]
        public void ActivateCard_WhileSuppressedRestoresTopMostWithoutShowingTheCard()
        {
            UserSettings config = Config();
            config.PinWindow = true;

            using (var form = new NowPlayingForm(config, 96))
            {
                IntPtr handle = form.Handle;
                DropTopMost(handle);
                form.SuppressHide = true;

                form.ActivateCard();

                // Topmost style maintenance stays independent while BringToFront/Activate and
                // ActivateForeground are gated by SuppressHide.
                Assert.True(IsTopMost(handle));
                Assert.False(form.Visible);
            }
        }

        [Fact]
        public void RevalidateDisplayBounds_PositionsAHiddenCardNearTheTray()
        {
            using (var form = new NowPlayingForm(Config()))
            {
                form.Location = new Point(50000, 50000);

                form.RevalidateDisplayBounds();

                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                int expectedX = Math.Max(area.Left + 8, area.Right - form.Width - 12);
                int expectedY = Math.Max(area.Top + 8, area.Bottom - form.Height - 12);
                Assert.Equal(new Point(expectedX, expectedY), form.Location);
            }
        }

        [Fact]
        public void UnpinningAHiddenCardUpdatesTheConfigWithoutSchedulingAHide()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                var config = new UserSettings(path)
                {
                    PinWindow = true,
                    UseAlbumArtTrayIcon = false,
                    LookUpReleaseYear = false,
                    Opacity = 90
                };

                using (var form = new NowPlayingForm(config, 96))
                {
                    form.Pinned = false;

                    Assert.False(form.Pinned);
                    Assert.False(form.Visible);
                    Assert.False(TestSettingsFile.Load(path).PinWindow);
                }
            }
        }

        [Fact]
        public void StatusText_UsesOpaqueWcagAaColors()
        {
            using (var form = Card())
            {
                TextBlock status = Block(form, 274, 122);

                form.UpdateTrack(PlayingTrack());
                Assert.Equal(Theme.StatusPlaying, status.ForeColor);
                Assert.Equal(255, status.ForeColor.A);
                AssertAa(status.ForeColor, Theme.Background);
                AssertAa(status.ForeColor, Theme.BackgroundTop);

                TrackInfo paused = PlayingTrack();
                paused.IsPlaying = false;
                form.UpdateTrack(paused);
                Assert.Equal(Theme.Faint, status.ForeColor);
                Assert.Equal(255, status.ForeColor.A);
                AssertAa(status.ForeColor, Theme.BackgroundTop);

                TrackInfo unavailable = TrackInfo.Empty();
                unavailable.Source = "api";
                unavailable.StatusMessage = "RATE LIMITED";
                form.UpdateTrack(unavailable);
                Assert.Equal(Theme.Warning, status.ForeColor);
                Assert.Equal(255, status.ForeColor.A);
                AssertAa(status.ForeColor, Theme.BackgroundTop);

                form.UpdateTrack(TrackInfo.Empty());
                Assert.Equal(Theme.Faint, status.ForeColor);
                Assert.Equal(255, status.ForeColor.A);
                AssertAa(status.ForeColor, Theme.BackgroundTop);
            }
        }

        [Fact]
        public void UpdateTrack_DoesNotResetUnchangedTooltips()
        {
            TrackInfo track = LibraryTrack();
            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.UpdateTrack(track);
                int afterFirst = form.ToolTipUpdateCount;
                Assert.True(afterFirst > 0);

                // Re-polling the same track must not call SetToolTip again.
                form.UpdateTrack(track);
                Assert.Equal(afterFirst, form.ToolTipUpdateCount);

                // New metadata with the same source/device leaves every tooltip unchanged.
                TrackInfo renamed = LibraryTrack();
                renamed.Title = "Another Song";
                renamed.Artist = "Another Artist";
                form.UpdateTrack(renamed);
                Assert.Equal(afterFirst, form.ToolTipUpdateCount);

                // A changed device only changes the status tooltip.
                TrackInfo onDevice = LibraryTrack();
                onDevice.DeviceName = "Living Room";
                form.UpdateTrack(onDevice);
                Assert.Equal(afterFirst + 1, form.ToolTipUpdateCount);

                form.SetLibraryState(true, true, true);
                int beforeLike = form.ToolTipUpdateCount;
                form.SetLikeState(true);
                Assert.Equal(beforeLike + 1, form.ToolTipUpdateCount);
                form.SetLikeState(true);
                Assert.Equal(beforeLike + 1, form.ToolTipUpdateCount);
            }
        }

        [Fact]
        public void Card_ExposesAccessibleNamesAndRolesButIsMouseOnly()
        {
            using (var form = Card())
            {
                TransportButton previous = Transport(form, TransportAction.Previous);
                TransportButton playPause = Transport(form, TransportAction.PlayPause);
                TransportButton next = Transport(form, TransportAction.Next);
                IconButton plus = PlaylistButton(form);

                Assert.Equal("Previous track", previous.AccessibleName);
                Assert.Equal("Play", playPause.AccessibleName);
                Assert.Equal("Next track", next.AccessibleName);
                Assert.Equal("Connect Spotify in Settings to save songs", plus.AccessibleName);

                foreach (CardButton button in new CardButton[] { previous, playPause, next, plus })
                {
                    Assert.False(button.TabStop);
                    Assert.False(button.CanSelect);
                    Assert.Equal(AccessibleRole.PushButton, button.AccessibleRole);
                    Assert.Equal(AccessibleRole.PushButton, button.AccessibilityObject.Role);
                    Assert.Equal("Press", button.AccessibilityObject.DefaultAction);
                }

                // The whole card is mouse-operated: no control takes keyboard focus or is a tab stop.
                foreach (Control control in form.Controls)
                {
                    Assert.False(control.TabStop);
                }

                // Decorative controls keep their accessible names and roles for screen readers.
                foreach (TextBlock block in form.Controls.OfType<TextBlock>())
                {
                    Assert.False(block.TabStop);
                    Assert.Equal(AccessibleRole.StaticText, block.AccessibleRole);
                }

                CoverView cover = form.Controls.OfType<CoverView>().Single();
                Assert.False(cover.TabStop);
                Assert.Equal(AccessibleRole.Graphic, cover.AccessibleRole);
                Assert.Equal("Album cover", cover.AccessibleName);

                ProgressLine progress = form.Controls.OfType<ProgressLine>().Single();
                Assert.False(progress.TabStop);
                Assert.Equal(AccessibleRole.ProgressBar, progress.AccessibleRole);
                Assert.Equal("Playback progress", progress.AccessibleName);
                Assert.Equal("0%", progress.AccessibilityObject.Value);
            }
        }

        [Fact]
        public void UpdateTrack_ExposesTheCurrentTextAndProgressToAccessibility()
        {
            using (var form = Card())
            {
                form.UpdateTrack(PlayingTrack());

                Assert.Equal("Praise The Lord (Da Shine)", Block(form, 162, 16).AccessibilityObject.Name);
                Assert.Equal("A$AP Rocky, Skepta", Block(form, 162, 70).AccessibilityObject.Name);
                Assert.Equal("TESTING  \u00B7  2018", Block(form, 162, 94).AccessibilityObject.Name);
                Assert.Equal("\u25CF  PLAYING  \u00B7  API", Block(form, 274, 122).AccessibilityObject.Name);
                Assert.Equal("43%", form.Controls.OfType<ProgressLine>().Single().AccessibilityObject.Value);
            }
        }

        [Fact]
        public void PlayPauseAccessibleName_TracksPlaybackState()
        {
            using (var form = Card())
            {
                TransportButton playPause = Transport(form, TransportAction.PlayPause);
                Assert.Equal("Play", playPause.AccessibleName);

                form.UpdateTrack(PlayingTrack());
                Assert.Equal("Pause", playPause.AccessibleName);

                TrackInfo paused = PlayingTrack();
                paused.IsPlaying = false;
                form.UpdateTrack(paused);
                Assert.Equal("Play", playPause.AccessibleName);

                form.UpdateTrack(TrackInfo.Empty());
                Assert.Equal("Play", playPause.AccessibleName);
            }
        }

        [Fact]
        public void Card_UsesSharedGlyphFonts()
        {
            using (var form = Card())
            {
                Assert.Same(Theme.SymbolFont, PlaylistButton(form).Font);
            }

            // Shared/static fonts are never owned or disposed by the controls.
            Assert.True(Theme.SymbolFont.Height > 0);
            Assert.True(Theme.IconFont.Height > 0);
        }

        [Fact]
        public void PlaylistMenu_RepopulatingDisposesTheOldItems()
        {
            var playlists = new[]
            {
                new PlaylistInfo { Id = "one", Name = "One" },
                new PlaylistInfo { Id = "two", Name = "Two" }
            };

            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.PopulatePlaylistMenu(playlists);
                ToolStripItem[] first = form.PlaylistMenu.Items.Cast<ToolStripItem>().ToArray();
                Assert.NotEmpty(first);
                Assert.All(first, item => Assert.False(item.IsDisposed));

                form.PopulatePlaylistMenu(playlists);
                ToolStripItem[] second = form.PlaylistMenu.Items.Cast<ToolStripItem>().ToArray();

                Assert.All(first, item => Assert.True(item.IsDisposed));
                Assert.NotEmpty(second);
                Assert.All(second, item => Assert.False(item.IsDisposed));
                Assert.Equal(first.Length, second.Length);
            }
        }

        [Fact]
        public void PlaylistMenu_ItemsAreDisposedWithTheForm()
        {
            ToolStripItem[] items;
            using (var form = Card())
            {
                form.SetLibraryState(true, true, true);
                form.PopulatePlaylistMenu(new[]
                {
                    new PlaylistInfo { Id = "one", Name = "One" }
                });
                items = form.PlaylistMenu.Items.Cast<ToolStripItem>().ToArray();
            }

            Assert.NotEmpty(items);
            Assert.All(items, item => Assert.True(item.IsDisposed));
        }

        private static TrackInfo LibraryTrack()
        {
            return new TrackInfo
            {
                HasSession = true,
                Source = "api",
                ItemKind = PlaybackItemKind.Track,
                SpotifyId = "track-1",
                Title = "Song",
                Artist = "Artist",
                Album = "Album",
                IsPlaying = true,
                Progress = 0.4
            };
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
