using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using NowPlaying.Presentation.Tray;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure shutdown-order/lifecycle decisions for task 011. TrayAppContext itself needs a real
    /// tray icon, timer and desktop message loop, so the cleanup gate, callback-suppression
    /// decision, card-suppression rule and ordered per-step runner are exercised here.
    /// Cache persistence is covered separately by MediaCacheTests.
    ///
    /// Manual smoke matrix (requires a real tray/desktop; not automated):
    /// - normal Exit from the tray with no dialogs open;
    /// - Settings open -> tray Exit (dialog closes, no prompt, clean log, no zombie process);
    /// - About open -> tray Exit (same, and tray double-click does not steal focus while open);
    /// - Exit while a poll or like/playlist/transport action is in flight (no post-dispose UI);
    /// - Settings open with an unwritable config -> tray Exit closes without a save prompt;
    /// - Settings open -> tray double-click (card does not activate over the dialog).
    /// </summary>
    public sealed class ShutdownLifecycleTests
    {
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        public void SuppressesCallback_WhenShutdownOrCardDisposed(bool disposed, bool formDisposed,
            bool expected)
        {
            Assert.Equal(expected, TrayAppContext.SuppressesCallback(disposed, formDisposed));
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        public void ShouldSuppressCard_ForEitherModalDialog(bool settingsOpen, bool aboutOpen,
            bool expected)
        {
            Assert.Equal(expected, TrayAppContext.ShouldSuppressCard(settingsOpen, aboutOpen));
        }

        [Fact]
        public void ShutdownGate_OnlyTheFirstCallStartsCleanup()
        {
            var gate = new TrayAppContext.ShutdownGate();

            Assert.False(gate.HasEntered);
            Assert.True(gate.TryEnter());
            Assert.True(gate.HasEntered);
            Assert.False(gate.TryEnter());
            Assert.False(gate.TryEnter());
            Assert.True(gate.HasEntered);
        }

        [Fact]
        public void ShutdownGate_IsThreadSafe()
        {
            var gate = new TrayAppContext.ShutdownGate();
            int winners = 0;

            Parallel.For(0, 16, _ =>
            {
                if (gate.TryEnter()) Interlocked.Increment(ref winners);
            });

            Assert.Equal(1, winners);
            Assert.True(gate.HasEntered);
        }

        [Fact]
        public void ShutdownOrder_ClosesModalsAndStopsActivityBeforeDisposal()
        {
            string[] order = TrayAppContext.ShutdownStepOrder;

            Assert.Equal(order.Length, order.Distinct(StringComparer.Ordinal).Count());
            AssertBefore(order, "suppress-settings-dialog", "close-settings-dialog");
            AssertBefore(order, "close-settings-dialog", "stop-timer");
            AssertBefore(order, "close-about-dialog", "stop-timer");
            AssertBefore(order, "stop-timer", "unsubscribe-events");
            AssertBefore(order, "stop-timer", "cancel-year-lookup");
            AssertBefore(order, "cancel-year-lookup", "dispose-year-lookup");
            AssertBefore(order, "unsubscribe-events", "hide-notify-icon");
            AssertBefore(order, "unsubscribe-events", "dispose-spotify-client");
            AssertBefore(order, "unsubscribe-events", "dispose-tray-menu");
            AssertBefore(order, "hide-notify-icon", "dispose-notify-icon");
            AssertBefore(order, "dispose-notify-icon", "save-position");
            AssertBefore(order, "save-position", "dispose-form");
            AssertBefore(order, "dispose-form", "dispose-tray-menu");
            AssertBefore(order, "dispose-form", "dispose-spotify-client");
            AssertBefore(order, "dispose-form", "dispose-year-lookup");
            AssertBefore(order, "dispose-form", "dispose-tray-icons");
            AssertBefore(order, "dispose-year-lookup", "dispose-media-cache");
            AssertBefore(order, "dispose-tray-menu", "dispose-media-cache");
            AssertBefore(order, "dispose-spotify-client", "dispose-media-cache");
            AssertBefore(order, "dispose-tray-icons", "dispose-media-cache");
            Assert.Equal("dispose-media-cache", order[order.Length - 1]);
        }

        [Fact]
        public void RunCleanupSteps_RunsInOrderAndContinuesAfterAFailure()
        {
            string[] order = { "first", "fails", "last" };
            var calls = new List<string>();
            var errors = new List<string>();
            var steps = new Dictionary<string, Action>(StringComparer.Ordinal)
            {
                { "first", delegate { calls.Add("first"); } },
                {
                    "fails", delegate
                    {
                        calls.Add("fails");
                        throw new InvalidOperationException("boom");
                    }
                },
                { "last", delegate { calls.Add("last"); } },
                { "unlisted", delegate { calls.Add("unlisted"); } }
            };

            TrayAppContext.RunCleanupSteps(order, steps,
                delegate(string name, Exception ex) { errors.Add(name + ":" + ex.GetType().Name); });

            // The failing step does not skip the later steps, and steps not listed in the order
            // (for example a task-021 hook before it is wired) are not run.
            Assert.Equal(new[] { "first", "fails", "last" }, calls);
            Assert.Equal(new[] { "fails:InvalidOperationException" }, errors);
        }

        [Fact]
        public void RunCleanupSteps_IgnoresMissingAndNullStepsWithoutFailing()
        {
            string[] order = { "present", "missing", "blank" };
            int ran = 0;
            int errors = 0;
            var steps = new Dictionary<string, Action>(StringComparer.Ordinal)
            {
                { "present", delegate { ran++; } },
                { "blank", null }
            };

            TrayAppContext.RunCleanupSteps(order, steps,
                delegate { errors++; });

            Assert.Equal(1, ran);
            Assert.Equal(0, errors);
        }

        [Fact]
        public void RunCleanupSteps_FailingErrorReporterDoesNotSkipLaterSteps()
        {
            string[] order = { "fails", "last" };
            bool lastRan = false;
            var steps = new Dictionary<string, Action>(StringComparer.Ordinal)
            {
                { "fails", delegate { throw new InvalidOperationException("step failed"); } },
                { "last", delegate { lastRan = true; } }
            };

            TrayAppContext.RunCleanupSteps(order, steps,
                delegate { throw new InvalidOperationException("reporter failed"); });

            Assert.True(lastRan);
        }

        private static void AssertBefore(string[] order, string first, string second)
        {
            int firstIndex = Array.IndexOf(order, first);
            int secondIndex = Array.IndexOf(order, second);
            Assert.True(firstIndex >= 0, "Shutdown order is missing " + first);
            Assert.True(secondIndex >= 0, "Shutdown order is missing " + second);
            Assert.True(firstIndex < secondIndex,
                first + " must run before " + second);
        }
    }
}
