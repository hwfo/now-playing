namespace NowPlaying.Models
{
    // What a connection/auth change does to the tray session. Every decision is taken from the
    // client's actual state, so a late login after Settings closed, a disconnect and a task-010
    // auth failure all resync the same state the tray handler applies.
    internal sealed class ConnectionSyncPlan
    {
        public ConnectionSyncPlan(bool useApi, bool apiModeChanged, bool recheckLikeState,
            bool clearLikeState, bool showTrayConnect, string trayConnectText, int pollIntervalMs)
        {
            UseApi = useApi;
            ApiModeChanged = apiModeChanged;
            RecheckLikeState = recheckLikeState;
            ClearLikeState = clearLikeState;
            ShowTrayConnect = showTrayConnect;
            TrayConnectText = trayConnectText;
            PollIntervalMs = pollIntervalMs;
        }

        public bool UseApi { get; }
        public bool ApiModeChanged { get; }
        public bool RecheckLikeState { get; }
        public bool ClearLikeState { get; }
        public bool ShowTrayConnect { get; }
        public string TrayConnectText { get; }
        public int PollIntervalMs { get; }
    }
}
