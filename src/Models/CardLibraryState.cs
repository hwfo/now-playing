namespace NowPlaying.Models
{
    // The card's library buttons show "Reconnect Spotify in Settings" when the stored connection
    // needs a fresh login (task 010) instead of "Connect Spotify". Passing the reconnect flag as
    // "connected" while withholding both permissions keeps the buttons disabled and selects the
    // reconnect tooltip, all through the existing NowPlayingForm.SetLibraryState contract.
    internal sealed class CardLibraryState
    {
        public CardLibraryState(bool connected, bool canLike, bool canManagePlaylists)
        {
            Connected = connected;
            CanLike = canLike;
            CanManagePlaylists = canManagePlaylists;
        }

        public bool Connected { get; }
        public bool CanLike { get; }
        public bool CanManagePlaylists { get; }
    }
}
