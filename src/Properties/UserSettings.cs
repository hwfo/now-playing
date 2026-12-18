using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using NowPlaying.Infrastructure.Diagnostics;

namespace NowPlaying.Properties
{
    internal sealed class UserSettings
    {
        private readonly string _path;

        public UserSettings() : this(UserSettingsFile.FilePath)
        {
        }

        internal UserSettings(string path) : this(AppDefaults.Preferences, path)
        {
        }

        internal UserSettings(PreferenceOptions options, string path)
        {
            _path = string.IsNullOrEmpty(path) ? UserSettingsFile.FilePath : path;
            SpotifyClientId = options.SpotifyClientId;
            RefreshTokenProtected = options.RefreshTokenProtected;
            GrantedScopes = options.GrantedScopes;
            SourcePreference = options.SourcePreference;
            UseAlbumArtTrayIcon = options.UseAlbumArtTrayIcon;
            LookUpReleaseYear = options.LookUpReleaseYear;
            PinWindow = options.PinWindow;
            Opacity = options.Opacity;
            FirstRunDone = options.FirstRunDone;
            WindowX = options.WindowX;
            WindowY = options.WindowY;
        }

        public string SpotifyClientId { get; set; }
        public string RefreshTokenProtected { get; set; }
        public string GrantedScopes { get; set; }
        public string SourcePreference { get; set; }
        public bool UseAlbumArtTrayIcon { get; set; }
        public bool LookUpReleaseYear { get; set; }
        public bool PinWindow { get; set; }
        public int Opacity { get; set; }
        public bool FirstRunDone { get; set; }
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }

        [JsonIgnore]
        public MetadataSource PreferredSource
        {
            get { return ParseSourcePreference(SourcePreference); }
            set { SourcePreference = value.ToString(); }
        }

        [JsonIgnore]
        public bool HasSpotifyConnection
        {
            get { return !string.IsNullOrEmpty(SpotifyClientId) && !string.IsNullOrEmpty(RefreshTokenProtected); }
        }

        internal static MetadataSource ParseSourcePreference(string value)
        {
            return Enum.TryParse(value, true, out MetadataSource parsed) && Enum.IsDefined(parsed)
                ? parsed
                : MetadataSource.Auto;
        }

        public bool ShouldUseSpotifyApi(bool spotifyConnected)
        {
            return spotifyConnected && PreferredSource != MetadataSource.Local;
        }

        public void Save()
        {
            TrySave();
        }

        internal void Save(string path)
        {
            TrySave(path);
        }

        public bool TrySave()
        {
            return TrySave(_path);
        }

        internal bool TrySave(string path)
        {
            return UserSettingsFile.TrySave(this, path);
        }

        public string GetRefreshToken()
        {
            if (string.IsNullOrEmpty(RefreshTokenProtected)) return null;
            try
            {
                byte[] encrypted = Convert.FromBase64String(RefreshTokenProtected);
                byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (Exception ex)
            {
                SafeFailureLog.Write(Serilog.Events.LogEventLevel.Warning, "Decrypting the Spotify refresh token", ex);
                return null;
            }
        }

        public void SetRefreshToken(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                RefreshTokenProtected = string.Empty;
                return;
            }

            byte[] plain = Encoding.UTF8.GetBytes(token);
            byte[] encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            RefreshTokenProtected = Convert.ToBase64String(encrypted);
        }

        public void ClearSpotifyConnection()
        {
            RefreshTokenProtected = string.Empty;
            SpotifyClientId = string.Empty;
            GrantedScopes = string.Empty;
        }
    }
}
