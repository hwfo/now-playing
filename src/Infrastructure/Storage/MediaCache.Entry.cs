namespace NowPlaying.Infrastructure.Storage
{
    internal sealed partial class MediaCache
    {
        private sealed record Entry(string Title, string Artist, string Album, int? Year, string CoverUrl, byte[] CoverBytes);
    }
}
