using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Behavioural tests for credential persistence through the UserSettings temp-path seam and the
    /// stub HTTP transport. No socket, real Spotify account or real settings file is involved.
    /// </summary>
    public sealed class SpotifyCredentialPersistenceTests
    {
        private const string TokenScope = "user-read-currently-playing user-library-read";

        private const string RotatedTokenJson =
            "{\"access_token\":\"access-1\",\"refresh_token\":\"rotated-refresh\"," +
            "\"token_type\":\"Bearer\",\"expires_in\":3600,\"scope\":\"" + TokenScope + "\"}";

        private const string ScopeOnlyTokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600," +
            "\"scope\":\"" + TokenScope + "\"}";

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        private static UserSettings ConfigAt(string path, string clientId = null,
            string refreshToken = "old-refresh", string scopes = "old-scope")
        {
            UserSettings config = TestSettingsFile.Load(path);
            config.SpotifyClientId = clientId ?? SpotifyClient.ClientId;
            config.GrantedScopes = scopes;
            config.SetRefreshToken(refreshToken);
            return config;
        }

        [Fact]
        public async Task CompleteLoginAsync_WhenSaveFails_ThrowsAndKeepsThePreviousConnection()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path); // target is a directory, so saving fails
                UserSettings config = ConfigAt(path);
                var handler = new StubHttpMessageHandler().EnqueueJson(RotatedTokenJson);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                        () => client.CompleteLoginAsync("code-123", "verifier-456"));

                    Assert.Contains("settings", error.Message);
                    Assert.DoesNotContain("rotated-refresh", error.Message);
                    Assert.DoesNotContain("code-123", error.Message);
                    Assert.DoesNotContain("verifier-456", error.Message);
                    Assert.Equal(SpotifyClient.ClientId, config.SpotifyClientId);
                    Assert.Equal("old-refresh", config.GetRefreshToken());
                    Assert.Equal("old-scope", config.GrantedScopes);
                    Assert.True(client.IsConnected);
                    Assert.Single(handler.Requests); // only the token exchange; nothing applied
                }

                Assert.True(Directory.Exists(path));
            }
        }

        [Fact]
        public async Task CompleteLoginAsync_ReplacesCredentialsIssuedToADifferentSpotifyApp()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConfigAt(path, "old-client", "old-refresh", "old-scope");
                var handler = new StubHttpMessageHandler().EnqueueJson(RotatedTokenJson);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    Assert.False(client.IsConnected);
                    Assert.True(client.ReconnectRequired);
                    Assert.Contains("different app", client.ReconnectReason);
                    Assert.Null(await client.GetNowPlayingAsync());
                    Assert.Empty(handler.Requests);

                    await client.CompleteLoginAsync("code-123", "verifier-456");

                    Assert.Equal(SpotifyClient.ClientId, config.SpotifyClientId);
                    Assert.Equal("rotated-refresh", config.GetRefreshToken());
                    Assert.Equal(TokenScope, config.GrantedScopes);
                    Assert.True(client.IsConnected);
                    Assert.False(client.ReconnectRequired);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal(SpotifyClient.ClientId, reloaded.Config.SpotifyClientId);
                Assert.Equal("rotated-refresh", reloaded.Config.GetRefreshToken());
                Assert.Equal(TokenScope, reloaded.Config.GrantedScopes);
            }
        }

        [Fact]
        public void Disconnect_WhenSaveSucceeds_ClearsThePersistedCredentials()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConfigAt(path);
                var handler = new StubHttpMessageHandler();

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    Assert.True(client.Disconnect());

                    Assert.False(client.IsConnected);
                    Assert.False(config.HasSpotifyConnection);
                    Assert.Equal(string.Empty, config.GrantedScopes);
                    Assert.Empty(handler.Requests);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.False(reloaded.Config.HasSpotifyConnection);
                Assert.Equal(string.Empty, reloaded.Config.SpotifyClientId);
                Assert.Equal(string.Empty, reloaded.Config.GrantedScopes);
            }
        }

        [Fact]
        public void Disconnect_WhenSaveFails_ReturnsFalseAndKeepsTheConnection()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);
                UserSettings config = ConfigAt(path);

                using (var client = new SpotifyClient(config, null, new StubHttpMessageHandler(), Clock()))
                {
                    Assert.False(client.Disconnect());

                    Assert.True(client.IsConnected);
                    Assert.Equal(SpotifyClient.ClientId, config.SpotifyClientId);
                    Assert.Equal("old-refresh", config.GetRefreshToken());
                    Assert.Equal("old-scope", config.GrantedScopes);
                }

                Assert.True(Directory.Exists(path));
            }
        }

        [Fact]
        public async Task RefreshTokenRotation_PersistsTheRotatedTokenAndScopes()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                UserSettings config = ConfigAt(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(RotatedTokenJson)
                    .Enqueue(HttpStatusCode.NoContent);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    TrackInfo info = await client.GetNowPlayingAsync();

                    Assert.NotNull(info);
                    Assert.Equal(2, handler.Requests.Count);
                    Dictionary<string, string> form =
                        SpotifyClient.ParseQuery(handler.Requests[0].Body);
                    Assert.Equal("refresh_token", form["grant_type"]);
                    Assert.Equal("old-refresh", form["refresh_token"]);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("rotated-refresh", reloaded.Config.GetRefreshToken());
                Assert.Equal(TokenScope, reloaded.Config.GrantedScopes);
            }
        }

        [Fact]
        public async Task RefreshTokenRotation_WhenSaveFails_ReportsFailureKeepsTheTokenAndRetriesLater()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);
                UserSettings config = ConfigAt(path);
                StubTimeProvider clock = Clock();
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(RotatedTokenJson)
                    .Enqueue(HttpStatusCode.NoContent);

                using (var client = new SpotifyClient(config, null, handler, clock))
                {
                    TrackInfo first = await client.GetNowPlayingAsync();

                    // The operation fails rather than reporting a success whose rotated login was
                    // not written; only the token request was made.
                    Assert.Null(first);
                    Assert.Single(handler.Requests);
                    Assert.Equal("rotated-refresh", config.GetRefreshToken());
                    Assert.Equal(TokenScope, config.GrantedScopes);

                    // While the pending write keeps failing, later API use also fails instead of
                    // reporting success against an unpersisted login; no extra token call is made.
                    TrackInfo second = await client.GetNowPlayingAsync();
                    Assert.Null(second);
                    Assert.Single(handler.Requests);

                    Directory.Delete(path); // the settings path becomes writable again
                    clock.Advance(TimeSpan.FromSeconds(31));
                    TrackInfo third = await client.GetNowPlayingAsync();

                    Assert.NotNull(third);
                    Assert.Equal(2, handler.Requests.Count); // pending save retried, no second token call
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("rotated-refresh", reloaded.Config.GetRefreshToken());
                Assert.Equal(TokenScope, reloaded.Config.GrantedScopes);
            }
        }

        [Fact]
        public async Task ScopeChangeRefresh_WhenSaveFails_ReportsFailureAndRetriesLater()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);
                UserSettings config = ConfigAt(path);
                var handler = new StubHttpMessageHandler()
                    .EnqueueJson(ScopeOnlyTokenJson)
                    .Enqueue(HttpStatusCode.NoContent);

                using (var client = new SpotifyClient(config, null, handler, Clock()))
                {
                    TrackInfo first = await client.GetNowPlayingAsync();

                    Assert.Null(first);
                    Assert.Single(handler.Requests);
                    Assert.Equal("old-refresh", config.GetRefreshToken()); // no rotation in this case
                    Assert.Equal(TokenScope, config.GrantedScopes);

                    Directory.Delete(path);
                    TrackInfo second = await client.GetNowPlayingAsync();

                    Assert.NotNull(second);
                    Assert.Equal(2, handler.Requests.Count);
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("old-refresh", reloaded.Config.GetRefreshToken());
                Assert.Equal(TokenScope, reloaded.Config.GrantedScopes);
            }
        }

        [Fact]
        public async Task Dispose_WhenACredentialSaveIsPending_RetriesOneLastTime()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);
                UserSettings config = ConfigAt(path);
                var handler = new StubHttpMessageHandler().EnqueueJson(RotatedTokenJson);
                var client = new SpotifyClient(config, null, handler, Clock());
                try
                {
                    TrackInfo first = await client.GetNowPlayingAsync();
                    Assert.Null(first);
                    Assert.Single(handler.Requests);
                    Directory.Delete(path);
                }
                finally
                {
                    client.Dispose();
                }

                ConfigLoadResult reloaded = TestSettingsFile.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal("rotated-refresh", reloaded.Config.GetRefreshToken());
                Assert.Equal(TokenScope, reloaded.Config.GrantedScopes);
            }
        }
    }
}
