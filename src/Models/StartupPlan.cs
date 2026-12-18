namespace NowPlaying.Models
{
    // What a launch should do. Both decisions are taken from the config as it was loaded,
    // before FirstRunDone is mutated.
    internal sealed class StartupPlan
    {
        public StartupPlan(bool showCard, bool markFirstRunDone)
        {
            ShowCard = showCard;
            MarkFirstRunDone = markFirstRunDone;
        }

        public bool ShowCard { get; }
        public bool MarkFirstRunDone { get; }
    }
}
