using System;

namespace NowPlaying.Presentation.Tray
{
    internal sealed partial class TrayAppContext
    {
        // The callbacks ApplyConnectionSync invokes. TrayAppContext supplies the real card/tray
        // operations; tests supply fakes, so late-connect propagation and its ordering can be
        // verified without constructing a tray icon or Settings dialog.
        internal sealed class ConnectionSyncEffects
        {
            public Action<bool> SetUsingApi { get; set; }
            public Action<bool> ResetPlaybackSession { get; set; }
            public Action ClearAccountCaches { get; set; }
            public Action UpdateLibraryState { get; set; }
            public Action ClearLikeState { get; set; }
            public Action RecheckLikeState { get; set; }
            public Action RefreshMenu { get; set; }
            public Action<int> SetPollInterval { get; set; }
            public Action BeginPoll { get; set; }
        }
    }
}
