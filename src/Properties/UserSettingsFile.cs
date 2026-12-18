using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Serilog;

namespace NowPlaying.Properties
{
    internal sealed class UserSettingsFile(string path)
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };
        private static readonly object SaveGate = new object();
        private ConfigLoadStatus _status;
        private string _error;
        private string _backupPath;

        internal static string DirectoryPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NowPlaying");

        internal static string FilePath => Path.Combine(DirectoryPath, "config.json");

        internal string SettingsPath { get; } = path;

        internal ConfigLoadResult GetResult(UserSettings settings)
        {
            return new ConfigLoadResult(settings, _status, _error, _backupPath);
        }

        internal IEnumerable<KeyValuePair<string, string>> ReadOverrides()
        {
            var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if ((File.GetAttributes(SettingsPath) & FileAttributes.Directory) != 0)
                {
                    _status = ConfigLoadStatus.Failed;
                    _error = "settings path is a directory";
                    Log.Warning("Could not read settings at {Path}: {Error}; using in-memory defaults",
                        SettingsPath, _error);
                    return overrides;
                }

                using var document = JsonDocument.Parse(File.ReadAllText(SettingsPath, Encoding.UTF8));
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Settings root is not a JSON object.");
                }

                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    AddOverride(overrides, property);
                }
                _status = ConfigLoadStatus.Loaded;
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                _status = ConfigLoadStatus.FileMissing;
            }
            catch (Exception ex)
            {
                overrides.Clear();
                _status = ConfigLoadStatus.Failed;
                _error = DescribeLoadFailure(ex);
                _backupPath = TryPreserveCorruptFile(SettingsPath);
                if (_backupPath != null)
                {
                    Log.Warning(
                        "Could not read settings at {Path}: {Error}. Preserved a copy at {BackupPath}; using in-memory defaults",
                        SettingsPath, _error, _backupPath);
                }
                else
                {
                    Log.Warning(
                        "Could not read settings at {Path}: {Error}. No copy could be preserved; using in-memory defaults",
                        SettingsPath, _error);
                }
            }
            return overrides;
        }

        private static void AddOverride(Dictionary<string, string> overrides, JsonProperty property)
        {
            string key = PreferenceOptions.SectionName + ":" + property.Name;
            JsonElement value = property.Value;
            switch (property.Name.ToLowerInvariant())
            {
                case "spotifyclientid":
                case "refreshtokenprotected":
                case "grantedscopes":
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        overrides[key] = value.GetString();
                        return;
                    }
                    break;
                case "sourcepreference":
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        overrides[key] = UserSettings.ParseSourcePreference(value.GetString()).ToString();
                        return;
                    }
                    break;
                case "usealbumarttrayicon":
                case "lookupreleaseyear":
                case "pinwindow":
                case "firstrundone":
                    if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        overrides[key] = value.GetBoolean().ToString();
                        return;
                    }
                    if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out bool flag))
                    {
                        overrides[key] = flag.ToString();
                        return;
                    }
                    break;
                case "windowx":
                case "windowy":
                case "opacity":
                    bool isOpacity = property.Name.Equals("opacity", StringComparison.OrdinalIgnoreCase);
                    if (TryReadInt(value, out int number) &&
                        (isOpacity || number is >= PreferenceOptions.MinWindowCoordinate and <= PreferenceOptions.MaxWindowCoordinate))
                    {
                        if (isOpacity) number = Math.Clamp(number, 0, 100);
                        overrides[key] = number.ToString(CultureInfo.InvariantCulture);
                        return;
                    }
                    if (!isOpacity)
                    {
                        overrides[key] = null;
                    }
                    break;
                default:
                    return;
            }

            if (value.ValueKind != JsonValueKind.Null)
            {
                Log.Warning("Ignoring invalid value for settings field {Field}", property.Name);
            }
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

        private static string DescribeLoadFailure(Exception ex)
        {
            return ex is JsonException json
                ? "invalid JSON" + (json.LineNumber is long line ? " line " + line.ToString(CultureInfo.InvariantCulture) : "")
                : ex.GetType().Name + ": " + ex.Message;
        }

        private static string TryPreserveCorruptFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string candidate = path + ".corrupt-" + stamp;
                int suffix = 2;
                while (File.Exists(candidate))
                {
                    candidate = path + ".corrupt-" + stamp + "-" + suffix.ToString(CultureInfo.InvariantCulture);
                    suffix++;
                }
                File.Copy(path, candidate, false);
                return candidate;
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not preserve the unreadable settings file at {Path}", path);
                return null;
            }
        }

        internal static bool TrySave(UserSettings settings, string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                Log.Error("Could not save settings: no settings path is available");
                return false;
            }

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
                    string json = JsonSerializer.Serialize(settings, JsonOptions);
                    File.WriteAllText(temp, json, new UTF8Encoding(false));
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            File.Move(temp, path, true);
                            break;
                        }
                        catch (Exception ex) when (attempt < 2 && (ex is IOException || ex is UnauthorizedAccessException))
                        {
                            Log.Warning(ex, "Could not replace the settings file at {Path} on attempt {Attempt}; retrying",
                                path, attempt + 1);
                            Thread.Sleep(25 * (attempt + 1));
                        }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }
                    catch (Exception cleanup)
                    {
                        Log.Warning(cleanup, "Could not remove the temporary settings file {TempPath}", temp);
                    }
                    Log.Error(ex, "Could not save settings to {Path}", path);
                    return false;
                }
            }
        }
    }
}
