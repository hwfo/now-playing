using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    /// <summary>
    /// HTTP-level tests for the playlist listing, add/remove snapshot handling and the stub
    /// transport seam. No socket, Spotify account or real cache/settings file is involved.
    /// </summary>
    public sealed class SpotifyPlaylistHttpTests
    {
        private const string TokenJson =
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600}";

        private static UserSettings ConnectedConfig()
        {
            var config = new UserSettings
            {
                SpotifyClientId = SpotifyClient.ClientId,
                GrantedScopes = "playlist-read-private playlist-modify-public playlist-modify-private"
            };
            config.SetRefreshToken("refresh-token");
            return config;
        }

        private static StubTimeProvider Clock()
        {
            return new StubTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        private static string PlaylistPageJson(int page, int pageCount, int pageSize)
        {
            int start = page * pageSize;
            var builder = new StringBuilder();
            builder.Append("{\"next\":");
            if (page + 1 < pageCount)
            {
                builder.Append("\"https://api.spotify.com/v1/me/playlists?offset=")
                    .Append((page + 1) * pageSize)
                    .Append("&limit=")
                    .Append(pageSize)
                    .Append("\"");
            }
            else
            {
                builder.Append("null");
            }
            builder.Append(",\"items\":[");
            for (int i = 0; i < pageSize; i++)
            {
                if (i > 0) builder.Append(',');
                int index = start + i;
                builder.Append("{\"id\":\"playlist-").Append(index)
                    .Append("\",\"name\":\"Playlist ").Append(index.ToString("000"))
                    .Append("\",\"snapshot_id\":\"snap-").Append(index)
                    .Append("\",\"owner\":{\"id\":\"me\"},\"collaborative\":false}");
            }
            // A followed playlist is returned on every page and must be filtered on every page.
            builder.Append(",{\"id\":\"followed-").Append(page)
                .Append("\",\"name\":\"Followed\",\"snapshot_id\":\"snap-followed\",")
                .Append("\"owner\":{\"id\":\"someone\"},\"collaborative\":false}");
            builder.Append("]}");
            return builder.ToString();
        }

        private static string MinimalPageJson(int page)
        {
            return "{\"next\":\"https://api.spotify.com/v1/me/playlists?page=" + (page + 1) +
                   "\",\"items\":[{\"id\":\"p" + page + "\",\"name\":\"P\",\"snapshot_id\":\"s\","
                   + "\"owner\":{\"id\":\"me\"}}]}";
        }

        [Fact]
        public async Task GetEditablePlaylistsAsync_FollowsEveryPageBeyondTwoHundred()
        {
            const int pageSize = 50;
            const int pageCount = 5;
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"id\":\"me\"}");
            for (int page = 0; page < pageCount; page++)
            {
                handler.EnqueueJson(PlaylistPageJson(page, pageCount, pageSize));
            }

            List<PlaylistInfo> playlists;
            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                playlists = await client.GetEditablePlaylistsAsync();
            }

            Assert.NotNull(playlists);
            Assert.Equal(250, playlists.Count);
            Assert.Contains(playlists, playlist => playlist.Id == "playlist-0");
            Assert.Contains(playlists, playlist => playlist.Id == "playlist-249");
            Assert.DoesNotContain(playlists, playlist => playlist.Id.StartsWith("followed-"));

            IReadOnlyList<RecordedRequest> requests = handler.Requests;
            Assert.Equal(7, requests.Count);
            Assert.Equal("https://api.spotify.com/v1/me", requests[1].Url);
            Assert.Equal("https://api.spotify.com/v1/me/playlists?limit=50", requests[2].Url);
            Assert.Equal("https://api.spotify.com/v1/me/playlists?offset=50&limit=50", requests[3].Url);
            Assert.Equal("https://api.spotify.com/v1/me/playlists?offset=200&limit=50", requests[6].Url);
        }

        [Fact]
        public async Task GetEditablePlaylistsAsync_FailsInsteadOfReturningATruncatedList()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"id\":\"me\"}")
                .EnqueueJson(PlaylistPageJson(0, 2, 50))
                .Enqueue(HttpStatusCode.InternalServerError, "{}");

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.GetEditablePlaylistsAsync());
            }

            Assert.Equal(4, handler.Requests.Count);
        }

        [Fact]
        public async Task GetEditablePlaylistsAsync_FailsOnARepeatingNextLink()
        {
            const string loopingPage =
                "{\"next\":\"https://api.spotify.com/v1/me/playlists?limit=50\",\"items\":[]}";
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"id\":\"me\"}")
                .EnqueueJson(loopingPage);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.GetEditablePlaylistsAsync());
            }

            Assert.Equal(3, handler.Requests.Count);
        }

        [Fact]
        public async Task GetEditablePlaylistsAsync_FailsWhenThePageGuardIsExceeded()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .EnqueueJson("{\"id\":\"me\"}");
            for (int page = 0; page <= SpotifyClient.MaxPlaylistPages; page++)
            {
                handler.EnqueueJson(MinimalPageJson(page));
            }

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                Assert.Null(await client.GetEditablePlaylistsAsync());
            }

            // Token, /me and the maximum number of pages; the next page would exceed the guard.
            Assert.Equal(SpotifyClient.MaxPlaylistPages + 2, handler.Requests.Count);
        }

        [Fact]
        public async Task PlaylistMutation_WithoutSnapshotIdReturnsAcceptedWithEmptySnapshot()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .Enqueue(HttpStatusCode.Created, "{}")
                .Enqueue(HttpStatusCode.NoContent);

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                PlaylistMutationResult add = await client.AddTrackToPlaylistAsync("playlist-1", "track-123");
                PlaylistMutationResult remove = await client.RemoveTrackFromPlaylistAsync("playlist-1", "track-123");

                Assert.Equal(SpotifyActionOutcome.Accepted, add.Outcome);
                Assert.Equal(string.Empty, add.SnapshotId);
                Assert.Equal(SpotifyActionOutcome.Accepted, remove.Outcome);
                Assert.Equal(string.Empty, remove.SnapshotId);
            }
        }

        [Fact]
        public async Task PlaylistMutation_WithAMalformedBodyStillAcceptsTheChange()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .Enqueue(HttpStatusCode.Created, "not json");

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                PlaylistMutationResult add = await client.AddTrackToPlaylistAsync("playlist-1", "track-123");

                Assert.Equal(SpotifyActionOutcome.Accepted, add.Outcome);
                Assert.Equal(string.Empty, add.SnapshotId);
            }
        }

        [Fact]
        public async Task PlaylistMutation_WhenRejectedHasNoSnapshot()
        {
            var handler = new StubHttpMessageHandler()
                .EnqueueJson(TokenJson)
                .Enqueue(HttpStatusCode.Forbidden, "{\"error\":{\"status\":403}}");

            using (var client = new SpotifyClient(ConnectedConfig(), null, handler, Clock()))
            {
                PlaylistMutationResult add = await client.AddTrackToPlaylistAsync("playlist-1", "track-123");

                Assert.Equal(SpotifyActionOutcome.MissingPermission, add.Outcome);
                Assert.Equal(string.Empty, add.SnapshotId);
            }
        }
    }
}
