using System.Drawing;
using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure connection-display decisions for task 012: the Settings status line, connect button
    /// label, Disconnect availability and client-ID synchronization rules. No form, network or
    /// settings file is involved; the strings for ReconnectReason match the task-010 messages.
    /// </summary>
    public sealed class ConnectionUiPolicyTests
    {
        private const string ExpiredReason =
            "Spotify login has expired or was revoked. Reconnect Spotify in Settings.";

        private const string ClientIdReason =
            "Spotify rejected this app's client ID. Check the Client ID in Settings and reconnect.";

        [Fact]
        public void Disconnected_ShowsNotConnectedAndOffersConnectOnly()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, false, false,
                false, MetadataSource.Auto);

            Assert.Equal("Not connected.", state.StatusText);
            Assert.Equal(Theme.Muted, state.StatusColor);
            Assert.Equal("Connect Spotify", state.ConnectButtonText);
            Assert.False(state.DisconnectEnabled);
            Assert.Equal(string.Empty, state.AccessibleDescription);
        }

        [Fact]
        public void ConnectedApi_ShowsWebAndPhoneAndEnablesDisconnect()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, false, true,
                false, MetadataSource.Auto);

            Assert.Equal("Connected \u00B7 web + phone", state.StatusText);
            Assert.Equal(Theme.Accent, state.StatusColor);
            Assert.Equal("Connect Spotify", state.ConnectButtonText);
            Assert.True(state.DisconnectEnabled);
            Assert.Equal(string.Empty, state.AccessibleDescription);
        }

        [Fact]
        public void ConnectedLocal_ShowsTheSelectedLocalSource()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, false, true,
                false, MetadataSource.Local);

            Assert.Equal("Connected \u00B7 local source selected", state.StatusText);
            Assert.Equal(Theme.Accent, state.StatusColor);
            Assert.True(state.DisconnectEnabled);
        }

        [Fact]
        public void ScopeReconnect_KeepsTheOldConnectionAndOffersReconnect()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, true, true,
                false, MetadataSource.Auto);

            Assert.Equal("Reconnect to grant the new permissions", state.StatusText);
            Assert.Equal(Theme.Warning, state.StatusColor);
            Assert.Equal("Reconnect Spotify", state.ConnectButtonText);
            Assert.True(state.DisconnectEnabled);
            Assert.Equal(string.Empty, state.AccessibleDescription);
        }

        [Theory]
        [InlineData(ExpiredReason, "Reconnect required \u00B7 login expired")]
        [InlineData(ClientIdReason, "Reconnect required \u00B7 check Client ID")]
        [InlineData("Spotify login was revoked.", "Reconnect required \u00B7 login expired")]
        [InlineData("Some future reason.", "Reconnect required.")]
        [InlineData(null, "Reconnect required.")]
        [InlineData("", "Reconnect required.")]
        public void ReconnectRequired_UsesConciseNonDisconnectWording(string reason, string expected)
        {
            Assert.Equal(expected, SettingsForm.ReconnectNoticeText(reason));
        }

        [Fact]
        public void ReconnectRequired_ShowsAuthFailureKeepsFullReasonAndDoesNotOfferDisconnect()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(true, ExpiredReason,
                false, false, false, MetadataSource.Auto);

            Assert.Equal("Reconnect required \u00B7 login expired", state.StatusText);
            Assert.Equal(Theme.Warning, state.StatusColor);
            Assert.Equal("Reconnect Spotify", state.ConnectButtonText);
            Assert.False(state.DisconnectEnabled);
            Assert.Equal(ExpiredReason, state.AccessibleDescription);
            Assert.DoesNotContain("Not connected", state.StatusText);
        }

        [Fact]
        public void ReconnectRequired_ClientIdReason_IsClassified()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(true, ClientIdReason,
                false, false, false, MetadataSource.Auto);

            Assert.Equal("Reconnect required \u00B7 check Client ID", state.StatusText);
            Assert.Equal(Theme.Warning, state.StatusColor);
            Assert.Equal("Reconnect Spotify", state.ConnectButtonText);
            Assert.Equal(ClientIdReason, state.AccessibleDescription);
        }

        [Fact]
        public void ReconnectRequired_WinsOverScopeAndRateLimit()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(true, ExpiredReason,
                true, true, true, MetadataSource.Auto);

            Assert.Equal("Reconnect required \u00B7 login expired", state.StatusText);
            Assert.Equal(Theme.Warning, state.StatusColor);
            Assert.Equal("Reconnect Spotify", state.ConnectButtonText);
            Assert.False(state.DisconnectEnabled);
        }

        [Fact]
        public void RateLimitedWhileConnected_ShowsTemporaryWarningAndKeepsDisconnect()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, false, true,
                true, MetadataSource.Auto);

            Assert.Equal("Connected \u00B7 Spotify is limiting requests", state.StatusText);
            Assert.Equal(Theme.Warning, state.StatusColor);
            Assert.Equal("Connect Spotify", state.ConnectButtonText);
            Assert.True(state.DisconnectEnabled);
        }

        [Fact]
        public void RateLimitedLocalSource_StillReportsTheTemporaryLimit()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, false, true,
                true, MetadataSource.Local);

            Assert.Equal("Connected \u00B7 Spotify is limiting requests", state.StatusText);
            Assert.Equal(Theme.Warning, state.StatusColor);
        }

        [Fact]
        public void ScopeReconnect_WinsOverRateLimit()
        {
            ConnectionUiState state = SettingsForm.DescribeConnectionUi(false, null, true, true,
                true, MetadataSource.Auto);

            Assert.Equal("Reconnect to grant the new permissions", state.StatusText);
            Assert.Equal("Reconnect Spotify", state.ConnectButtonText);
            Assert.True(state.DisconnectEnabled);
        }

        [Theory]
        [InlineData(false, false, "Connect Spotify")]
        [InlineData(true, false, "Reconnect Spotify")]
        [InlineData(false, true, "Reconnect Spotify")]
        [InlineData(true, true, "Reconnect Spotify")]
        public void ConnectButtonText_ReconnectsForAuthFailureOrMissingScopes(bool reconnectRequired,
            bool needsReconnect, string expected)
        {
            Assert.Equal(expected, SettingsForm.ConnectButtonText(reconnectRequired, needsReconnect));
        }

        [Theory]
        [InlineData(false, false, true)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, true, false)]
        public void ShouldClearClientId_OnlyWhenDisconnectedWithoutReconnectRequired(bool connected,
            bool reconnectRequired, bool expected)
        {
            Assert.Equal(expected, SettingsForm.ShouldClearClientId(connected, reconnectRequired));
        }

        [Theory]
        // No stored refresh token: a typed client ID is a safe convenience for the next login.
        [InlineData(null, "typed-client", "old-client", true)]
        [InlineData("", "typed-client", "old-client", true)]
        [InlineData("", "  typed-client  ", "old-client", true)]
        // A stored refresh token belongs to the stored client ID: only an unchanged edit persists.
        [InlineData("refresh-token", "client-id", "client-id", true)]
        [InlineData("refresh-token", "different-client", "client-id", false)]
        [InlineData("refresh-token", "", "client-id", false)]
        public void ShouldPersistTypedClientId_RejectsAnUnlinkedEditWhileConnected(string token,
            string typedClientId, string storedClientId, bool expected)
        {
            Assert.Equal(expected, SettingsForm.ShouldPersistTypedClientId(token, typedClientId,
                storedClientId));
        }

        [Fact]
        public void StatusColours_UseTheSharedDarkTheme()
        {
            Assert.Equal(Color.FromArgb(230, 190, 90), Theme.Warning);
            Assert.Equal(Theme.Warning, SettingsForm.DescribeConnectionUi(true, ExpiredReason,
                false, false, false, MetadataSource.Auto).StatusColor);
            Assert.Equal(Theme.Accent, SettingsForm.DescribeConnectionUi(false, null, false, true,
                false, MetadataSource.Auto).StatusColor);
            Assert.Equal(Theme.Muted, SettingsForm.DescribeConnectionUi(false, null, false, false,
                false, MetadataSource.Auto).StatusColor);
        }
    }
}
