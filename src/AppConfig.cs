using System;
using System.Globalization;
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

    internal enum ConfigLoadStatus
    {
        Loaded,
        FileMissing,
        Failed
    }

    internal sealed class ConfigLoadResult
    {
        public ConfigLoadResult(AppConfig config, ConfigLoadStatus status,
            string error = null, string backupPath = null)
        {
            Config = config;
            Status = status;
            Error = error;
            BackupPath = backupPath;
        }

        public AppConfig Config { get; }
        public ConfigLoadStatus Status { get; }

        // A short non-secret diagnostic (JSON path/line or IO exception type/message).
        public string Error { get; }

        // Where an unreadable file was copied, if preservation succeeded.
        public string BackupPath { get; }

        public bool Failed
        {
            get { return Status == ConfigLoadStatus.Failed; }
        }
    }

    internal sealed class AppConfig
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };
        // Serializes saves within the process while the unique temp names keep independent
        // processes (for example preview diagnostics next to the tray app) from colliding.
        private static readonly object SaveGate = new object();

        private readonly string _path;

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

        public AppConfig() : this(FilePath)
        {
        }

        // The path remembered here is the settings file this instance was loaded from (or the
        // default config location for a fresh instance). Save()/TrySave() use it, which also lets
        // tests exercise callers such as SettingsForm and SpotifyClient against a temp directory.
        internal AppConfig(string path)
        {
            _path = string.IsNullOrEmpty(path) ? FilePath : path;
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
            return LoadWithResult().Config;
        }

        internal static AppConfig Load(string path)
        {
            return LoadWithResult(path).Config;
        }

        // Load with an explicit outcome so startup code can tell a normal first run (file missing)
        // from an existing but unreadable/unparseable file. A failed load never changes the file;
        // when possible a copy is preserved beside it for recovery.
        internal static ConfigLoadResult LoadWithResult()
        {
            return LoadWithResult(FilePath);
        }

        internal static ConfigLoadResult LoadWithResult(string path)
        {
            var config = new AppConfig(path);
            try
            {
                if (!File.Exists(path))
                {
                    if (Directory.Exists(path))
                    {
                        const string message = "settings path is a directory";
                        Log.Warning("Could not read settings at {Path}: {Error}; using in-memory defaults",
                            path, message);
                        return new ConfigLoadResult(config, ConfigLoadStatus.Failed, message);
                    }
                    return new ConfigLoadResult(config, ConfigLoadStatus.FileMissing);
                }

                string json = File.ReadAllText(path, Encoding.UTF8);
                ReadSettings(config, json);
                return new ConfigLoadResult(config, ConfigLoadStatus.Loaded);
            }
            catch (Exception ex)
            {
                string error = DescribeLoadFailure(ex);
                string backup = TryPreserveCorruptFile(path);
                if (!string.IsNullOrEmpty(backup))
                {
                    Log.Warning(
                        "Could not read settings at {Path}: {Error}. Preserved a copy at {BackupPath}; using in-memory defaults",
                        path, error, backup);
                }
                else
                {
                    Log.Warning(
                        "Could not read settings at {Path}: {Error}. No copy could be preserved; using in-memory defaults",
                        path, error);
                }
                return new ConfigLoadResult(new AppConfig(path), ConfigLoadStatus.Failed, error, backup);
            }
        }

        // Per-field parsing keeps one malformed value from discarding the rest of the file. Only
        // unreadable files or structurally invalid JSON are treated as a failed load. Wrong-typed
        // security fields are ignored rather than coerced, so bad data cannot create a connection.
        private static void ReadSettings(AppConfig config, string json)
        {
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Settings root is not a JSON object.");
                }

                foreach (JsonProperty property in root.EnumerateObject())
                {
                    ApplyProperty(config, property);
                }
            }

            config.SourcePreference = config.PreferredSource.ToString();
            config.Opacity = Math.Max(0, Math.Min(100, config.Opacity));
        }

        private static void ApplyProperty(AppConfig config, JsonProperty property)
        {
            string name = property.Name;
            JsonElement value = property.Value;
            switch (name.ToLowerInvariant())
            {
                case "spotifyclientid":
                    config.SpotifyClientId = ReadStringField(value, config.SpotifyClientId, name);
                    break;
                case "refreshtokenprotected":
                    config.RefreshTokenProtected = ReadStringField(value, config.RefreshTokenProtected, name);
                    break;
                case "grantedscopes":
                    config.GrantedScopes = ReadStringField(value, config.GrantedScopes, name);
                    break;
                case "sourcepreference":
                    config.SourcePreference = ReadStringField(value, config.SourcePreference, name);
                    break;
                case "usealbumarttrayicon":
                    config.UseAlbumArtTrayIcon = ReadBoolField(value, config.UseAlbumArtTrayIcon, name);
                    break;
                case "lookupreleaseyear":
                    config.LookUpReleaseYear = ReadBoolField(value, config.LookUpReleaseYear, name);
                    break;
                case "pinwindow":
                    config.PinWindow = ReadBoolField(value, config.PinWindow, name);
                    break;
                case "opacity":
                    config.Opacity = ReadIntField(value, config.Opacity, name);
                    break;
                case "firstrundone":
                    config.FirstRunDone = ReadBoolField(value, config.FirstRunDone, name);
                    break;
                case "windowx":
                    config.WindowX = ReadNullableIntField(value, name);
                    break;
                case "windowy":
                    config.WindowY = ReadNullableIntField(value, name);
                    break;
            }
        }

        // Wrong-typed string fields (for example a numeric client id or token) are ignored rather
        // than converted to text: coercing them could fabricate a connection from bad data.
        private static string ReadStringField(JsonElement value, string fallback, string name)
        {
            if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? fallback;
            if (value.ValueKind == JsonValueKind.Null) return fallback;
            Log.Warning("Ignoring invalid value for settings field {Field}", name);
            return fallback;
        }

        private static bool ReadBoolField(JsonElement value, bool fallback, string name)
        {
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
            if (value.ValueKind == JsonValueKind.String)
            {
                bool parsed;
                if (bool.TryParse(value.GetString(), out parsed)) return parsed;
            }
            if (value.ValueKind != JsonValueKind.Null)
            {
                Log.Warning("Ignoring invalid value for settings field {Field}", name);
            }
            return fallback;
        }

        private static int ReadIntField(JsonElement value, int fallback, string name)
        {
            int number;
            if (TryReadInt(value, out number)) return number;
            if (value.ValueKind != JsonValueKind.Null)
            {
                Log.Warning("Ignoring invalid value for settings field {Field}", name);
            }
            return fallback;
        }

        private static int? ReadNullableIntField(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            int number;
            if (TryReadInt(value, out number)) return number;
            Log.Warning("Ignoring invalid value for settings field {Field}", name);
            return null;
        }

        private static bool TryReadInt(JsonElement value, out int number)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number)) return true;
            if (value.ValueKind == JsonValueKind.String &&
                int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                return true;
            }
            number = 0;
            return false;
        }

        // Exceptions can carry JSON snippets or file contents. Keep the diagnostic to a JSON path
        // and line number for parse errors and to the exception type/message for IO errors; never
        // log configuration values, so no token or protected blob can leak through this path.
        private static string DescribeLoadFailure(Exception ex)
        {
            JsonException json = ex as JsonException;
            if (json != null)
            {
                string propertyPath = string.IsNullOrEmpty(json.Path) ? "$" : json.Path;
                long? line = json.LineNumber;
                return "invalid JSON at " + propertyPath +
                       (line.HasValue ? " line " + line.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
            }
            return ex.GetType().Name + ": " + ex.Message;
        }

        private static string TryPreserveCorruptFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string candidate = path + ".corrupt-" + stamp;
                int suffix = 2;
                while (File.Exists(candidate))
                {
                    candidate = path + ".corrupt-" + stamp + "-" +
                                suffix.ToString(CultureInfo.InvariantCulture);
                    suffix++;
                }
                File.Copy(path, candidate, false);
                return candidate;
            }
            catch (Exception ex)
            {
                Log.Warning("Could not preserve the unreadable settings file at {Path} ({ExceptionType})",
                    path, ex.GetType().Name);
                return null;
            }
        }

        public void Save()
        {
            TrySave(_path);
        }

        internal void Save(string path)
        {
            TrySave(path);
        }

        // Returns whether the settings were written. Save()/Save(path) remain as void wrappers for
        // callers that cannot act on a result, while UI and connection code can report failure.
        public bool TrySave()
        {
            return TrySave(_path);
        }

        internal bool TrySave(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                Log.Error("Could not save settings: no settings path is available");
                return false;
            }

            // A unique temp file per attempt lets concurrent writers (for example a diagnostic
            // mode next to the tray app) finish without swapping each other's partial file. It
            // also means a stale legacy ".tmp" path cannot block later writes.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            lock (SaveGate)
            {
                try
                {
                    string directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    string json = JsonSerializer.Serialize(this, JsonOptions);
                    File.WriteAllText(temp, json, new UTF8Encoding(false));
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            File.Move(temp, path, true);
                            break;
                        }
                        catch (IOException) when (attempt < 2)
                        {
                            System.Threading.Thread.Sleep(25 * (attempt + 1));
                        }
                        catch (UnauthorizedAccessException) when (attempt < 2)
                        {
                            System.Threading.Thread.Sleep(25 * (attempt + 1));
                        }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (File.Exists(temp)) File.Delete(temp);
                    }
                    catch (Exception cleanup)
                    {
                        Log.Warning("Could not remove the temporary settings file {TempPath} ({ExceptionType})",
                            temp, cleanup.GetType().Name);
                    }
                    Log.Error(ex, "Could not save settings to {Path}", path);
                    return false;
                }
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
    }
}
