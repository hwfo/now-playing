using Xunit;

namespace NowPlaying.Tests
{
    public sealed class TrayAppContextTests
    {
        [Fact]
        public void StartupShowsTheCardOnTheFirstRun()
        {
            var config = new AppConfig { FirstRunDone = false, PinWindow = false };

            Assert.True(TrayAppContext.ShouldShowCardAtStartup(config, false));
        }

        [Fact]
        public void StartupShowsAPinnedCardAfterSignIn()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = true };

            Assert.True(TrayAppContext.ShouldShowCardAtStartup(config, false));
        }

        [Fact]
        public void StartupShowsTheCardWhenItIsRequestedExplicitly()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = false };

            Assert.True(TrayAppContext.ShouldShowCardAtStartup(config, true));
        }

        [Fact]
        public void StartupLeavesAnUnpinnedCardHidden()
        {
            var config = new AppConfig { FirstRunDone = true, PinWindow = false };

            Assert.False(TrayAppContext.ShouldShowCardAtStartup(config, false));
        }
    }
}
