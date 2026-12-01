using System;
using System.IO;
using System.Text;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace NowPlaying
{
    internal static class Logging
    {
        // One file per day, keeping the last week. Serilog inserts the date before
        // the extension, turning "nowplaying-.log" into "nowplaying-20261201.log".
        internal const string FileNamePattern = "nowplaying-.log";

        internal const int RetainedFileCount = 7;

        internal const string OutputTemplate =
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff}  [{Level:u3}]  {Message:lj}{NewLine}{Exception}";

        public static string DirectoryPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NowPlaying");
            }
        }

        public static string FilePattern
        {
            get { return Path.Combine(DirectoryPath, FileNamePattern); }
        }

        public static void Initialize()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                Log.Logger = Create(DirectoryPath);
            }
            catch
            {
                // Logging must never take the app down.
            }
        }

        public static void Shutdown()
        {
            try
            {
                Log.CloseAndFlush();
            }
            catch
            {
                // Logging must never take the app down.
            }
        }

        internal static Logger Create(
            string directory,
            LogEventLevel minimumLevel = LogEventLevel.Information,
            RollingInterval rollingInterval = RollingInterval.Day,
            int retainedFileCount = RetainedFileCount,
            long? fileSizeLimitBytes = null,
            bool rollOnFileSizeLimit = false)
        {
            return new LoggerConfiguration()
                .MinimumLevel.Is(minimumLevel)
                .WriteTo.File(
                    path: Path.Combine(directory, FileNamePattern),
                    rollingInterval: rollingInterval,
                    retainedFileCountLimit: retainedFileCount,
                    fileSizeLimitBytes: fileSizeLimitBytes,
                    rollOnFileSizeLimit: rollOnFileSizeLimit,
                    outputTemplate: OutputTemplate,
                    encoding: new UTF8Encoding(false))
                .CreateLogger();
        }
    }
}
