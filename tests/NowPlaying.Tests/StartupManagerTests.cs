using System;
using Xunit;
using NowPlaying.Infrastructure.Windows;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure command and StartupApproved decisions for task 020. The real registry is never read or
    /// written by tests; the actual HKCU Run / StartupApproved behavior is a manual smoke test.
    /// </summary>
    public sealed class StartupManagerTests
    {
        private const string ExecutablePath = @"C:\Program Files\Now Playing\NowPlaying.exe";
        private const string ExpectedCommand = "\"C:\\Program Files\\Now Playing\\NowPlaying.exe\"";

        private static byte[] Approved(params byte[] prefix)
        {
            var bytes = new byte[12];
            for (int i = 0; i < prefix.Length && i < bytes.Length; i++) bytes[i] = prefix[i];
            return bytes;
        }

        [Fact]
        public void BuildStartupCommand_QuotesTheExecutablePath()
        {
            Assert.Equal(ExpectedCommand, StartupManager.BuildStartupCommand(ExecutablePath));
            Assert.Equal(string.Empty, StartupManager.BuildStartupCommand(null));
            Assert.Equal(string.Empty, StartupManager.BuildStartupCommand(string.Empty));
        }

        [Theory]
        [InlineData(ExpectedCommand, true)]
        [InlineData("\"c:\\program files\\now playing\\nowplaying.exe\"", true)]
        [InlineData("\"C:\\Other\\NowPlaying.exe\"", false)]
        [InlineData("C:\\Program Files\\Now Playing\\NowPlaying.exe", false)]
        [InlineData("\"C:\\Program Files\\Now Playing\\NowPlaying.exe\" --minimized", false)]
        [InlineData("\"C:\\Program Files\\Now Playing\\NowPlaying.exe\" ", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsExpectedStartupCommand_AcceptsOnlyTheQuotedCurrentExecutable(
            string storedCommand, bool expected)
        {
            Assert.Equal(expected, StartupManager.IsExpectedStartupCommand(storedCommand, ExecutablePath));
        }

        [Fact]
        public void IsExpectedStartupCommand_RejectsAMissingExecutablePath()
        {
            Assert.False(StartupManager.IsExpectedStartupCommand(ExpectedCommand, null));
            Assert.False(StartupManager.IsExpectedStartupCommand(ExpectedCommand, string.Empty));
        }

        [Fact]
        public void IsCurrentStartupRunValue_RejectsWrongRegistryKinds()
        {
            Assert.True(StartupManager.IsCurrentStartupRunValue(ExpectedCommand, ExecutablePath));
            Assert.False(StartupManager.IsCurrentStartupRunValue(42, ExecutablePath));
            Assert.False(StartupManager.IsCurrentStartupRunValue(Approved(0x02), ExecutablePath));
            Assert.False(StartupManager.IsCurrentStartupRunValue(null, ExecutablePath));
        }

        [Fact]
        public void IsStartupApprovedDisabled_UsesTheDisabledFlagByteAndTreatsMissingAsEnabled()
        {
            // Missing value: Windows has no disable record, so the Run entry is enabled.
            Assert.False(StartupManager.IsStartupApprovedDisabled(null));
            // Common Task Manager states: 0x02 enabled, 0x03 disabled.
            Assert.False(StartupManager.IsStartupApprovedDisabled(Approved(0x02)));
            Assert.True(StartupManager.IsStartupApprovedDisabled(Approved(0x03)));
            // The contract is the low bit: odd disabled, even enabled.
            Assert.True(StartupManager.IsStartupApprovedDisabled(Approved(0x01)));
            Assert.True(StartupManager.IsStartupApprovedDisabled(Approved(0x07)));
            Assert.False(StartupManager.IsStartupApprovedDisabled(Approved(0x06)));
            Assert.False(StartupManager.IsStartupApprovedDisabled(Approved(0x00)));
        }

        [Fact]
        public void IsStartupApprovedDisabled_TreatsMalformedOrUnexpectedValuesAsDisabled()
        {
            Assert.True(StartupManager.IsStartupApprovedDisabled(new byte[0]));
            Assert.True(StartupManager.IsStartupApprovedDisabled("disabled"));
            Assert.True(StartupManager.IsStartupApprovedDisabled(3));
        }

        [Fact]
        public void DecideStartupEnabled_CombinesTheRunCommandAndApprovedFlag()
        {
            Assert.True(StartupManager.DecideStartupEnabled(
                ExpectedCommand, null, ExecutablePath));
            Assert.True(StartupManager.DecideStartupEnabled(
                ExpectedCommand, Approved(0x02), ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                ExpectedCommand, Approved(0x03), ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                ExpectedCommand, Approved(0x07), ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                "\"C:\\Old\\NowPlaying.exe\"", null, ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                ExpectedCommand + " --minimized", null, ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                ExpectedCommand, "disabled", ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                ExpectedCommand, null, string.Empty));
            Assert.False(StartupManager.DecideStartupEnabled(
                null, null, ExecutablePath));
            Assert.False(StartupManager.DecideStartupEnabled(
                Approved(0x02), null, ExecutablePath));
        }
    }
}
