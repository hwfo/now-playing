namespace NowPlaying.Core
{
    // What the current playback item actually is. Only a Track can be liked or added to a
    // playlist; episodes, ads, API local files and unknown items must never be resolved into a
    // track by searching.
    internal enum PlaybackItemKind
    {
        None,
        Track,
        Episode,
        Advertisement,
        LocalFile,
        Unknown
    }
}
