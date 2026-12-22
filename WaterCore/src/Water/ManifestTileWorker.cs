using System;
using System.Threading;

namespace Revale.Tidewright
{
    // A one-slot queue in each direction. Only the game thread takes completed tiles.
    internal sealed class ManifestTileWorker<T> where T : class
    {
        readonly object _gate = new object();
        Thread _thread;
        Func<Func<bool>, T> _pending;
        T _ready;
        bool _running, _stopping;
        int _sessionGen;

        internal bool Busy
        {
            get { lock (_gate) return _pending != null || _running || _ready != null; }
        }

        internal bool TryQueue(Func<Func<bool>, T> build)
        {
            lock (_gate)
            {
                if (_pending != null || _running || _ready != null) return false;
                if (_thread == null || !_thread.IsAlive)
                {
                    _stopping = false;
                    _thread = new Thread(Work) { IsBackground = true, Name = "RevaleTidewright.ManifestTiles" };
                    _thread.Start();
                }
                if (_stopping) return false;
                _pending = build;
                Monitor.Pulse(_gate);
                return true;
            }
        }

        void Work()
        {
            while (true)
            {
                Func<Func<bool>, T> build;
                int gen;
                lock (_gate)
                {
                    while (!_stopping && _pending == null) Monitor.Wait(_gate);
                    if (_stopping) return;
                    build = _pending;
                    _pending = null;
                    _running = true;
                    gen = _sessionGen;
                }
                T result = null;
                try { result = build(() => gen == Volatile.Read(ref _sessionGen)); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { HopelessWater.Log.Line("manifest tile worker: " + ex); }
                finally
                {
                    lock (_gate)
                    {
                        if (gen == _sessionGen) _ready = result;
                        _running = false;
                    }
                }
            }
        }

        internal T Take()
        {
            lock (_gate)
            {
                T result = _ready;
                _ready = null;
                return result;
            }
        }

        internal void Clear()
        {
            lock (_gate) Invalidate();
        }

        void Invalidate()
        {
            Interlocked.Increment(ref _sessionGen);
            _pending = null;
            _ready = null;
        }

        internal bool Stop()
        {
            Thread thread;
            lock (_gate)
            {
                Invalidate();
                _stopping = true;
                thread = _thread;
                Monitor.Pulse(_gate);
            }
            // If Keen has a read lock held, the worker owns its pin until the call returns.
            // Keep the old thread attached after a timeout so TryQueue cannot start a second one.
            return thread == null || !thread.IsAlive || thread.Join(2000);
        }
    }
}
