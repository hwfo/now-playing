using System;
using Xunit;
using NowPlaying.Application.Playback;

namespace NowPlaying.Tests
{
    public sealed class PollPolicyTests
    {
        [Theory]
        [InlineData(true, true, 5000)]
        [InlineData(true, false, 10000)]
        [InlineData(false, true, 1000)]
        [InlineData(false, false, 5000)]
        public void IntervalMs_KeepsTheApiOnFiveSecondsAndRunsTheLocalPathFaster(
            bool useApi, bool cardVisible, int expected)
        {
            Assert.Equal(expected, PollPolicy.IntervalMs(useApi, cardVisible));
        }

        [Theory]
        [InlineData(true, false, 299, 10000)]
        [InlineData(true, false, 300, 30000)]
        [InlineData(true, true, 300, 5000)]
        [InlineData(false, false, 300, 5000)]
        public void IntervalMs_SlowsOnlyTheHiddenApiPollAfterFiveIdleMinutes(
            bool useApi, bool cardVisible, int idleSeconds, int expected)
        {
            Assert.Equal(expected, PollPolicy.IntervalMs(useApi, cardVisible, TimeSpan.FromSeconds(idleSeconds)));
        }

        [Theory]
        [InlineData(true, 250.0, true)]
        [InlineData(true, 999.0, true)]
        [InlineData(true, 1000.0, false)]
        [InlineData(true, 4000.0, false)]
        [InlineData(false, 0.0, false)]
        [InlineData(false, 250.0, false)]
        public void SkipsEventPoll_ThrottlesOnlyTheApi(
            bool useApi, double sinceLastEventMs, bool expected)
        {
            Assert.Equal(expected, PollPolicy.SkipsEventPoll(useApi, sinceLastEventMs));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void QueuesFollowUp_CoalescesLocalEventsOnly(bool useApi, bool expected)
        {
            Assert.Equal(expected, PollPolicy.QueuesFollowUp(useApi));
        }
    }
}
