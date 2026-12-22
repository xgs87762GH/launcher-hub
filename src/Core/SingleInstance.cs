using System;
using System.Threading;

namespace LauncherHub.Core
{
    /// <summary>
    /// One hub per user session. The second instance signals the first one to show itself
    /// and then exits, so autostart + a desktop shortcut never end up with two trays.
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        private const string MutexName = @"Local\LauncherHub.Instance";
        private const string EventName = @"Local\LauncherHub.Activate";

        private Mutex _mutex;
        private EventWaitHandle _event;
        private Thread _waiter;
        private volatile bool _stopping;

        public bool IsFirst { get; private set; }

        /// <summary>Raised on a background thread when another instance asks us to show up.</summary>
        public event Action Activated;

        public SingleInstance()
        {
            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            IsFirst = createdNew;

            if (!IsFirst)
            {
                try { _mutex.ReleaseMutex(); } catch { }
                _mutex.Dispose();
                _mutex = null;
                return;
            }

            _event = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            _waiter = new Thread(WaitLoop) { IsBackground = true, Name = "hub-activate" };
            _waiter.Start();
        }

        private void WaitLoop()
        {
            while (!_stopping)
            {
                try
                {
                    if (_event.WaitOne(500))
                    {
                        var handler = Activated;
                        if (handler != null) handler();
                    }
                }
                catch
                {
                    return;
                }
            }
        }

        /// <summary>Called by the losing instance: tell the running one to come to front.</summary>
        public static void SignalFirstInstance()
        {
            try
            {
                using (var ev = EventWaitHandle.OpenExisting(EventName))
                    ev.Set();
            }
            catch
            {
                // The first instance may be starting up or already gone: nothing to do.
            }
        }

        public void Dispose()
        {
            _stopping = true;
            if (_event != null)
            {
                try { _event.Set(); } catch { }
            }
            if (_waiter != null)
            {
                try { _waiter.Join(500); } catch { }
            }
            if (_event != null) { try { _event.Dispose(); } catch { } }
            if (_mutex != null)
            {
                try { _mutex.ReleaseMutex(); } catch { }
                try { _mutex.Dispose(); } catch { }
            }
        }
    }
}
