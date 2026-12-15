using Xunit;

namespace NowPlaying.Tests
{
    public sealed class TrayAppContextTests
    {
        [Fact]
        public void StartupShowsTheCardOnTheFirstRun()
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = false };

            Assert.True(TrayAppContext.ShouldShowCardAtStartup(config, false));
        }

        [Fact]
        public void StartupShowsAPinnedCardAfterSignIn()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = true };

            Assert.True(TrayAppContext.ShouldShowCardAtStartup(config, false));
        }

        [Fact]
        public void StartupShowsTheCardWhenItIsRequestedExplicitly()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = false };

            Assert.True(TrayAppContext.ShouldShowCardAtStartup(config, true));
        }

        [Fact]
        public void StartupLeavesAnUnpinnedCardHidden()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = false };

            Assert.False(TrayAppContext.ShouldShowCardAtStartup(config, false));
        }

        [Fact]
        public void CanUseLibraryActions_AllowsAnApiTrackWithAUsableId()
        {
            var info = new TrackInfo
            {
                HasSession = true,
                Source = "api",
                ItemKind = PlaybackItemKind.Track,
                SpotifyId = "track-1"
            };

            Assert.True(TrayAppContext.CanUseLibraryActions(info));
        }

        [Fact]
        public void CanUseLibraryActions_AllowsALocalSessionTrackWithoutAnId()
        {
            var info = new TrackInfo
            {
                HasSession = true,
                Source = "local",
                ItemKind = PlaybackItemKind.Track
            };

            Assert.True(TrayAppContext.CanUseLibraryActions(info));
        }

        [Fact]
        public void CanUseLibraryActions_RejectsEpisodesAdsLocalFilesAndIdlessApiTracks()
        {
            Assert.False(TrayAppContext.CanUseLibraryActions(new TrackInfo
            {
                HasSession = true, Source = "api", ItemKind = PlaybackItemKind.Episode
            }));
            Assert.False(TrayAppContext.CanUseLibraryActions(new TrackInfo
            {
                HasSession = true, Source = "api", ItemKind = PlaybackItemKind.Advertisement
            }));
            Assert.False(TrayAppContext.CanUseLibraryActions(new TrackInfo
            {
                HasSession = true, Source = "api", ItemKind = PlaybackItemKind.LocalFile
            }));
            Assert.False(TrayAppContext.CanUseLibraryActions(new TrackInfo
            {
                HasSession = true, Source = "api", ItemKind = PlaybackItemKind.Track, SpotifyId = string.Empty
            }));
            Assert.False(TrayAppContext.CanUseLibraryActions(new TrackInfo
            {
                HasSession = true, Source = "local", ItemKind = PlaybackItemKind.Episode
            }));
            Assert.False(TrayAppContext.CanUseLibraryActions(TrackInfo.Empty()));
            Assert.False(TrayAppContext.CanUseLibraryActions(null));
        }
    }
}
