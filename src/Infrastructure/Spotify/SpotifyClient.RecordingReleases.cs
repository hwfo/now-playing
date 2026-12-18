using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NowPlaying.Core;

namespace NowPlaying.Infrastructure.Spotify
{
    internal sealed partial class SpotifyClient
    {
        internal async Task<string> GetRecordingCodeAsync(string trackId)
        {
            if (!IsConnected || IsRateLimited) return null;

            const string operation = "reading a Spotify track recording code";
            long requestEpoch = CaptureRateLimitEpoch();
            try
            {
                using HttpResponseMessage response = await SendAuthorizedAsync(HttpMethod.Get,
                    ApiEndpoint + "/tracks/" + Uri.EscapeDataString(trackId), operation);
                if (ClassifyAction(response, operation, requestEpoch) != SpotifyActionOutcome.Accepted) return null;
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                string code = ReadRecordingCode(document.RootElement);
                ResetWarnings(operation);
                return code;
            }
            catch (Exception ex)
            {
                WarnRequestFailure(operation, ex);
                return null;
            }
        }

        internal async Task<string[]> GetRecordingReleasesAsync(string trackId, string recordingCode)
        {
            if (!IsConnected || IsRateLimited) return null;
            if (string.IsNullOrEmpty(recordingCode)) return new[] { trackId };

            const string operation = "searching Spotify for releases of a recording";
            long requestEpoch = CaptureRateLimitEpoch();
            try
            {
                using HttpResponseMessage search = await SendAuthorizedAsync(HttpMethod.Get,
                    ApiEndpoint + "/search?type=track&limit=10&q=" + Uri.EscapeDataString("isrc:" + recordingCode), operation);
                if (ClassifyAction(search, operation, requestEpoch) != SpotifyActionOutcome.Accepted) return null;
                List<TrackInfo> releases = ParseSearchTracks(await search.Content.ReadAsStringAsync(), out bool valid);
                if (!valid)
                {
                    WarnMalformed(operation);
                    return null;
                }

                var ids = new List<string> { trackId };
                var seen = new HashSet<string>(StringComparer.Ordinal) { trackId };
                foreach (TrackInfo release in releases)
                {
                    if (string.Equals(recordingCode, release.RecordingCode, StringComparison.OrdinalIgnoreCase) &&
                        seen.Add(release.SpotifyId))
                    {
                        ids.Add(release.SpotifyId);
                    }
                }
                ResetWarnings(operation);
                return ids.ToArray();
            }
            catch (Exception ex)
            {
                WarnRequestFailure(operation, ex);
                return null;
            }
        }

        private static string ReadRecordingCode(JsonElement track)
        {
            string code = track.ValueKind == JsonValueKind.Object &&
                          track.TryGetProperty("external_ids", out JsonElement externalIds)
                ? ReadString(externalIds, "isrc")
                : string.Empty;
            if (code.Length != 12) return string.Empty;
            foreach (char character in code)
            {
                if (!char.IsAsciiLetterOrDigit(character)) return string.Empty;
            }
            return code.ToUpperInvariant();
        }
    }
}
