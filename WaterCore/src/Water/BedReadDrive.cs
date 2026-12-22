// One background thread for near-shore bed reads and wake-depth masks. Each queued or running job holds its own
// storage pin, so a planet switch cannot unpin native height storage out from under a job that has not finished.
// Each worker thread owns an immutable stop flag. A timed-out Join never clears that flag, so a new session cannot
// reopen the old thread.
using System;
using System.Threading;
using VRage.Game.Voxels;

namespace HopelessWater
{
    internal static class BedReadDrive
    {
        const int Cap = 4;
        sealed class Item
        {
            internal Action Body;
            internal StoragePin Pin;
            internal bool HasPin;
        }
        sealed class WorkerState
        {
            internal volatile bool Stop;
        }
        static readonly Item[] Q = new Item[Cap];
        static int _q0, _qn;
        static readonly object Gate = new object();
        static Thread _thread;
        static WorkerState _state;
        static volatile bool _releasePending;
        internal static volatile bool Busy;
        internal static int Ran;
        static int _live;

        /// <summary>Game thread. Pins <paramref name="surf"/> for this job only, and releases that pin when the job finishes or is drained.</summary>
        internal static bool Post(Action work, PlanetSurface surf)
        {
            if (work == null) return false;
            var item = new Item { Body = work };
            if (surf != null)
            {
                var pin = surf.Pin();
                if (!pin.Valid) return false;
                item.Pin = pin;
                item.HasPin = true;
            }
            lock (Gate)
            {
                Reap();
                if ((_state != null && _state.Stop) || _qn >= Cap)
                {
                    if (item.HasPin) item.Pin.Dispose();
                    return false;
                }
                if (_state == null) _state = new WorkerState();
                Q[(_q0 + _qn) % Cap] = item;
                _qn++;
                _live++;
                Monitor.Pulse(Gate);
            }
            EnsureThread();
            return true;
        }

        static void Reap()
        {
            if (_thread != null && !_thread.IsAlive) { _thread = null; _state = null; }
        }

        static void EnsureThread()
        {
            lock (Gate)
            {
                Reap();
                if (_thread != null && _thread.IsAlive) return;
                if (_state != null && _state.Stop) return;
                var state = _state ?? new WorkerState();
                _state = state;
                var t = new Thread(Loop) { IsBackground = true, Name = "HopelessWater.BedRead" };
                _thread = t;
                t.Start(state);
            }
        }

        /// <summary>Ask the worker to drop planet state as soon as the job in flight finishes. Queued jobs keep their own pins until they complete or Stop drains them.</summary>
        internal static void RequestRelease()
        {
            _releasePending = true;
            lock (Gate) { if (_live == 0) _releasePending = false; Monitor.Pulse(Gate); }
        }

        /// <summary>Unload: drain the queue (unpin every leased job) and stop this worker. Its stop flag stays true if Join times out.</summary>
        internal static void Stop()
        {
            Thread self;
            WorkerState state;
            lock (Gate)
            {
                state = _state;
                self = _thread;
                if (state != null) state.Stop = true;
                while (_qn > 0)
                {
                    var item = Q[_q0];
                    Q[_q0] = null;
                    _q0 = (_q0 + 1) % Cap;
                    _qn--;
                    _live--;
                    if (item != null && item.HasPin) item.Pin.Dispose();
                }
                Monitor.PulseAll(Gate);
            }
            bool joined = self == null || self == Thread.CurrentThread || !self.IsAlive || self.Join(2000);
            lock (Gate)
            {
                if (joined && ReferenceEquals(_thread, self)) { _thread = null; _state = null; }
                Busy = false;
                _releasePending = false;
            }
        }

        static void Loop(object boxed)
        {
            var state = (WorkerState)boxed;
            while (state != null && !state.Stop)
            {
                Item item = null;
                lock (Gate)
                {
                    while (_qn == 0 && !state.Stop) Monitor.Wait(Gate);
                    if (state.Stop || _qn == 0) break;
                    item = Q[_q0];
                    Q[_q0] = null;
                    _q0 = (_q0 + 1) % Cap;
                    _qn--;
                    Busy = true;
                }
                try { if (item != null) item.Body(); Interlocked.Increment(ref Ran); }
                catch (Exception ex) { Log.Line("bed read: worker failed -- " + ex.Message); }
                finally
                {
                    if (item != null && item.HasPin) item.Pin.Dispose();
                    Interlocked.Decrement(ref _live);
                    Busy = false;
                    if (_releasePending && _live == 0) _releasePending = false;
                }
            }
        }
    }
}
