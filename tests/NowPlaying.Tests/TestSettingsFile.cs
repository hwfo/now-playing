using System;
using Microsoft.Extensions.DependencyInjection;
using NowPlaying.Hosting;
using NowPlaying.Properties;

namespace NowPlaying.Tests
{
    internal static class TestSettingsFile
    {
        internal static UserSettings Load(string path) => LoadWithResult(path).Config;

        internal static ConfigLoadResult LoadWithResult(string path)
        {
            using var services = new ServiceCollection().AddNowPlaying(path).BuildServiceProvider();
            return services.GetRequiredService<Lazy<ConfigLoadResult>>().Value;
        }
    }
}
