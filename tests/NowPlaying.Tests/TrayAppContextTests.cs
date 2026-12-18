using Xunit;
using NowPlaying.Core;
using NowPlaying.Presentation.Tray;

namespace NowPlaying.Tests
{
    public sealed class TrayAppContextTests
    {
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
