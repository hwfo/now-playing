using System.Net;
using Xunit;
using NowPlaying.Infrastructure.Spotify;

namespace NowPlaying.Tests
{
    public sealed class PlayerCommandOutcomeTests
    {
        [Fact]
        public void ClassifyPlayerCommand_AcceptsEverySuccessfulStatus()
        {
            Assert.Equal(PlayerCommandOutcome.Accepted, SpotifyClient.ClassifyPlayerCommand(HttpStatusCode.OK));
            Assert.Equal(PlayerCommandOutcome.Accepted, SpotifyClient.ClassifyPlayerCommand(HttpStatusCode.NoContent));
        }

        [Fact]
        public void ClassifyPlayerCommand_ReportsPremiumRequiredForForbidden()
        {
            Assert.Equal(PlayerCommandOutcome.PremiumRequired,
                SpotifyClient.ClassifyPlayerCommand(HttpStatusCode.Forbidden));
        }

        [Fact]
        public void ClassifyPlayerCommand_ReportsNoActiveDeviceForNotFound()
        {
            Assert.Equal(PlayerCommandOutcome.NoActiveDevice,
                SpotifyClient.ClassifyPlayerCommand(HttpStatusCode.NotFound));
        }

        [Fact]
        public void ClassifyPlayerCommand_ReportsRateLimitedForTooManyRequests()
        {
            Assert.Equal(PlayerCommandOutcome.RateLimited,
                SpotifyClient.ClassifyPlayerCommand((HttpStatusCode)429));
        }

        [Fact]
        public void ClassifyPlayerCommand_ReportsRejectedForOtherFailures()
        {
            Assert.Equal(PlayerCommandOutcome.Rejected,
                SpotifyClient.ClassifyPlayerCommand(HttpStatusCode.InternalServerError));
            Assert.Equal(PlayerCommandOutcome.Rejected,
                SpotifyClient.ClassifyPlayerCommand(HttpStatusCode.ServiceUnavailable));
        }
    }
}
