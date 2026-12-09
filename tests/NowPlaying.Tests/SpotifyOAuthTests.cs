using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class SpotifyOAuthTests
    {
        [Fact]
        public void CreateCodeChallenge_MatchesRfc7636Vector()
        {
            const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
            const string expected = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

            Assert.Equal(expected, SpotifyClient.CreateCodeChallenge(verifier));
        }

        [Fact]
        public void CreateCodeVerifier_HasAcceptedLengthAndUrlSafeCharacters()
        {
            string verifier = SpotifyClient.CreateCodeVerifier();

            Assert.InRange(verifier.Length, 43, 128);
            Assert.Matches(new Regex("^[A-Za-z0-9_-]+$"), verifier);
        }

        [Fact]
        public void CreateCodeVerifier_ReturnsDifferentValues()
        {
            string first = SpotifyClient.CreateCodeVerifier();
            string second = SpotifyClient.CreateCodeVerifier();

            Assert.NotEqual(first, second);
        }

        [Fact]
        public void Base64Url_ReplacesUnsafeCharactersAndRemovesPadding()
        {
            Assert.Equal("-_8", SpotifyClient.Base64Url(new byte[] { 0xfb, 0xff }));
            Assert.Equal("AQID", SpotifyClient.Base64Url(new byte[] { 1, 2, 3 }));
        }

        [Fact]
        public void ParseQuery_DecodesValuesAndEmptyFields()
        {
            Dictionary<string, string> query =
                SpotifyClient.ParseQuery("?code=abc%2F123&state=xyz&empty=");

            Assert.Equal(3, query.Count);
            Assert.Equal("abc/123", query["code"]);
            Assert.Equal("xyz", query["state"]);
            Assert.Equal(string.Empty, query["empty"]);
        }

        [Theory]
        [InlineData("a=1&b=2", "a", "1")]
        [InlineData("?flag", "flag", "")]
        [InlineData("name=hello+world", "name", "hello world")]
        [InlineData("symbol=%E2%9C%93", "symbol", "\u2713")]
        [InlineData("?a=first&a=second", "a", "second")]
        public void ParseQuery_HandlesCommonForms(string input, string key, string expected)
        {
            Dictionary<string, string> query = SpotifyClient.ParseQuery(input);

            Assert.Equal(expected, query[key]);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("?")]
        [InlineData("&&")]
        public void ParseQuery_EmptyInputReturnsEmptyDictionary(string input)
        {
            Assert.Empty(SpotifyClient.ParseQuery(input));
        }

        [Fact]
        public void ParseQuery_KeepsQuestionMarkInsideValue()
        {
            Dictionary<string, string> query = SpotifyClient.ParseQuery("a=b?c");

            Assert.Equal("b?c", query["a"]);
        }

        [Fact]
        public void BuildAuthorizeUrl_ContainsPkceScopeAndStateParameters()
        {
            string url = SpotifyClient.BuildAuthorizeUrl("client123", "challenge123", "state123");

            Dictionary<string, string> query = SpotifyClient.ParseQuery(new Uri(url).Query);
            Assert.StartsWith("https://accounts.spotify.com/authorize?", url);
            Assert.Equal("client123", query["client_id"]);
            Assert.Equal("code", query["response_type"]);
            Assert.Equal(SpotifyClient.RedirectUri, query["redirect_uri"]);
            Assert.Equal("S256", query["code_challenge_method"]);
            Assert.Equal("challenge123", query["code_challenge"]);
            Assert.Equal("state123", query["state"]);
            Assert.Contains("user-read-currently-playing", query["scope"]);
            Assert.Contains("user-read-playback-state", query["scope"]);
            Assert.Contains("user-modify-playback-state", query["scope"]);
        }

        [Fact]
        public void BuildAuthorizeUrl_EncodesEveryDynamicValue()
        {
            string url = SpotifyClient.BuildAuthorizeUrl("client id", "challenge+value/with=", "state&value");

            Assert.Contains("client_id=client%20id", url);
            Assert.Contains("code_challenge=challenge%2Bvalue%2Fwith%3D", url);
            Assert.Contains("state=state%26value", url);
            Assert.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A8765%2Fcallback", url);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("short")]
        [InlineData("123456789012345")]
        public async Task ConnectAsync_RejectsMissingOrShortClientId(string clientId)
        {
            using (var client = new SpotifyClient(new AppConfig()))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.ConnectAsync(clientId));
            }
        }

        [Fact]
        public async Task ConnectAsync_RejectsOverlongClientId()
        {
            using (var client = new SpotifyClient(new AppConfig()))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.ConnectAsync(new string('a', 129)));
            }
        }

        [Fact]
        public void RedirectUri_MatchesSpotifyLoopbackCallback()
        {
            Assert.Equal("http://127.0.0.1:8765/callback", SpotifyClient.RedirectUri);
        }

        [Fact]
        public void ScopesIncludePlaybackControl()
        {
            string url = SpotifyClient.BuildAuthorizeUrl("client", "challenge", "state");
            string scope = SpotifyClient.ParseQuery(new Uri(url).Query)["scope"];

            string[] scopes = scope.Split(' ').ToArray();
            Assert.Contains("user-read-currently-playing", scopes);
            Assert.Contains("user-read-playback-state", scopes);
            Assert.Contains("user-modify-playback-state", scopes);
        }

        [Fact]
        public void ScopesIncludeLibraryAndPlaylistEditing()
        {
            string url = SpotifyClient.BuildAuthorizeUrl("client", "challenge", "state");
            string scope = SpotifyClient.ParseQuery(new Uri(url).Query)["scope"];

            string[] scopes = scope.Split(' ').ToArray();
            Assert.Contains("user-read-private", scopes);
            Assert.Contains("user-library-read", scopes);
            Assert.Contains("user-library-modify", scopes);
            Assert.Contains("playlist-read-private", scopes);
            Assert.Contains("playlist-modify-public", scopes);
            Assert.Contains("playlist-modify-private", scopes);
        }
    }
}
