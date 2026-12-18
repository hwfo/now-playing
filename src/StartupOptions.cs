using System;
using System.IO;

namespace NowPlaying
{
    internal enum StartupMode
    {
        Tray,
        Preview,
        Compare,
        SettingsPreview,
        AboutPreview
    }

    internal sealed class StartupOptions
    {
        private StartupOptions(StartupMode mode, string outputPath, bool sample, bool lookupYear,
            bool forcePlaying, bool useApi, bool show, bool settings)
        {
            Mode = mode;
            OutputPath = outputPath;
            Sample = sample;
            LookupYear = lookupYear;
            ForcePlaying = forcePlaying;
            UseApi = useApi;
            Show = show;
            Settings = settings;
        }

        public StartupMode Mode { get; }
        public string OutputPath { get; }
        public bool Sample { get; }
        public bool LookupYear { get; }
        public bool ForcePlaying { get; }
        public bool UseApi { get; }
        public bool Show { get; }
        public bool Settings { get; }
        public bool IsDiagnostic => Mode != StartupMode.Tray;

        public string DiagnosticFlag => Mode switch
        {
            StartupMode.Preview => "--preview",
            StartupMode.Compare => "--compare",
            StartupMode.SettingsPreview => "--settings-preview",
            StartupMode.AboutPreview => "--about-preview",
            _ => string.Empty
        };

        internal static StartupOptions Parse(string[] args, string baseDirectory)
        {
            string[] tokens = args ?? Array.Empty<string>();
            string root = string.IsNullOrEmpty(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;

            bool sample = HasFlag(tokens, "--sample");
            bool lookupYear = HasFlag(tokens, "--year");
            bool forcePlaying = HasFlag(tokens, "--playing");
            bool useApi = HasFlag(tokens, "--api");
            bool show = HasFlag(tokens, "--show");
            bool settings = HasFlag(tokens, "--settings");

            int preview = Array.IndexOf(tokens, "--preview");
            if (preview >= 0)
            {
                return new StartupOptions(StartupMode.Preview,
                    PathAfterMode(tokens, preview, Path.Combine(root, "preview.png")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            int compare = Array.IndexOf(tokens, "--compare");
            if (compare >= 0)
            {
                return new StartupOptions(StartupMode.Compare,
                    PathAfterMode(tokens, compare, Path.Combine(root, "compare.txt")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            int settingsPreview = Array.IndexOf(tokens, "--settings-preview");
            if (settingsPreview >= 0)
            {
                return new StartupOptions(StartupMode.SettingsPreview,
                    PathAfterMode(tokens, settingsPreview, Path.Combine(root, "settings.png")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            int aboutPreview = Array.IndexOf(tokens, "--about-preview");
            if (aboutPreview >= 0)
            {
                return new StartupOptions(StartupMode.AboutPreview,
                    PathAfterMode(tokens, aboutPreview, Path.Combine(root, "about.png")),
                    sample, lookupYear, forcePlaying, useApi, show, settings);
            }

            return new StartupOptions(StartupMode.Tray, null, sample, lookupYear, forcePlaying,
                useApi, show, settings);
        }

        private static bool HasFlag(string[] args, string flag)
        {
            return Array.IndexOf(args, flag) >= 0;
        }

        private static string PathAfterMode(string[] args, int modeIndex, string defaultPath)
        {
            int pathIndex = modeIndex + 1;
            if (pathIndex >= args.Length) return defaultPath;
            string candidate = args[pathIndex];
            if (string.IsNullOrWhiteSpace(candidate)) return defaultPath;
            if (candidate.StartsWith("--", StringComparison.Ordinal)) return defaultPath;
            return candidate;
        }
    }
}
