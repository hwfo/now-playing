using Microsoft.Extensions.DependencyInjection;

namespace NowPlaying.Hosting
{
    internal static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddNowPlaying(this IServiceCollection services)
        {
            return services
                .AddSingleton<SingleInstance>()
                .AddSingleton<DiagnosticCommands>()
                .AddSingleton<ApplicationStartup>();
        }
    }
}
