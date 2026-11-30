using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NowPlaying
{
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
        public bool UseAlbumArtTrayIcon { get; set; }
        public bool LookUpReleaseYear { get; set; }
        public bool PinWindow { get; set; }
        public int Transparency { get; set; }
        public bool FirstRunDone { get; set; }
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }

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
            UseAlbumArtTrayIcon = true;
            LookUpReleaseYear = true;
            PinWindow = false;
            Transparency = 10;
            FirstRunDone = false;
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
            try
            {
                if (!File.Exists(FilePath)) return new AppConfig();
                string json = File.ReadAllText(FilePath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded == null) return new AppConfig();
                if (loaded.SpotifyClientId == null) loaded.SpotifyClientId = string.Empty;
                if (loaded.RefreshTokenProtected == null) loaded.RefreshTokenProtected = string.Empty;
                if (loaded.GrantedScopes == null) loaded.GrantedScopes = string.Empty;
                loaded.Transparency = Math.Max(10, Math.Min(100, loaded.Transparency));
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Write("Could not read settings; using defaults.", ex);
                return new AppConfig();
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                string json = JsonSerializer.Serialize(this, JsonOptions);
                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, FilePath, true);
            }
            catch (Exception ex)
            {
                Log.Write("Could not save settings.", ex);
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
                Log.Write("Could not decrypt the Spotify refresh token.", ex);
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
                   "Log: " + Log.FilePath;
        }
    }
}
