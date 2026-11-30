using System;
using System.IO;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class LogTests
    {
        [Fact]
        public void WriteTo_AppendsTimestampAndMessage()
        {
            using (var temp = new TempDirectory())
            {
                Log.WriteTo(temp.Path, "hello", null);

                string path = temp.File("nowplaying.log");
                Assert.True(File.Exists(path));
                string text = File.ReadAllText(path);
                Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}  hello\r?\n$", text);
            }
        }

        [Fact]
        public void WriteTo_AppendsRatherThanOverwrites()
        {
            using (var temp = new TempDirectory())
            {
                Log.WriteTo(temp.Path, "first", null);
                Log.WriteTo(temp.Path, "second", null);

                string text = File.ReadAllText(temp.File("nowplaying.log"));
                Assert.Contains("first", text);
                Assert.Contains("second", text);
            }
        }

        [Fact]
        public void WriteTo_IncludesExceptionDetails()
        {
            using (var temp = new TempDirectory())
            {
                Log.WriteTo(temp.Path, "failure", new InvalidOperationException("boom"));

                string text = File.ReadAllText(temp.File("nowplaying.log"));
                Assert.Contains("failure", text);
                Assert.Contains("System.InvalidOperationException", text);
                Assert.Contains("boom", text);
            }
        }

        [Fact]
        public void WriteTo_RotatesLogsLargerThanHalfAMegabyte()
        {
            using (var temp = new TempDirectory())
            {
                Log.WriteTo(temp.Path, new string('x', 512 * 1024 + 1), null);

                Assert.False(File.Exists(temp.File("nowplaying.log")));
                Assert.True(File.Exists(temp.File("nowplaying.log.old")));
            }
        }

        [Fact]
        public void FilePath_IsTheLogFileInTheSettingsDirectory()
        {
            Assert.Equal(Path.Combine(Log.DirectoryPath, "nowplaying.log"), Log.FilePath);
            Assert.EndsWith("NowPlaying", Log.DirectoryPath);
        }
    }
}
