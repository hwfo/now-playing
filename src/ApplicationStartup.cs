using System;

namespace NowPlaying
{
    internal sealed class ApplicationStartup(SingleInstance singleInstance, DiagnosticCommands diagnostics)
    {
        public int Run(string[] args)
        {
            StartupOptions options = StartupOptions.Parse(args, AppContext.BaseDirectory);
            return options.IsDiagnostic
                ? singleInstance.RunDiagnostic(options, () => diagnostics.Run(options))
                : singleInstance.RunTray(options);
        }
    }
}
