using System;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class SpotifyClientStateTests
    {
        private static AppConfig ConnectedConfig(string scopes = "user-read-currently-playing")
        {
            return new AppConfig
            {
                SpotifyClientId = "client-id",
                RefreshTokenProtected = "protected-token",
                GrantedScopes = scopes
            };
        }

        [Fact]
        public void IsConnected_RequiresClientIdAndRefreshToken()
        {
            var empty = new AppConfig();
            var clientOnly = new AppConfig { SpotifyClientId = "client-id" };
            var tokenOnly = new AppConfig { RefreshTokenProtected = "token" };
            var both = ConnectedConfig();

            using (var emptyClient = new SpotifyClient(empty))
            using (var clientOnlyClient = new SpotifyClient(clientOnly))
            using (var tokenOnlyClient = new SpotifyClient(tokenOnly))
            using (var bothClient = new SpotifyClient(both))
            {
                Assert.False(emptyClient.IsConnected);
                Assert.False(clientOnlyClient.IsConnected);
                Assert.False(tokenOnlyClient.IsConnected);
                Assert.True(bothClient.IsConnected);
            }
        }

        [Theory]
        [InlineData("", true)]
        [InlineData("user-read-currently-playing", false)]
        [InlineData("user-read-currently-playing user-read-playback-state", false)]
        [InlineData("user-read-currently-playing user-read-playback-state user-modify-playback-state", true)]
        public void CanControlPlayback_ChecksGrantedScopes(string scopes, bool expected)
        {
            using (var client = new SpotifyClient(ConnectedConfig(scopes)))
            {
                Assert.Equal(expected, client.CanControlPlayback);
            }
        }

        [Theory]
        [InlineData("", false)]
        [InlineData("user-read-currently-playing", true)]
        [InlineData("user-read-currently-playing user-read-playback-state user-modify-playback-state", true)]
        [InlineData("user-read-currently-playing user-read-playback-state user-modify-playback-state " +
                    "user-read-private user-library-read user-library-modify " +
                    "playlist-read-private playlist-modify-public playlist-modify-private", true)]
        [InlineData("user-read-currently-playing user-read-playback-state user-modify-playback-state " +
                    "user-read-private user-library-read user-library-modify " +
                    "playlist-read-private playlist-read-collaborative " +
                    "playlist-modify-public playlist-modify-private", false)]
        public void NeedsReconnect_RequiresEveryScopeTheAppUses(string scopes, bool expected)
        {
            using (var client = new SpotifyClient(ConnectedConfig(scopes)))
            {
                Assert.Equal(expected, client.NeedsReconnect);
            }
        }

        [Theory]
        [InlineData("user-library-read", false)]
        [InlineData("user-library-read user-library-modify", true)]
        [InlineData("user-library-read user-library-modify user-read-private", true)]
        public void CanManageLibrary_ChecksGrantedScopes(string scopes, bool expected)
        {
            using (var client = new SpotifyClient(ConnectedConfig(scopes)))
            {
                Assert.Equal(expected, client.CanManageLibrary);
            }
        }

        [Theory]
        [InlineData("playlist-read-private playlist-modify-public", false)]
        [InlineData("playlist-read-private playlist-modify-public playlist-modify-private", true)]
        public void CanManagePlaylists_ChecksGrantedScopes(string scopes, bool expected)
        {
            using (var client = new SpotifyClient(ConnectedConfig(scopes)))
            {
                Assert.Equal(expected, client.CanManagePlaylists);
            }
        }

        [Fact]
        public void GrantsScope_MatchesWholeScopeNames()
        {
            Assert.True(SpotifyClient.GrantsScope("user-read-private user-library-read", "user-library-read"));
            Assert.False(SpotifyClient.GrantsScope("user-library", "user-library-read"));
            Assert.False(SpotifyClient.GrantsScope("user-library-reader", "user-library-read"));
            Assert.True(SpotifyClient.GrantsScope(string.Empty, "user-library-read"));
        }

        [Fact]
        public void NeedsReconnect_IsFalseWhenNotConnected()
        {
            using (var client = new SpotifyClient(new AppConfig { GrantedScopes = "read-only" }))
            {
                Assert.False(client.NeedsReconnect);
            }
        }

        [Fact]
        public void IsRateLimited_IsFalseOnANewClient()
        {
            using (var client = new SpotifyClient(new AppConfig()))
            {
                Assert.False(client.IsRateLimited);
            }
        }

        [Fact]
        public void ConstructorUsesConfigurationAtCreationTime()
        {
            var config = ConnectedConfig("read-only");
            using (var client = new SpotifyClient(config))
            {
                config.GrantedScopes = "user-modify-playback-state";
                Assert.False(client.CanControlPlayback);
            }
        }
    }
}
