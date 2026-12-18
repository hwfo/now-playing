using System;
using Microsoft.Extensions.DependencyInjection;
using NowPlaying.Infrastructure.Diagnostics;

namespace NowPlaying.Hosting
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            return Logging.RunApplication(() =>
            {
                using var services = new ServiceCollection().AddNowPlaying().BuildServiceProvider();
                return services.GetRequiredService<ApplicationStartup>().Run(args);
            });
        }
    }
}
