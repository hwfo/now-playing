using System;
using Microsoft.Extensions.Configuration;

namespace NowPlaying.Properties
{
    internal static class AppDefaults
    {
        internal static IConfigurationRoot Configuration { get; } = Load();
        private static readonly Lazy<PreferenceOptions> PreferenceDefaults =
            new(() => Get<PreferenceOptions>(PreferenceOptions.SectionName));

        internal static PreferenceOptions Preferences => PreferenceDefaults.Value;

        private static IConfigurationRoot Load()
        {
            using var stream = typeof(AppDefaults).Assembly.GetManifestResourceStream("NowPlaying.appsettings.json")
                ?? throw new InvalidOperationException("The embedded appsettings.json resource is missing.");
            return new ConfigurationBuilder().AddJsonStream(stream).Build();
        }

        internal static T Get<T>(string section) where T : class
        {
            return Configuration.GetRequiredSection(section).Get<T>()
                ?? throw new InvalidOperationException($"The embedded settings section '{section}' is empty.");
        }
    }
}
