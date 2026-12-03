using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace NowPlaying
{
    internal enum MetadataSource
    {
        Auto,
        Local
    }

    internal sealed class AppConfig
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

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

        public AppConfig()
        {
            SpotifyClientId = string.Empty;
            RefreshTokenProtected = string.Empty;
            GrantedScopes = string.Empty;
            SourcePreference = MetadataSource.Auto.ToString();
            UseAlbumArtTrayIcon = true;
            LookUpReleaseYear = true;
            PinWindow = false;
            Opacity = 90;
            FirstRunDone = false;
        }

        internal static MetadataSource ParseSourcePreference(string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                MetadataSource parsed;
                if (Enum.TryParse(value, true, out parsed) &&
                    Enum.IsDefined(typeof(MetadataSource), parsed))
                {
                    return parsed;
                }
            }
            return MetadataSource.Auto;
        }

        // The API is only usable while Spotify is connected. "Automatic" (the default)
        // follows the connection; "Local" ignores it. The stored default keeps existing
        // connected installs on the Web API after an upgrade.
        public bool ShouldUseSpotifyApi(bool spotifyConnected)
        {
            if (!spotifyConnected) return false;
            return PreferredSource != MetadataSource.Local;
        }

        public static string DirectoryPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NowPlaying"); }
        }

        public static string FilePath
        {
            get { return Path.Combine(DirectoryPath, "config.json"); }
        }

        public static AppConfig Load()
        {
            return Load(FilePath);
        }

        internal static AppConfig Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new AppConfig();
                string json = File.ReadAllText(path, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded == null) return new AppConfig();
                if (loaded.SpotifyClientId == null) loaded.SpotifyClientId = string.Empty;
                if (loaded.RefreshTokenProtected == null) loaded.RefreshTokenProtected = string.Empty;
                if (loaded.GrantedScopes == null) loaded.GrantedScopes = string.Empty;
                loaded.SourcePreference = loaded.PreferredSource.ToString();
                loaded.Opacity = Math.Max(0, Math.Min(100, loaded.Opacity));
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read settings; using defaults");
                return new AppConfig();
            }
        }

        public void Save()
        {
            Save(FilePath);
        }

        internal void Save(string path)
        {
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                string json = JsonSerializer.Serialize(this, JsonOptions);
                string temp = path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not save settings");
            }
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
                Log.Warning(ex, "Could not decrypt the Spotify refresh token");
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

        public static string ConfigSummary()
        {
            return "Settings: " + FilePath + Environment.NewLine +
                   "Logs: " + Logging.DirectoryPath;
        }
    }
}
