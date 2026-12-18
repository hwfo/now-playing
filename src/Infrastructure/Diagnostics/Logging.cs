using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using WinFormsApplication = System.Windows.Forms.Application;
using NowPlaying.Properties;

namespace NowPlaying.Infrastructure.Diagnostics
{
    internal static class Logging
    {
        private static readonly Lazy<RuntimeOptions.LoggingOptions> LoggingDefaults =
            new(() => AppDefaults.Get<RuntimeOptions.LoggingOptions>(RuntimeOptions.SectionName + ":Logging"));

        private static RuntimeOptions.LoggingOptions Options => LoggingDefaults.Value;

        // One file per day, rolling again when a file reaches the per-file cap. Serilog inserts
        // the date before the extension, turning "nowplaying-.log" into "nowplaying-20261201.log",
        // and appends "_001", "_002", ... for size rolls. Retention is by file count, not by day:
        // at most RetainedFileCount files are kept in total, including the current one, so seven
        // files can cover less than seven days when a busy day rolls by size.
        internal static string FileNamePattern => Options.FileNamePattern;

        internal static RollingInterval DefaultRollingInterval => Options.DefaultRollingInterval;

        // 10 MB per file. An individual event is written in full even when it pushes the file
        // past the cap, so a file can exceed this by at most one event.
        internal static long DefaultFileSizeLimitBytes => Options.DefaultFileSizeLimitBytes;

        internal static bool DefaultRollOnFileSizeLimit => Options.DefaultRollOnFileSizeLimit;

        // Diagnostics, previews and second launches also call Initialize() while the tray app is
        // running. A shared sink lets them append to the same current file. Serilog serializes
        // shared writes with a named OS mutex and flushes each event, which is slower than the
        // exclusive sink but fine for this app's low log volume. The exclusive sink made a second
        // process roll to "_001" instead, splitting the log.
        internal static bool DefaultShared => Options.DefaultShared;

        // At most this many log files are kept in total (the current file included), so the log
        // directory stays bounded even when repeated errors roll a single day into many files.
        internal static int RetainedFileCount => Options.RetainedFileCount;

        internal static string OutputTemplate => Options.OutputTemplate;

        private static int _selfLogRegistered;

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

        internal static int RunApplication(Func<int> run)
        {
            Initialize();
            UnhandledExceptionEventHandler domainHandler = (_, e) =>
                Log.Fatal(e.ExceptionObject as Exception, "Unhandled application exception");
            ThreadExceptionEventHandler uiHandler = (_, e) =>
                Log.Fatal(e.Exception, "Unhandled UI exception");
            try
            {
                AppDomain.CurrentDomain.UnhandledException += domainHandler;
                WinFormsApplication.ThreadException += uiHandler;
                return RunWithFatalLogging(run, Log.Logger);
            }
            finally
            {
                WinFormsApplication.ThreadException -= uiHandler;
                AppDomain.CurrentDomain.UnhandledException -= domainHandler;
                Shutdown();
            }
        }

        internal static int RunWithFatalLogging(Func<int> run, ILogger logger)
        {
            try
            {
                return run();
            }
            catch (Exception ex)
            {
                logger.Fatal(ex, "Now Playing startup, diagnostic or message loop terminated");
                throw;
            }
        }

        public static void Initialize()
        {
            EnableSelfLog();
            try
            {
                Log.Logger = Create(DirectoryPath);
            }
            catch (Exception ex)
            {
                // Logging must never take the app down.
                WriteSelfLog("Could not initialize logging: " + ex);
            }
        }

        public static void Shutdown()
        {
            try
            {
                Log.CloseAndFlush();
            }
            catch (Exception ex)
            {
                // Logging must never take the app down.
                WriteSelfLog("Could not flush logging: " + ex);
            }
        }

        // Serilog reports sink failures through SelfLog instead of throwing into the caller.
        // Send them to trace output (debugger/DebugView/ETW) so an unwritable or failing log file
        // is diagnosable without a second log file. SelfLog messages carry the failing sink, a
        // description and the exception, not the logged event payloads, so this adds no token or
        // track detail. Registration replaces the handler and is guarded, so it is idempotent and
        // never throws into app code.
        internal static void EnableSelfLog()
        {
            if (Interlocked.Exchange(ref _selfLogRegistered, 1) != 0) return;
            try
            {
                SelfLog.Enable(WriteSelfLog);
            }
            catch
            {
                // Logging must never take the app down.
                Interlocked.Exchange(ref _selfLogRegistered, 0);
            }
        }

        internal static void WriteSelfLog(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            try
            {
                Trace.WriteLine("NowPlaying logging: " + message);
            }
            catch
            {
                // A third-party trace listener must not take the app down.
            }
        }

        internal static Logger Create(
            string directory,
            LogEventLevel minimumLevel = LogEventLevel.Information,
            RollingInterval? rollingInterval = null,
            int? retainedFileCount = null,
            long? fileSizeLimitBytes = null,
            bool? rollOnFileSizeLimit = null,
            bool? shared = null)
        {
            return new LoggerConfiguration()
                .MinimumLevel.Is(minimumLevel)
                .WriteTo.File(
                    path: Path.Combine(directory, FileNamePattern),
                    rollingInterval: rollingInterval ?? DefaultRollingInterval,
                    retainedFileCountLimit: retainedFileCount ?? RetainedFileCount,
                    fileSizeLimitBytes: fileSizeLimitBytes ?? DefaultFileSizeLimitBytes,
                    rollOnFileSizeLimit: rollOnFileSizeLimit ?? DefaultRollOnFileSizeLimit,
                    shared: shared ?? DefaultShared,
                    outputTemplate: OutputTemplate,
                    encoding: new UTF8Encoding(false))
                .CreateLogger();
        }
    }
}
