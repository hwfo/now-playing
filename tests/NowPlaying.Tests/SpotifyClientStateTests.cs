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
        [InlineData("user-read-currently-playing user-modify-playback-state", false)]
        public void NeedsReconnect_RequiresReadOnlyConnection(string scopes, bool expected)
        {
            using (var client = new SpotifyClient(ConnectedConfig(scopes)))
            {
                Assert.Equal(expected, client.NeedsReconnect);
            }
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
