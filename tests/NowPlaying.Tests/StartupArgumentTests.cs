using System.IO;
using Xunit;

namespace NowPlaying.Tests
{
    /// <summary>
    /// Pure command-line parsing for task 018. No mutex, event, config, cache or window is
    /// involved here; the real single-instance and diagnostic wiring is covered by the manual
    /// checklist in the task notes:
    /// - "--preview --sample" writes the default preview.png/preview.txt next to the executable,
    ///   never files named "--sample" or "--sample.txt" in the working directory;
    /// - explicit paths are honoured for every diagnostic mode;
    /// - a diagnostic started while the tray app or another diagnostic holds the mutex exits
    ///   nonzero with a clear message and writes no preview, config or cache file;
    /// - a normal launch while a diagnostic holds the mutex either starts after it finishes or
    ///   reports the conflict after about five seconds.
    /// </summary>
    public sealed class StartupArgumentTests
    {
        private const string BaseDirectory = @"C:\NowPlayingBase";

        private static StartupOptions Parse(params string[] args)
        {
            return Program.ParseArguments(args, BaseDirectory);
        }

        private static string DefaultPath(string fileName)
        {
            return Path.Combine(BaseDirectory, fileName);
        }

        [Fact]
        public void NoArgumentsLaunchesTheTrayAppQuietly()
        {
            StartupOptions options = Parse();

            Assert.Equal(StartupMode.Tray, options.Mode);
            Assert.False(options.IsDiagnostic);
            Assert.Equal(string.Empty, options.DiagnosticFlag);
            Assert.Null(options.OutputPath);
            Assert.False(options.Show);
            Assert.False(options.Settings);
            Assert.False(options.Sample);
            Assert.False(options.LookupYear);
            Assert.False(options.ForcePlaying);
            Assert.False(options.UseApi);
        }

        [Fact]
        public void NullArgumentsFallBackToTheTrayDefaults()
        {
            StartupOptions options = Program.ParseArguments(null, BaseDirectory);

            Assert.Equal(StartupMode.Tray, options.Mode);
            Assert.Null(options.OutputPath);
        }

        [Theory]
        [InlineData("--preview", (int)StartupMode.Preview, "--preview", "preview.png")]
        [InlineData("--compare", (int)StartupMode.Compare, "--compare", "compare.txt")]
        [InlineData("--settings-preview", (int)StartupMode.SettingsPreview, "--settings-preview", "settings.png")]
        [InlineData("--about-preview", (int)StartupMode.AboutPreview, "--about-preview", "about.png")]
        public void EachDiagnosticModeUsesItsDefaultPathUnderTheBaseDirectory(string flag,
            int mode, string expectedFlag, string defaultFile)
        {
            StartupOptions options = Parse(flag);

            Assert.Equal((StartupMode)mode, options.Mode);
            Assert.True(options.IsDiagnostic);
            Assert.Equal(expectedFlag, options.DiagnosticFlag);
            Assert.Equal(DefaultPath(defaultFile), options.OutputPath);
        }

        [Fact]
        public void MissingBaseDirectoryFallsBackToTheApplicationDirectory()
        {
            StartupOptions options = Program.ParseArguments(new[] { "--preview" }, null);

            Assert.Equal(Path.Combine(System.AppContext.BaseDirectory, "preview.png"),
                options.OutputPath);
        }

        [Theory]
        [InlineData("--preview", "card.png")]
        [InlineData("--compare", "comparison.txt")]
        [InlineData("--settings-preview", "settings-test.png")]
        [InlineData("--about-preview", "about-test.png")]
        public void EachDiagnosticModeAcceptsAnExplicitPath(string flag, string path)
        {
            StartupOptions options = Parse(flag, path);

            Assert.Equal(path, options.OutputPath);
        }

        [Fact]
        public void PreviewAcceptsAnExplicitPathThatContainsSpacesAndDirectories()
        {
            const string path = @"C:\out folder\card preview.png";

            Assert.Equal(path, Parse("--preview", path).OutputPath);
        }

        [Theory]
        [InlineData("--preview", "preview.png")]
        [InlineData("--compare", "compare.txt")]
        [InlineData("--settings-preview", "settings.png")]
        [InlineData("--about-preview", "about.png")]
        public void AFlagAfterAModeIsNeverConsumedAsItsPath(string mode, string defaultFile)
        {
            StartupOptions options = Parse(mode, "--sample");

            Assert.True(options.IsDiagnostic);
            Assert.Equal(DefaultPath(defaultFile), options.OutputPath);
            Assert.True(options.Sample);
        }

        [Fact]
        public void PreviewSampleAfterTheModeUsesTheDefaultPreviewPath()
        {
            StartupOptions options = Parse("--preview", "--sample");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.True(options.Sample);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
            Assert.Equal("preview.png", Path.GetFileName(options.OutputPath));
            Assert.DoesNotContain("--sample", options.OutputPath);
        }

        [Fact]
        public void SampleBeforeTheModeStillUsesTheDefaultPreviewPath()
        {
            StartupOptions options = Parse("--sample", "--preview");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.True(options.Sample);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
        }

        [Fact]
        public void PreviewFlagsAfterTheModeSetInputsAndUseTheDefaultPath()
        {
            StartupOptions options = Parse("--preview", "--sample", "--year", "--playing", "--api");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
            Assert.True(options.Sample);
            Assert.True(options.LookupYear);
            Assert.True(options.ForcePlaying);
            Assert.True(options.UseApi);
        }

        [Fact]
        public void PreviewFlagsBeforeTheModeSetInputsAndUseTheDefaultPath()
        {
            StartupOptions options = Parse("--sample", "--year", "--playing", "--api", "--preview");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
            Assert.True(options.Sample);
            Assert.True(options.LookupYear);
            Assert.True(options.ForcePlaying);
            Assert.True(options.UseApi);
        }

        [Fact]
        public void FlagsAroundAnExplicitPreviewPathStillApply()
        {
            StartupOptions before = Parse("--sample", "--preview", "before.png");
            StartupOptions after = Parse("--preview", "after.png", "--sample");

            Assert.True(before.Sample);
            Assert.True(after.Sample);
            Assert.Equal("before.png", before.OutputPath);
            Assert.Equal("after.png", after.OutputPath);
        }

        [Fact]
        public void APathSeparatedFromTheModeByAFlagIsNotUsed()
        {
            StartupOptions options = Parse("--preview", "--sample", "card.png");

            Assert.True(options.Sample);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
        }

        [Fact]
        public void APathBeforeTheModeIsNotUsed()
        {
            StartupOptions options = Parse("card.png", "--preview");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void AnEmptyPathFallsBackToTheDefault(string empty)
        {
            StartupOptions options = Parse("--preview", empty);

            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
        }

        [Theory]
        [InlineData("--preview", "--compare", (int)StartupMode.Preview, "preview.png")]
        [InlineData("--compare", "--preview", (int)StartupMode.Preview, "preview.png")]
        [InlineData("--compare", "--settings-preview", (int)StartupMode.Compare, "compare.txt")]
        [InlineData("--settings-preview", "--about-preview", (int)StartupMode.SettingsPreview, "settings.png")]
        [InlineData("--about-preview", "--settings-preview", (int)StartupMode.SettingsPreview, "settings.png")]
        [InlineData("--about-preview", "--compare", (int)StartupMode.Compare, "compare.txt")]
        [InlineData("--preview", "--about-preview", (int)StartupMode.Preview, "preview.png")]
        public void MultipleDiagnosticModesUseTheDocumentedPrecedence(string first, string second,
            int expectedMode, string expectedFile)
        {
            StartupOptions options = Parse(first, second);

            Assert.Equal((StartupMode)expectedMode, options.Mode);
            Assert.Equal(DefaultPath(expectedFile), options.OutputPath);
        }

        [Fact]
        public void AllFourDiagnosticModesPresentSelectPreviewAndItsOwnPath()
        {
            StartupOptions options = Parse("--about-preview", "about.png",
                "--settings-preview", "settings.png", "--compare", "compare.txt",
                "--preview", "card.png");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.Equal("card.png", options.OutputPath);
        }

        [Fact]
        public void HigherPriorityModeUsesItsOwnPathEvenWhenItAppearsLast()
        {
            StartupOptions options = Parse("--compare", "compare.txt", "--preview", "card.png");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.Equal("card.png", options.OutputPath);
        }

        [Fact]
        public void ADuplicatedModeUsesTheFirstOccurrencesPath()
        {
            StartupOptions options = Parse("--preview", "first.png", "--preview", "second.png");

            Assert.Equal("first.png", options.OutputPath);
        }

        [Fact]
        public void ShowAndSettingsFlagsSelectNormalLaunchBehaviorInAnyOrder()
        {
            StartupOptions show = Parse("--show");
            StartupOptions settings = Parse("--settings");
            StartupOptions both = Parse("--show", "--settings");
            StartupOptions reversed = Parse("--settings", "--show");

            Assert.Equal(StartupMode.Tray, show.Mode);
            Assert.True(show.Show);
            Assert.False(show.Settings);
            Assert.Equal(StartupMode.Tray, settings.Mode);
            Assert.False(settings.Show);
            Assert.True(settings.Settings);
            Assert.Equal(StartupMode.Tray, both.Mode);
            Assert.True(both.Show);
            Assert.True(both.Settings);
            Assert.Equal(StartupMode.Tray, reversed.Mode);
            Assert.True(reversed.Show);
            Assert.True(reversed.Settings);
        }

        [Fact]
        public void ADiagnosticModeWinsOverNormalLaunchFlags()
        {
            StartupOptions options = Parse("--show", "--settings", "--preview");

            Assert.Equal(StartupMode.Preview, options.Mode);
            Assert.Equal(DefaultPath("preview.png"), options.OutputPath);
        }
    }
}
