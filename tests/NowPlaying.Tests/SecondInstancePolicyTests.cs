using Xunit;
using NowPlaying.Application.Startup;
using NowPlaying.Hosting;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Covers retry limits and takeover decisions with literal attempt outcomes, not named
    /// mutexes or events. StartupArgumentTests covers parsing the launch intent.
    /// </summary>
    public sealed class SecondInstancePolicyTests
    {
        [Theory]
        [InlineData(true, true, 0, (int)SecondInstanceAction.BecomePrimary)]
        [InlineData(false, true, 0, (int)SecondInstanceAction.BecomePrimary)]
        [InlineData(true, false, 5, (int)SecondInstanceAction.ExitSignaled)]
        [InlineData(false, false, 1, (int)SecondInstanceAction.Retry)]
        [InlineData(false, false, 0, (int)SecondInstanceAction.GiveUp)]
        public void PlanAttempt_ChoosesSignalTakeoverRetryOrGiveUp(bool signalDelivered,
            bool mutexAcquired, int retriesRemaining, int expected)
        {
            Assert.Equal((SecondInstanceAction)expected,
                SecondInstancePolicy.PlanAttempt(signalDelivered, mutexAcquired, retriesRemaining));
        }

        [Theory]
        [InlineData(false, false, true)]
        [InlineData(true, false, true)]
        [InlineData(false, true, false)]
        [InlineData(true, true, true)]
        public void ShowOnStartAfterTakeover_PreservesTheSecondLaunchIntent(bool showRequested,
            bool settingsRequested, bool expected)
        {
            Assert.Equal(expected,
                SecondInstancePolicy.ShowOnStartAfterTakeover(showRequested, settingsRequested));
        }

        [Fact]
        public void RetryBudgetIsBoundedAndLongerThanTheOldFifteenAttemptWait()
        {
            Assert.True(SecondInstancePolicy.RetryDelayMs > 0);
            Assert.True(SecondInstancePolicy.MaxRetries > 0);
            Assert.Equal(SecondInstancePolicy.RetryDelayMs * SecondInstancePolicy.MaxRetries,
                SecondInstancePolicy.RetryWindowMs);
            Assert.True(SecondInstancePolicy.RetryWindowMs > 1500);
            Assert.True(SecondInstancePolicy.RetryWindowMs <= 30000);
            Assert.True(SecondInstancePolicy.SignalTakeoverGraceMs > 0);
        }

        [Fact]
        public void ExitCodesDistinguishSuccessFromAnInstanceConflict()
        {
            Assert.Equal(0, SingleInstance.ExitCodeSuccess);
            Assert.Equal(2, SingleInstance.ExitCodeInstanceBusy);
        }
    }
}
