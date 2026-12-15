using System.Collections.Generic;
using System.IO;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class StartupPlanTests
    {
        [Fact]
        public void FirstRunShowsTheCardAndMarksFirstRunDone()
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = false };

            TrayAppContext.StartupPlan plan = TrayAppContext.PlanStartup(config, false);

            Assert.True(plan.ShowCard);
            Assert.True(plan.MarkFirstRunDone);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void FirstRunAlwaysShowsTheCardAndMarksItDoneOnce(bool pinned, bool showOnStart)
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = pinned };

            TrayAppContext.StartupPlan plan = TrayAppContext.PlanStartup(config, showOnStart);

            Assert.True(plan.ShowCard);
            Assert.True(plan.MarkFirstRunDone);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void ReturningLaunchShowsTheCardOnlyWhenPinnedOrRequested(bool pinned, bool showOnStart)
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = pinned };

            TrayAppContext.StartupPlan plan = TrayAppContext.PlanStartup(config, showOnStart);

            Assert.True(plan.ShowCard);
            Assert.False(plan.MarkFirstRunDone);
        }

        [Fact]
        public void ReturningUnpinnedLaunchStaysInTheTray()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = false };

            TrayAppContext.StartupPlan plan = TrayAppContext.PlanStartup(config, false);

            Assert.False(plan.ShowCard);
            Assert.False(plan.MarkFirstRunDone);
        }

        [Fact]
        public void MissingConfigNeverShowsTheCard()
        {
            TrayAppContext.StartupPlan plan = TrayAppContext.PlanStartup(null, true);

            Assert.False(plan.ShowCard);
            Assert.False(plan.MarkFirstRunDone);
        }

        // This is the ordering the constructor relies on. The old constructor order marked and
        // saved FirstRunDone before deciding whether to show the card, so the card was never
        // shown on first run and this test would fail if that order came back.
        [Fact]
        public void FirstRunShowsTheCardWhileTheFlagIsStillFalseAndSavesOnlyAfterward()
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = false };
            var events = new List<string>();
            bool firstRunDoneWhenShown = true;
            int saves = 0;

            bool shown = TrayAppContext.ApplyStartupPlan(config, false,
                delegate
                {
                    events.Add("show");
                    firstRunDoneWhenShown = config.FirstRunDone;
                },
                delegate
                {
                    events.Add("save");
                    saves++;
                });

            Assert.True(shown);
            Assert.False(firstRunDoneWhenShown);
            Assert.Equal(new[] { "show", "save" }, events);
            Assert.Equal(1, saves);
            Assert.True(config.FirstRunDone);
        }

        [Fact]
        public void FirstLaunchPersistsFirstRunDoneSoTheSecondLaunchStaysInTheTray()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                var firstLaunch = new AppConfig { FirstRunDone = false, PinWindow = false };
                bool shownOnFirstLaunch = false;

                TrayAppContext.ApplyStartupPlan(firstLaunch, false,
                    delegate { shownOnFirstLaunch = true; },
                    delegate { firstLaunch.Save(path); });

                Assert.True(shownOnFirstLaunch);
                AppConfig secondLaunch = AppConfig.Load(path);
                Assert.True(secondLaunch.FirstRunDone);

                bool shownOnSecondLaunch = false;
                int secondLaunchSaves = 0;
                bool shown = TrayAppContext.ApplyStartupPlan(secondLaunch, false,
                    delegate { shownOnSecondLaunch = true; },
                    delegate { secondLaunchSaves++; });

                Assert.False(shown);
                Assert.False(shownOnSecondLaunch);
                Assert.Equal(0, secondLaunchSaves);
            }
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void ReturningLaunchShowsTheCardWithoutSavingAgain(bool pinned, bool showOnStart)
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = pinned };
            var events = new List<string>();

            bool shown = TrayAppContext.ApplyStartupPlan(config, showOnStart,
                delegate { events.Add("show"); },
                delegate { events.Add("save"); });

            Assert.True(shown);
            Assert.Equal(new[] { "show" }, events);
            Assert.True(config.FirstRunDone);
        }

        [Fact]
        public void ReturningUnpinnedLaunchStaysHiddenWithoutSaving()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = false };
            var events = new List<string>();

            bool shown = TrayAppContext.ApplyStartupPlan(config, false,
                delegate { events.Add("show"); },
                delegate { events.Add("save"); });

            Assert.False(shown);
            Assert.Empty(events);
            Assert.True(config.FirstRunDone);
        }

        [Fact]
        public void MissingConfigDoesNotShowOrSave()
        {
            var events = new List<string>();

            bool shown = TrayAppContext.ApplyStartupPlan(null, true,
                delegate { events.Add("show"); },
                delegate { events.Add("save"); });

            Assert.False(shown);
            Assert.Empty(events);
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        public void FailedLoadNeverMarksFirstRunDoneAndOnlyShowsWhenRequested(
            bool showOnStart, bool pinned, bool expectedShow)
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = pinned };

            TrayAppContext.StartupPlan plan =
                TrayAppContext.PlanStartup(config, showOnStart, allowFirstRun: false);

            Assert.Equal(expectedShow, plan.ShowCard);
            Assert.False(plan.MarkFirstRunDone);
            Assert.False(config.FirstRunDone);
        }

        [Fact]
        public void FailedLoadApplyStartupPlanNeitherShowsNorSavesTheFirstRunFlag()
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = false };
            var events = new List<string>();

            bool shown = TrayAppContext.ApplyStartupPlan(config, false,
                delegate { events.Add("show"); },
                delegate { events.Add("save"); },
                allowFirstRun: false);

            Assert.False(shown);
            Assert.Empty(events);
            Assert.False(config.FirstRunDone);
        }

        // Chosen first-run save-failure behavior: keep FirstRunDone=true in memory (and log/warn
        // in TrayAppContext) so any later successful save persists it. If the app exits first, the
        // next launch retries the first-run save.
        [Fact]
        public void FirstRunSaveFailureKeepsTheFlagInMemoryAndALaterSavePersistsIt()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path); // make saving to path fail until it is removed
                var config = new AppConfig { FirstRunDone = false, PinWindow = false };
                bool shown = false;
                bool saved = true;

                TrayAppContext.ApplyStartupPlan(config, false,
                    delegate { shown = true; },
                    delegate { saved = config.TrySave(path); });

                Assert.True(shown);
                Assert.False(saved);
                Assert.True(config.FirstRunDone);

                Directory.Delete(path);
                Assert.True(config.TrySave(path));
                Assert.True(AppConfig.Load(path).FirstRunDone);
            }
        }
    }
}
