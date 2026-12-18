using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NowPlaying.Properties;
using static NowPlaying.Properties.RuntimeOptions;

namespace NowPlaying.Hosting
{
    internal static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddNowPlaying(this IServiceCollection services, string settingsPath = null)
        {
            services.AddSingleton(new UserSettingsFile(settingsPath ?? UserSettingsFile.FilePath));
            services.AddSingleton<IConfiguration>(provider => new ConfigurationBuilder()
                .AddConfiguration(AppDefaults.Configuration)
                .AddInMemoryCollection(provider.GetRequiredService<UserSettingsFile>().ReadOverrides())
                .Build());
            AddRuntimeOptions(services);
            AddEmbeddedOptions<SpotifyOAuthOptions>(services,
                AppDefaults.Configuration.GetRequiredSection(SpotifyOAuthOptions.SectionName));
            AddEmbeddedOptions<PreferenceOptions>(services,
                AppDefaults.Configuration.GetRequiredSection(PreferenceOptions.SectionName), "Embedded");
            services.AddOptions<PreferenceOptions>()
                .Configure<IServiceProvider>((options, provider) => provider.GetRequiredService<IConfiguration>()
                    .GetRequiredSection(PreferenceOptions.SectionName).Bind(options))
                .ValidateDataAnnotations();
            services.AddSingleton(provider => new Lazy<ConfigLoadResult>(() =>
            {
                var file = provider.GetRequiredService<UserSettingsFile>();
                PreferenceOptions options = provider.GetRequiredService<IOptions<PreferenceOptions>>().Value;
                return file.GetResult(new UserSettings(options, file.SettingsPath));
            }));

            return services
                .AddSingleton<SingleInstance>()
                .AddSingleton<DiagnosticCommands>()
                .AddSingleton<ApplicationStartup>();
        }

        private static void AddRuntimeOptions(IServiceCollection services)
        {
            IConfigurationSection runtime = AppDefaults.Configuration.GetRequiredSection(RuntimeOptions.SectionName);
            AddEmbeddedOptions<StartupOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.Startup)));
            AddEmbeddedOptions<PlaybackOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.Playback)));
            AddEmbeddedOptions<TrayOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.Tray)));
            AddEmbeddedOptions<MediaOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.Media)));
            AddEmbeddedOptions<ReleaseYearOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.ReleaseYear)));
            AddEmbeddedOptions<SpotifyOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.Spotify)));
            AddEmbeddedOptions<LoggingOptions>(services, runtime.GetRequiredSection(nameof(RuntimeOptions.Logging)));

            IConfigurationSection theme = runtime.GetRequiredSection(nameof(RuntimeOptions.Theme));
            AddEmbeddedOptions<ThemeOptions>(services, theme);
            AddEmbeddedOptions<ColorOptions>(services, theme.GetRequiredSection(nameof(ThemeOptions.Colors)));

            IConfigurationSection fonts = theme.GetRequiredSection(nameof(ThemeOptions.Fonts));
            foreach (string role in new[]
            {
                nameof(ThemeFontOptions.TitleFont), nameof(ThemeFontOptions.ArtistFont),
                nameof(ThemeFontOptions.BodyFont), nameof(ThemeFontOptions.SmallFont),
                nameof(ThemeFontOptions.TinyFont), nameof(ThemeFontOptions.HeadingFont),
                nameof(ThemeFontOptions.SectionFont), nameof(ThemeFontOptions.IconFont),
                nameof(ThemeFontOptions.SymbolFont), nameof(ThemeFontOptions.BodyBoldFont)
            })
            {
                AddEmbeddedOptions<FontOptions>(services, fonts.GetRequiredSection(role), role);
            }
        }

        private static void AddEmbeddedOptions<T>(IServiceCollection services, IConfigurationSection section, string name = null)
            where T : class
        {
            services.AddOptions<T>(name).Bind(section).ValidateDataAnnotations().ValidateOnStart();
        }
    }
}
