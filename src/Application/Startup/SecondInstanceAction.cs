namespace NowPlaying.Application.Startup
{
    internal enum SecondInstanceAction
    {
        ExitSignaled,
        BecomePrimary,
        Retry,
        GiveUp
    }
}
