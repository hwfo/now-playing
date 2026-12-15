using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class AppConfigTests
    {
        [Fact]
        public void NewConfig_HasDocumentedDefaults()
        {
            var config = new AppConfig();

            Assert.Equal(string.Empty, config.SpotifyClientId);
            Assert.Equal(string.Empty, config.RefreshTokenProtected);
            Assert.Equal(string.Empty, config.GrantedScopes);
            Assert.Equal(MetadataSource.Auto, config.PreferredSource);
            Assert.True(config.UseAlbumArtTrayIcon);
            Assert.True(config.LookUpReleaseYear);
            Assert.False(config.PinWindow);
            Assert.Equal(90, config.Opacity);
            Assert.False(config.FirstRunDone);
            Assert.Null(config.WindowX);
            Assert.Null(config.WindowY);
            Assert.False(config.HasSpotifyConnection);
        }

        [Fact]
        public void Paths_AreUnderThePerUserApplicationDataFolder()
        {
            Assert.EndsWith(Path.Combine("NowPlaying", "config.json"), AppConfig.FilePath);
            Assert.Equal(Path.GetDirectoryName(AppConfig.FilePath), AppConfig.DirectoryPath);
        }

        [Fact]
        public void Load_WhenFileDoesNotExistReturnsDefaults()
        {
            using (var temp = new TempDirectory())
            {
                AppConfig config = AppConfig.Load(temp.File("missing.json"));

                Assert.True(config.UseAlbumArtTrayIcon);
                Assert.True(config.LookUpReleaseYear);
                Assert.Equal(90, config.Opacity);
                Assert.Equal(string.Empty, config.SpotifyClientId);
            }
        }

        [Fact]
        public void SaveAndLoad_RoundTripsAllSettings()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                var original = new AppConfig
                {
                    SpotifyClientId = "client-id",
                    RefreshTokenProtected = "protected-token",
                    GrantedScopes = "scope-one scope-two",
                    PreferredSource = MetadataSource.Local,
                    UseAlbumArtTrayIcon = false,
                    LookUpReleaseYear = false,
                    PinWindow = true,
                    Opacity = 73,
                    FirstRunDone = true,
                    WindowX = 120,
                    WindowY = 340
                };

                original.Save(path);
                AppConfig loaded = AppConfig.Load(path);

                Assert.Equal(original.SpotifyClientId, loaded.SpotifyClientId);
                Assert.Equal(original.RefreshTokenProtected, loaded.RefreshTokenProtected);
                Assert.Equal(original.GrantedScopes, loaded.GrantedScopes);
                Assert.Equal(MetadataSource.Local, loaded.PreferredSource);
                Assert.Equal(original.UseAlbumArtTrayIcon, loaded.UseAlbumArtTrayIcon);
                Assert.Equal(original.LookUpReleaseYear, loaded.LookUpReleaseYear);
                Assert.Equal(original.PinWindow, loaded.PinWindow);
                Assert.Equal(original.Opacity, loaded.Opacity);
                Assert.Equal(original.FirstRunDone, loaded.FirstRunDone);
                Assert.Equal(original.WindowX, loaded.WindowX);
                Assert.Equal(original.WindowY, loaded.WindowY);
            }
        }

        [Fact]
        public void Save_CreatesMissingDirectory()
        {
            using (var temp = new TempDirectory())
            {
                string path = Path.Combine(temp.Path, "nested", "folder", "config.json");

                new AppConfig().Save(path);

                Assert.True(File.Exists(path));
            }
        }

        [Fact]
        public void Save_WritesUtf8WithoutByteOrderMark()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");

                new AppConfig().Save(path);
                byte[] bytes = File.ReadAllBytes(path);

                Assert.True(bytes.Length > 3);
                Assert.False(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            }
        }

        [Fact]
        public void Save_DoesNotPersistComputedConnectionFlag()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                new AppConfig
                {
                    SpotifyClientId = "client",
                    RefreshTokenProtected = "token"
                }.Save(path);

                string json = File.ReadAllText(path);

                Assert.DoesNotContain("HasSpotifyConnection", json);
                Assert.DoesNotContain("PreferredSource", json);
                Assert.Contains("SpotifyClientId", json);
                Assert.Contains("SourcePreference", json);
            }
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, 0)]
        [InlineData(5, 5)]
        [InlineData(55, 55)]
        [InlineData(100, 100)]
        [InlineData(101, 100)]
        [InlineData(500, 100)]
        public void Load_ClampsOpacity(int stored, int expected)
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, "{\"Opacity\":" + stored + "}");

                AppConfig config = AppConfig.Load(path);

                Assert.Equal(expected, config.Opacity);
            }
        }

        [Fact]
        public void Load_IgnoresLegacyTransparencyKey()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, "{\"Transparency\":10}");

                Assert.Equal(90, AppConfig.Load(path).Opacity);
            }
        }

        [Fact]
        public void Load_WithoutSourcePreferenceKeepsUsingTheConnectedApi()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path,
                    "{\"SpotifyClientId\":\"client\",\"RefreshTokenProtected\":\"token\"}");

                AppConfig config = AppConfig.Load(path);

                Assert.Equal(MetadataSource.Auto, config.PreferredSource);
                Assert.True(config.ShouldUseSpotifyApi(config.HasSpotifyConnection));
            }
        }

        [Theory]
        [InlineData("\"Local\"", "Local")]
        [InlineData("\"local\"", "Local")]
        [InlineData("\"Auto\"", "Auto")]
        [InlineData("\"SpotifyApi\"", "Auto")]
        [InlineData("\"unknown\"", "Auto")]
        [InlineData("null", "Auto")]
        [InlineData("42", "Auto")]
        public void Load_NormalizesSourcePreference(string jsonValue, string expected)
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, "{\"SourcePreference\":" + jsonValue + "}");

                AppConfig config = AppConfig.Load(path);

                Assert.Equal(expected, config.SourcePreference);
                Assert.Equal(expected, config.PreferredSource.ToString());
            }
        }

        [Theory]
        [InlineData(0, true, true)]
        [InlineData(0, false, false)]
        [InlineData(1, true, false)]
        [InlineData(1, false, false)]
        public void ShouldUseSpotifyApi_ResolvesTheSourceAgainstTheConnection(
            int preference, bool connected, bool expected)
        {
            var config = new AppConfig { PreferredSource = (MetadataSource)preference };

            Assert.Equal(expected, config.ShouldUseSpotifyApi(connected));
        }

        [Fact]
        public void ChoosingTheLocalSource_DoesNotClearTheSpotifyConnection()
        {
            var config = new AppConfig
            {
                SpotifyClientId = "client",
                RefreshTokenProtected = "token",
                PreferredSource = MetadataSource.Local
            };

            Assert.True(config.HasSpotifyConnection);
            Assert.False(config.ShouldUseSpotifyApi(true));
        }

        [Fact]
        public void ClearSpotifyConnection_KeepsTheChosenSource()
        {
            var config = new AppConfig
            {
                SpotifyClientId = "client",
                RefreshTokenProtected = "token",
                PreferredSource = MetadataSource.Local
            };

            config.ClearSpotifyConnection();

            Assert.Equal(MetadataSource.Local, config.PreferredSource);
        }

        [Fact]
        public void Load_IsCaseInsensitiveAndNormalizesNullStrings()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path,
                    "{\"spotifyClientId\":null,\"refreshTokenProtected\":null," +
                    "\"grantedScopes\":null,\"useAlbumArtTrayIcon\":false,\"opacity\":42}");

                AppConfig config = AppConfig.Load(path);

                Assert.Equal(string.Empty, config.SpotifyClientId);
                Assert.Equal(string.Empty, config.RefreshTokenProtected);
                Assert.Equal(string.Empty, config.GrantedScopes);
                Assert.False(config.UseAlbumArtTrayIcon);
                Assert.Equal(42, config.Opacity);
            }
        }

        [Fact]
        public void Load_IgnoresUnknownProperties()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, "{\"Opacity\":30,\"UnknownProperty\":\"value\"}");

                Assert.Equal(30, AppConfig.Load(path).Opacity);
            }
        }

        [Fact]
        public void HasSpotifyConnection_RequiresBothCredentials()
        {
            Assert.False(new AppConfig { SpotifyClientId = "client" }.HasSpotifyConnection);
            Assert.False(new AppConfig { RefreshTokenProtected = "token" }.HasSpotifyConnection);
            Assert.True(new AppConfig
            {
                SpotifyClientId = "client",
                RefreshTokenProtected = "token"
            }.HasSpotifyConnection);
        }

        [Fact]
        public void SetAndGetRefreshToken_RoundTripsThroughDpapi()
        {
            var config = new AppConfig();

            config.SetRefreshToken("refresh-token-value");

            Assert.NotEqual("refresh-token-value", config.RefreshTokenProtected);
            Assert.NotEmpty(config.RefreshTokenProtected);
            Assert.Equal("refresh-token-value", config.GetRefreshToken());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void SetRefreshToken_WithEmptyValueClearsToken(string token)
        {
            var config = new AppConfig { RefreshTokenProtected = "existing" };

            config.SetRefreshToken(token);

            Assert.Equal(string.Empty, config.RefreshTokenProtected);
            Assert.Null(config.GetRefreshToken());
        }

        [Fact]
        public void ClearSpotifyConnection_RemovesCredentialsAndScopes()
        {
            var config = new AppConfig
            {
                SpotifyClientId = "client",
                RefreshTokenProtected = "token",
                GrantedScopes = "scope"
            };

            config.ClearSpotifyConnection();

            Assert.Equal(string.Empty, config.SpotifyClientId);
            Assert.Equal(string.Empty, config.RefreshTokenProtected);
            Assert.Equal(string.Empty, config.GrantedScopes);
            Assert.False(config.HasSpotifyConnection);
        }

        [Fact]
        public void Load_ReadsUtf8JsonWithBom()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, "{\"Opacity\":25}", new UTF8Encoding(true));

                Assert.Equal(25, AppConfig.Load(path).Opacity);
            }
        }

        [Fact]
        public void LoadWithResult_WhenFileDoesNotExist_ReportsFileMissingWithDefaults()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("missing.json");

                ConfigLoadResult result = AppConfig.LoadWithResult(path);

                Assert.Equal(ConfigLoadStatus.FileMissing, result.Status);
                Assert.False(result.Failed);
                Assert.Null(result.Error);
                Assert.Null(result.BackupPath);
                Assert.True(result.Config.UseAlbumArtTrayIcon);
                Assert.Equal(90, result.Config.Opacity);
                Assert.False(result.Config.FirstRunDone);
                Assert.Empty(Directory.GetFiles(temp.Path, "missing.json.corrupt-*"));
            }
        }

        [Fact]
        public void LoadWithResult_WhenConfigIsValid_ReportsLoaded()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path,
                    "{\"SpotifyClientId\":\"client\",\"RefreshTokenProtected\":\"protected-token\"," +
                    "\"Opacity\":73,\"FirstRunDone\":true}");

                ConfigLoadResult result = AppConfig.LoadWithResult(path);

                Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
                Assert.False(result.Failed);
                Assert.Null(result.Error);
                Assert.Null(result.BackupPath);
                Assert.Equal("client", result.Config.SpotifyClientId);
                Assert.Equal("protected-token", result.Config.RefreshTokenProtected);
                Assert.Equal(73, result.Config.Opacity);
                Assert.True(result.Config.FirstRunDone);
            }
        }

        [Fact]
        public void LoadWithResult_WhenJsonIsCorrupt_PreservesTheFileAndReportsFailed()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                const string corrupt =
                    "{\"SpotifyClientId\":\"client-id\",\"RefreshTokenProtected\":\"protected-token\"," +
                    "\"PinWindow\":true,\"Opacity\":";
                File.WriteAllText(path, corrupt);

                ConfigLoadResult result = AppConfig.LoadWithResult(path);

                Assert.Equal(ConfigLoadStatus.Failed, result.Status);
                Assert.True(result.Failed);
                Assert.False(string.IsNullOrEmpty(result.Error));
                Assert.DoesNotContain("protected-token", result.Error);
                Assert.DoesNotContain("client-id", result.Error);
                Assert.False(result.Config.HasSpotifyConnection);
                Assert.False(result.Config.FirstRunDone);
                Assert.Equal(90, result.Config.Opacity);

                // The original bad file is untouched and a copy is kept beside it.
                Assert.Equal(corrupt, File.ReadAllText(path));
                string backup = Assert.Single(Directory.GetFiles(temp.Path, "config.json.corrupt-*"));
                Assert.Equal(corrupt, File.ReadAllText(backup));
                Assert.Equal(backup, result.BackupPath);
                Assert.False(AppConfig.Load(path).HasSpotifyConnection);
                Assert.Equal(corrupt, File.ReadAllText(path));
            }
        }

        [Fact]
        public void LoadWithResult_WhenFileIsLocked_ReportsFailedAndLeavesItUntouched()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                const string json = "{\"Opacity\":25}";
                File.WriteAllText(path, json);

                ConfigLoadResult result;
                using (var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    result = AppConfig.LoadWithResult(path);
                }

                Assert.Equal(ConfigLoadStatus.Failed, result.Status);
                Assert.False(result.Config.HasSpotifyConnection);
                Assert.Equal(90, result.Config.Opacity);
                Assert.Equal(json, File.ReadAllText(path));
            }
        }

        [Fact]
        public void LoadWithResult_WhenPathIsADirectory_ReportsFailedWithoutRemovingIt()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);

                ConfigLoadResult result = AppConfig.LoadWithResult(path);

                Assert.Equal(ConfigLoadStatus.Failed, result.Status);
                Assert.False(result.Config.HasSpotifyConnection);
                Assert.False(result.Config.FirstRunDone);
                Assert.True(Directory.Exists(path));
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("[]")]
        [InlineData("\"text\"")]
        public void LoadWithResult_WithEmptyOrNonObjectJson_ReportsFailedAndPreservesTheFile(string json)
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, json);

                ConfigLoadResult result = AppConfig.LoadWithResult(path);

                Assert.Equal(ConfigLoadStatus.Failed, result.Status);
                Assert.Equal(json, File.ReadAllText(path));
                Assert.Single(Directory.GetFiles(temp.Path, "config.json.corrupt-*"));
            }
        }

        [Fact]
        public void LoadWithResult_WithMalformedFields_KeepsTheValidSettings()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path,
                    "{\"SpotifyClientId\":\"client\",\"RefreshTokenProtected\":\"protected-token\"," +
                    "\"GrantedScopes\":\"scope-one\",\"SourcePreference\":\"Local\"," +
                    "\"UseAlbumArtTrayIcon\":\"not-a-bool\",\"LookUpReleaseYear\":false," +
                    "\"PinWindow\":\"true\",\"Opacity\":\"x\",\"FirstRunDone\":true," +
                    "\"WindowX\":\"nope\",\"WindowY\":\"140\"}");

                ConfigLoadResult result = AppConfig.LoadWithResult(path);
                AppConfig config = result.Config;

                Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
                Assert.Null(result.BackupPath);
                Assert.Equal("client", config.SpotifyClientId);
                Assert.Equal("protected-token", config.RefreshTokenProtected);
                Assert.Equal("scope-one", config.GrantedScopes);
                Assert.True(config.HasSpotifyConnection);
                Assert.Equal(MetadataSource.Local, config.PreferredSource);
                Assert.True(config.UseAlbumArtTrayIcon); // invalid value falls back to the default
                Assert.False(config.LookUpReleaseYear);
                Assert.True(config.PinWindow);
                Assert.Equal(90, config.Opacity); // invalid value falls back to the default
                Assert.True(config.FirstRunDone);
                Assert.Null(config.WindowX);
                Assert.Equal(140, config.WindowY);
                Assert.Empty(Directory.GetFiles(temp.Path, "config.json.corrupt-*"));
            }
        }

        [Fact]
        public void LoadWithResult_IgnoresWrongTypedSecurityFieldsInsteadOfCoercingThem()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path,
                    "{\"SpotifyClientId\":123,\"RefreshTokenProtected\":[\"protected\"]," +
                    "\"GrantedScopes\":true,\"UseAlbumArtTrayIcon\":false,\"Opacity\":73}");

                ConfigLoadResult result = AppConfig.LoadWithResult(path);
                AppConfig config = result.Config;

                Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
                Assert.False(config.HasSpotifyConnection);
                Assert.Equal(string.Empty, config.SpotifyClientId);
                Assert.Equal(string.Empty, config.RefreshTokenProtected);
                Assert.Equal(string.Empty, config.GrantedScopes);
                Assert.False(config.UseAlbumArtTrayIcon);
                Assert.Equal(73, config.Opacity);
            }
        }

        [Fact]
        public void LoadWithResult_ToleratesNumericStringsForNumbersAndBooleans()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path,
                    "{\"Opacity\":\"73\",\"WindowX\":\"120\",\"WindowY\":-40," +
                    "\"PinWindow\":\"false\",\"LookUpReleaseYear\":\"true\"}");

                AppConfig config = AppConfig.LoadWithResult(path).Config;

                Assert.Equal(73, config.Opacity);
                Assert.Equal(120, config.WindowX);
                Assert.Equal(-40, config.WindowY);
                Assert.False(config.PinWindow);
                Assert.True(config.LookUpReleaseYear);
            }
        }

        [Fact]
        public void Load_RemembersThePathItWasLoadedFromForSaving()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                File.WriteAllText(path, "{\"Opacity\":25}");

                AppConfig config = AppConfig.Load(path);
                config.Opacity = 73;
                Assert.True(config.TrySave());

                ConfigLoadResult reloaded = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal(73, reloaded.Config.Opacity);
            }
        }

        [Fact]
        public void CorruptLoad_ThenUserSave_RecoversTheFileAndKeepsTheBackup()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                const string corrupt = "{\"SpotifyClientId\":\"client\",\"Opacity\":";
                File.WriteAllText(path, corrupt);

                ConfigLoadResult failed = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Failed, failed.Status);
                string backupPath = failed.BackupPath;
                Assert.True(File.Exists(backupPath));

                failed.Config.Opacity = 73;
                Assert.True(failed.Config.TrySave());

                ConfigLoadResult reloaded = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, reloaded.Status);
                Assert.Equal(73, reloaded.Config.Opacity);
                Assert.Equal(corrupt, File.ReadAllText(backupPath));
            }
        }

        [Fact]
        public void TrySave_WhenTargetIsADirectory_ReturnsFalseAndCleansUpTemporaryFiles()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path);
                var config = new AppConfig { Opacity = 73 };

                Assert.False(config.TrySave(path));
                Assert.True(Directory.Exists(path));
                Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));

                // The compatibility wrapper must not throw either.
                config.Save(path);
                Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
            }
        }

        [Fact]
        public void TrySave_WhenParentPathIsAFile_ReturnsFalse()
        {
            using (var temp = new TempDirectory())
            {
                string blocker = temp.File("blocker");
                File.WriteAllText(blocker, "not a directory");
                string path = Path.Combine(blocker, "config.json");

                Assert.False(new AppConfig().TrySave(path));
                Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
            }
        }

        [Fact]
        public void TrySave_WithAStaleLegacyTempPathStillSucceeds()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                Directory.CreateDirectory(path + ".tmp");
                var config = new AppConfig { Opacity = 73 };

                Assert.True(config.TrySave(path));
                ConfigLoadResult result = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
                Assert.Equal(73, result.Config.Opacity);
                Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
            }
        }

        [Fact]
        public async Task TrySave_ConcurrentWritersUseIsolatedTemporaryFiles()
        {
            using (var temp = new TempDirectory())
            {
                string path = temp.File("config.json");
                var first = new AppConfig { Opacity = 25 };
                var second = new AppConfig { Opacity = 75 };

                bool[] results = await Task.WhenAll(
                    Task.Run(() => first.TrySave(path)),
                    Task.Run(() => second.TrySave(path)));

                Assert.All(results, result => Assert.True(result));
                ConfigLoadResult final = AppConfig.LoadWithResult(path);
                Assert.Equal(ConfigLoadStatus.Loaded, final.Status);
                Assert.InRange(final.Config.Opacity, 25, 75);
                Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
            }
        }
    }
}
