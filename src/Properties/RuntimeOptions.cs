using System;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using Serilog;

namespace NowPlaying.Properties
{
    internal sealed class RuntimeOptions
    {
        internal const string SectionName = "Runtime";
        internal static RuntimeOptions Defaults { get; } = AppDefaults.Get<RuntimeOptions>(SectionName);

        public StartupOptions Startup { get; init; }
        public PlaybackOptions Playback { get; init; }
        public TrayOptions Tray { get; init; }
        public MediaOptions Media { get; init; }
        public ReleaseYearOptions ReleaseYear { get; init; }
        public SpotifyOptions Spotify { get; init; }
        public LoggingOptions Logging { get; init; }
        public ThemeOptions Theme { get; init; }

        internal sealed class StartupOptions
        {
            [Range(1, 1000)]
            public int RetryDelayMs { get; init; }

            [Range(0, 60)]
            public int MaxRetries { get; init; }

            [Range(1, 10_000)]
            public int SignalTakeoverGraceMs { get; init; }

            [Range(1, 30_000)]
            public int ListenerJoinTimeoutMs { get; init; }
        }

        internal sealed class PlaybackOptions
        {
            [Range(1, 60_000)]
            public int ApiVisibleIntervalMs { get; init; }

            [Range(1, 60_000)]
            public int ApiHiddenIntervalMs { get; init; }

            [Range(1, 60_000)]
            public int ApiIdleIntervalMs { get; init; }

            [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
            public TimeSpan ApiIdleAfter { get; init; }

            [Range(1, 60_000)]
            public int LocalVisibleIntervalMs { get; init; }

            [Range(1, 60_000)]
            public int LocalHiddenIntervalMs { get; init; }

            [Range(1d, 60_000d)]
            public double ApiEventThrottleMs { get; init; }

            [Range(1d, 60_000d)]
            public double PrefetchWindowMs { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:00:05")]
            public TimeSpan SettleDelay { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:00:30")]
            public TimeSpan InitialRetryDelay { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:05:00")]
            public TimeSpan MaxRetryDelay { get; init; }

            [Range(typeof(TimeSpan), "00:00:00", "00:00:05")]
            public TimeSpan RateLimitBuffer { get; init; }

            [Range(0, 20)]
            public int MaxAutomaticAttempts { get; init; }
        }

        internal sealed class TrayOptions
        {
            [Range(1, 100)]
            public int MembershipPlaylistsPerRefresh { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:00:10")]
            public TimeSpan MembershipReadDelay { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:10:00")]
            public TimeSpan LikeRefreshInterval { get; init; }

            [Range(1, 2000)]
            public int DeactivationHideWindowMs { get; init; }
        }

        internal sealed class MediaOptions
        {
            [Range(1, 32 * 1024 * 1024)]
            public int MaxThumbnailBytes { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:00:30")]
            public TimeSpan ThumbnailInitialRetryDelay { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:05:00")]
            public TimeSpan ThumbnailMaxRetryDelay { get; init; }

            [Range(1, 256)]
            public int MaxTrackedThumbnailFailures { get; init; }

            [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
            public TimeSpan CacheLifetime { get; init; }
        }

        internal sealed class ReleaseYearOptions
        {
            [Range(1, 100)]
            public int MinPartialMatchLength { get; init; }

            [Range(0, 100)]
            public int ScoreTitleExact { get; init; }

            [Range(0, 100)]
            public int ScoreArtistExact { get; init; }

            [Range(0, 100)]
            public int ScoreAlbumExact { get; init; }

            [Range(1, 4096)]
            public int MaxCacheEntries { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:00:10")]
            public TimeSpan RequestSpacing { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "7.00:00:00")]
            public TimeSpan SuccessCacheLifetime { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "1.00:00:00")]
            public TimeSpan MissCacheLifetime { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "01:00:00")]
            public TimeSpan ErrorCacheLifetime { get; init; }
        }

        internal sealed class SpotifyOptions
        {
            [Range(1, 200)]
            public int MaxPlaylistPages { get; init; }

            [Range(1, 1000)]
            public int MaxPlaylistItemsPages { get; init; }

            [Range(1, 50)]
            public int PlaylistItemsPageSize { get; init; }

            [Range(1, 1440)]
            public int PlaylistMaxAgeMinutes { get; init; }

            [Range(1, 32 * 1024 * 1024)]
            public int MaxCoverBytes { get; init; }

            [Range(0, 10)]
            public int MaxCoverRedirects { get; init; }

            [Range(1, 1000)]
            public int MatchScoreThreshold { get; init; }

            [Range(0, 30_000)]
            public int MaxTrackDurationDifferenceMs { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:10:00")]
            public TimeSpan OAuthCallbackTimeout { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "00:00:30")]
            public TimeSpan OAuthConnectionTimeout { get; init; }

            [Range(1, 16 * 1024)]
            public int MaxCallbackRequestLineLength { get; init; }

            [Range(1, 64 * 1024)]
            public int MaxCallbackHeaderBytes { get; init; }

            [Range(1, 256)]
            public int MaxCallbackHeaderCount { get; init; }

            [Range(1, 3600)]
            public int InitialRateLimitBackoffSeconds { get; init; }

            [Range(1, 3600)]
            public int MaxRateLimitBackoffSeconds { get; init; }
        }

        internal sealed class LoggingOptions
        {
            [Required]
            public string FileNamePattern { get; init; }

            [EnumDataType(typeof(RollingInterval))]
            public RollingInterval DefaultRollingInterval { get; init; }

            [Range(typeof(long), "1", "104857600")]
            public long DefaultFileSizeLimitBytes { get; init; }

            public bool DefaultRollOnFileSizeLimit { get; init; }
            public bool DefaultShared { get; init; }

            [Range(1, 30)]
            public int RetainedFileCount { get; init; }

            [Required]
            public string OutputTemplate { get; init; }

            [Range(typeof(TimeSpan), "00:00:00.001", "01:00:00")]
            public TimeSpan ThrottleInterval { get; init; }

            [Range(1, 1024)]
            public int MaxTrackedKeys { get; init; }
        }

        internal sealed class ThemeOptions
        {
            public ColorOptions Colors { get; init; }
            public ThemeFontOptions Fonts { get; init; }

            [Required]
            public string FallbackFontFamily { get; init; }
        }

        internal sealed class ColorOptions
        {
            private const string HexColor = "#[0-9A-Fa-f]{6}";

            [Required, RegularExpression(HexColor)]
            public string Background { get; init; }
            [Required, RegularExpression(HexColor)]
            public string BackgroundTop { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Surface { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Border { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Text { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Muted { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Faint { get; init; }
            [Required, RegularExpression(HexColor)]
            public string OnAccent { get; init; }
            [Required, RegularExpression(HexColor)]
            public string StatusPlaying { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Warning { get; init; }
            [Required, RegularExpression(HexColor)]
            public string DisabledBorder { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Accent { get; init; }
            [Required, RegularExpression(HexColor)]
            public string AccentDim { get; init; }
            [Required, RegularExpression(HexColor)]
            public string Track { get; init; }
        }

        internal sealed class ThemeFontOptions
        {
            public FontOptions TitleFont { get; init; }
            public FontOptions ArtistFont { get; init; }
            public FontOptions BodyFont { get; init; }
            public FontOptions SmallFont { get; init; }
            public FontOptions TinyFont { get; init; }
            public FontOptions HeadingFont { get; init; }
            public FontOptions SectionFont { get; init; }
            public FontOptions IconFont { get; init; }
            public FontOptions SymbolFont { get; init; }
            public FontOptions BodyBoldFont { get; init; }
        }

        internal sealed class FontOptions
        {
            [Required]
            public string Family { get; init; }

            [Range(0.1, 144)]
            public float Size { get; init; }

            [EnumDataType(typeof(FontStyle))]
            public FontStyle Style { get; init; }
        }
    }
}
