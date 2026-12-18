namespace NowPlaying.Presentation.Tray
{
    internal sealed partial class TrayAppContext
    {
        // Idempotence gate for the shared ExitApp/Dispose cleanup.
        internal sealed class ShutdownGate
        {
            private int _entered;

            public bool TryEnter()
            {
                return System.Threading.Interlocked.Exchange(ref _entered, 1) == 0;
            }

            public bool HasEntered
            {
                get { return System.Threading.Volatile.Read(ref _entered) != 0; }
            }
        }
    }
}
