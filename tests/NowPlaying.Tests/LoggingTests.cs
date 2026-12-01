using System;
using System.IO;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class LoggingTests
    {
        [Fact]
        public void Create_WritesTimestampedDailyLogLine()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(temp.Path))
                {
                    logger.Information("Starting tray app (show={ShowOnStart}, settings={OpenSettings})", false, true);
                }

                string file = SingleLogFile(temp);
                Assert.Matches(@"nowplaying-\d{8}\.log$", file);
                string text = File.ReadAllText(file);
                Assert.Matches(
                    @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}  \[INF\]  Starting tray app \(show=false, settings=true\)\r?\n$",
                    text);
            }
        }

        [Fact]
        public void Create_AppendsRatherThanOverwrites()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger first = Logging.Create(temp.Path))
                {
                    first.Information("first");
                }
                using (Logger second = Logging.Create(temp.Path))
                {
                    second.Information("second");
                }

                string text = File.ReadAllText(SingleLogFile(temp));
                Assert.Contains("first", text);
                Assert.Contains("second", text);
            }
        }

        [Fact]
        public void Create_IncludesExceptionDetails()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(temp.Path))
                {
                    logger.Error(new InvalidOperationException("boom"), "failure");
                }

                string text = File.ReadAllText(SingleLogFile(temp));
                Assert.Contains("[ERR]  failure", text);
                Assert.Contains("System.InvalidOperationException", text);
                Assert.Contains("boom", text);
            }
        }

        [Fact]
        public void Create_KeepsOnlyTheRequestedNumberOfLogFiles()
        {
            using (var temp = new TempDirectory())
            {
                using (Logger logger = Logging.Create(
                           temp.Path,
                           rollingInterval: RollingInterval.Infinite,
                           retainedFileCount: 7,
                           fileSizeLimitBytes: 1024,
                           rollOnFileSizeLimit: true))
                {
                    for (int index = 0; index < 30; index++)
                    {
                        logger.Information("record {Index} {Payload}", index, new string('x', 600));
                    }
                }

                string[] files = Directory.GetFiles(temp.Path, "nowplaying*");
                Assert.Equal(7, files.Length);
            }
        }

        [Fact]
        public void DirectoryPath_IsTheSettingsFolderAndFilePatternIsDated()
        {
            Assert.EndsWith("NowPlaying", Logging.DirectoryPath);
            Assert.Equal(Path.Combine(Logging.DirectoryPath, "nowplaying-.log"), Logging.FilePattern);
        }

        private static string SingleLogFile(TempDirectory temp)
        {
            string[] files = Directory.GetFiles(temp.Path, "nowplaying*");
            return Assert.Single(files);
        }
    }
}
