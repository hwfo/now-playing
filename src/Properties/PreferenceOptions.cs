using System.ComponentModel.DataAnnotations;

namespace NowPlaying.Properties
{
    internal sealed class PreferenceOptions
    {
        internal const string SectionName = "Preferences";
        internal const int MinWindowCoordinate = -32_768;
        internal const int MaxWindowCoordinate = 32_766;

        [Required(AllowEmptyStrings = true)]
        public string SpotifyClientId { get; init; } = string.Empty;

        [Required(AllowEmptyStrings = true)]
        public string RefreshTokenProtected { get; init; }

        [Required(AllowEmptyStrings = true)]
        public string GrantedScopes { get; init; }

        [Required, EnumDataType(typeof(MetadataSource))]
        public string SourcePreference { get; init; }

        public bool UseAlbumArtTrayIcon { get; init; }
        public bool LookUpReleaseYear { get; init; }
        public bool PinWindow { get; init; }

        [Range(0, 100)]
        public int Opacity { get; init; }

        public bool FirstRunDone { get; init; }

        [Range(MinWindowCoordinate, MaxWindowCoordinate)]
        public int? WindowX { get; init; }

        [Range(MinWindowCoordinate, MaxWindowCoordinate)]
        public int? WindowY { get; init; }
    }
}
