using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure second-instance decisions for task 018. The real named mutex/event wiring is covered
    /// by the manual checklist in the task notes:
    /// - rapid double launch during startup: one tray icon, and the card/settings request is
    ///   delivered once the first process is ready;
    /// - launching while the first instance is exiting: the new process signals it, takes over
    ///   when the lock is released, and shows the card/settings (or reports a conflict), with no
    ///   silent "nothing happens";
    /// - launching while a diagnostic holds the mutex: the launch waits, then either starts once
    ///   the diagnostic finishes or reports the conflict after about five seconds.
    /// </summary>
    public sealed class SecondInstancePolicyTests
    {
        [Theory]
        [InlineData(true, true, 0, (int)SecondInstanceAction.BecomePrimary)]
        [InlineData(true, true, 5, (int)SecondInstanceAction.BecomePrimary)]
        [InlineData(false, true, 0, (int)SecondInstanceAction.BecomePrimary)]
        [InlineData(false, true, 5, (int)SecondInstanceAction.BecomePrimary)]
        [InlineData(true, false, 0, (int)SecondInstanceAction.ExitSignaled)]
        [InlineData(true, false, 5, (int)SecondInstanceAction.ExitSignaled)]
        [InlineData(false, false, 5, (int)SecondInstanceAction.Retry)]
        [InlineData(false, false, 1, (int)SecondInstanceAction.Retry)]
        [InlineData(false, false, 0, (int)SecondInstanceAction.GiveUp)]
        public void PlanAttempt_ChoosesSignalTakeoverRetryOrGiveUp(bool signalDelivered,
            bool mutexAcquired, int retriesRemaining, int expected)
        {
            Assert.Equal((SecondInstanceAction)expected,
                SecondInstancePolicy.PlanAttempt(signalDelivered, mutexAcquired, retriesRemaining));
        }

        [Fact]
        public void OwningTheMutexWinsOverASignalThatWasJustDelivered()
        {
            // A first instance shutting down can consume a just-delivered signal and release the
            // lock without acting on it. When the grace wait acquires the mutex, this process must
            // take over rather than exit believing the request was handled.
            Assert.Equal(SecondInstanceAction.BecomePrimary,
                SecondInstancePolicy.PlanAttempt(true, true, 0));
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
        public void AConflictExitsNonZero()
        {
            Assert.Equal(0, Program.ExitCodeSuccess);
            Assert.NotEqual(Program.ExitCodeSuccess, Program.ExitCodeInstanceBusy);
        }
    }
}
