using System;
using System.Threading;
using Serilog;

namespace NowPlaying.Hosting
{
    internal sealed partial class SingleInstance
    {
        private sealed class SingleInstanceLock : IDisposable
        {
            private readonly Mutex _mutex;
            private bool _owned;

            public SingleInstanceLock(string name, out bool createdNew)
            {
                _mutex = new Mutex(true, name, out createdNew);
                _owned = createdNew;
            }

            public bool TryAcquire(int timeoutMs)
            {
                if (_owned) return true;
                try
                {
                    if (!_mutex.WaitOne(timeoutMs)) return false;
                    _owned = true;
                    return true;
                }
                catch (AbandonedMutexException ex)
                {
                    _owned = true;
                    Log.Warning(ex, "Recovered the abandoned single-instance lock");
                    return true;
                }
            }

            public void Dispose()
            {
                if (_owned)
                {
                    try
                    {
                        _mutex.ReleaseMutex();
                    }
                    catch (ApplicationException ex)
                    {
                        Log.Warning(ex, "Could not release the single-instance lock");
                    }
                }
                _mutex.Dispose();
            }
        }
    }
}
