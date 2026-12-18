using System.ComponentModel.DataAnnotations;

namespace NowPlaying.Properties
{
    internal sealed class SpotifyOAuthOptions
    {
        internal const string SectionName = "SpotifyOAuth";
        internal static SpotifyOAuthOptions Defaults { get; } = AppDefaults.Get<SpotifyOAuthOptions>(SectionName);

        [Required, RegularExpression("[a-f0-9]{32}")]
        public string ClientId { get; init; }

        [Required, RegularExpression(@"http://127\.0\.0\.1:8765/callback")]
        public string RedirectUri { get; init; }
    }
}
