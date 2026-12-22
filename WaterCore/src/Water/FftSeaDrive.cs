// THE FOURIER SEA'S WORKER (2026-10-23): one sea at a time -- the body of water nearest the camera that has a tile and waves (as
// Revale's FftDrive chose). Its own thread builds FftSea fields back to back, each for a moment a little ahead of the game's clock
// (by the last build's time), and publishes the two newest as a pair: everything that reads the sea -- the GPU's water, the CPU's
// mesh, the swimmer -- reads it between them at its own time, so the waves move smoothly whatever the build rate and every reader
// sees the same water.
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class FftSeaDrive
    {
        sealed class WetBounds
        {
            internal bool Empty;
            internal int MinX, MaxX, MinY, MaxY;
        }
        static readonly ConditionalWeakTable<SheetLake, WetBounds> _wetBounds = new ConditionalWeakTable<SheetLake, WetBounds>();

        internal const int RingSlots = 8;   // 2 retained wet-sea + 2 active + 2 display-leased + writer + spare
        static readonly FftField[] Ring = { new FftField(), new FftField(), new FftField(), new FftField(), new FftField(), new FftField(), new FftField(), new FftField() };
        static readonly FftSea.Builder Builder = new FftSea.Builder();
        static readonly object PublishGate = new object();
        static volatile FftSea.Pair _pair;
        static volatile FftSea.Pair _wetSea;
        static volatile WaterLake _job;
        static WaterLake _best; static bool _bestCovered; static double _bestD;
        static Thread _thread;
        sealed class WorkerState { internal volatile bool Stop; }
        static WorkerState _state;
        static int _next;
        static int _epoch;
        static int _pairEpoch;
        static long _pairPlanet;
        internal static int Epoch { get { return _epoch; } }
        internal static double LastMs, Builds;
        internal static int TargetMs = 33;      // ~30 Hz Fourier field cadence (shader interpolates Prev -> Cur per frame; avoids redundant 100 Hz uploads)
        static double _paceMs = TargetMs;
        internal static double PaceMs { get { return _paceMs; } }
        internal static void NoteBuildMs(double elapsedMs)
        {
            if (double.IsNaN(elapsedMs) || double.IsInfinity(elapsedMs) || elapsedMs < 0.0) elapsedMs = TargetMs;
            LastMs = elapsedMs;
            Builds++;
            if (Builds > 2) _paceMs = 0.75 * _paceMs + 0.25 * Math.Min(80.0, elapsedMs);
        }
        internal static string Fault;
        internal static volatile bool Hold;     // tests and the render kit: no new fields while set (the published pair stays as it is)
        internal static Action OnBeforePacingSleep;

        /// <summary>Each frame, before the lakes are looked at.</summary>
        internal static void BeginFrame() { _best = null; _bestCovered = false; _bestD = double.MaxValue; }
        /// <summary>Tests: the body Consider has ranked nearest so far this frame.</summary>
        internal static WaterLake Nearest { get { return _best; } }

        static bool IsCellWetOrRing(SheetLake L, int idx)
        {
            return (L.Wet != null && L.Wet[idx]) || (L.Ring != null && idx < L.Ring.Length && L.Ring[idx]);
        }

        static WetBounds GetWetBounds(SheetLake L)
        {
            return _wetBounds.GetValue(L, sheet =>
            {
                var b = new WetBounds { Empty = true, MinX = int.MaxValue, MinY = int.MaxValue, MaxX = -1, MaxY = -1 };
                if (sheet == null || sheet.Grid == null || sheet.Wet == null) return b;
                int n = sheet.Grid.N;
                if (n <= 0 || sheet.Wet.Length < n * n) return b;
                bool[] wet = sheet.Wet;
                bool[] ring = sheet.Ring != null && sheet.Ring.Length >= n * n ? sheet.Ring : null;
                for (int y = 0; y < n; y++)
                {
                    int row = y * n;
                    for (int x = 0; x < n; x++)
                    {
                        int i = row + x;
                        if (wet[i] || (ring != null && ring[i]))
                        {
                            if (x < b.MinX) b.MinX = x;
                            if (x > b.MaxX) b.MaxX = x;
                            if (y < b.MinY) b.MinY = y;
                            if (y > b.MaxY) b.MaxY = y;
                            b.Empty = false;
                        }
                    }
                }
                return b;
            });
        }

        static void NearestWetUV(SheetLake L, WetBounds b, Vector2D uv, out double u, out double v)
        {
            int n = L.Grid.N;
            int sx = Math.Max(b.MinX, Math.Min(b.MaxX, (int)Math.Floor(uv.X)));
            int sy = Math.Max(b.MinY, Math.Min(b.MaxY, (int)Math.Floor(uv.Y)));
            if (IsCellWetOrRing(L, sx + n * sy))
            {
                u = Math.Max(sx, Math.Min(sx + 1.0, uv.X));
                v = Math.Max(sy, Math.Min(sy + 1.0, uv.Y));
                return;
            }
            int maxR = Math.Max(Math.Max(sx - b.MinX, b.MaxX - sx), Math.Max(sy - b.MinY, b.MaxY - sy));
            int bestX = -1, bestY = -1;
            double bestDist2 = double.MaxValue;
            for (int r = 1; r <= maxR; r++)
            {
                int x0 = Math.Max(b.MinX, sx - r), x1 = Math.Min(b.MaxX, sx + r);
                int y0 = Math.Max(b.MinY, sy - r), y1 = Math.Min(b.MaxY, sy + r);
                int topY = sy - r, botY = sy + r;
                if (topY >= b.MinY && topY <= b.MaxY)
                {
                    int row = topY * n;
                    for (int x = x0; x <= x1; x++)
                        if (IsCellWetOrRing(L, row + x))
                        {
                            double dx = uv.X - (x + 0.5), dy = uv.Y - (topY + 0.5), d2 = dx * dx + dy * dy;
                            if (d2 < bestDist2) { bestDist2 = d2; bestX = x; bestY = topY; }
                        }
                }
                if (botY >= b.MinY && botY <= b.MaxY && botY != topY)
                {
                    int row = botY * n;
                    for (int x = x0; x <= x1; x++)
                        if (IsCellWetOrRing(L, row + x))
                        {
                            double dx = uv.X - (x + 0.5), dy = uv.Y - (botY + 0.5), d2 = dx * dx + dy * dy;
                            if (d2 < bestDist2) { bestDist2 = d2; bestX = x; bestY = botY; }
                        }
                }
                int leftX = sx - r, rightX = sx + r;
                int iy0 = Math.Max(y0, topY + 1), iy1 = Math.Min(y1, botY - 1);
                if (leftX >= b.MinX && leftX <= b.MaxX)
                {
                    for (int y = iy0; y <= iy1; y++)
                        if (IsCellWetOrRing(L, y * n + leftX))
                        {
                            double dx = uv.X - (leftX + 0.5), dy = uv.Y - (y + 0.5), d2 = dx * dx + dy * dy;
                            if (d2 < bestDist2) { bestDist2 = d2; bestX = leftX; bestY = y; }
                        }
                }
                if (rightX >= b.MinX && rightX <= b.MaxX && rightX != leftX)
                {
                    for (int y = iy0; y <= iy1; y++)
                        if (IsCellWetOrRing(L, y * n + rightX))
                        {
                            double dx = uv.X - (rightX + 0.5), dy = uv.Y - (y + 0.5), d2 = dx * dx + dy * dy;
                            if (d2 < bestDist2) { bestDist2 = d2; bestX = rightX; bestY = y; }
                        }
                }
                if (bestX >= 0) break;
            }
            if (bestX >= 0)
            {
                u = Math.Max(bestX, Math.Min(bestX + 1.0, uv.X));
                v = Math.Max(bestY, Math.Min(bestY + 1.0, uv.Y));
            }
            else
            {
                u = Math.Max((double)b.MinX, Math.Min(b.MaxX + 1.0, uv.X));
                v = Math.Max((double)b.MinY, Math.Min(b.MaxY + 1.0, uv.Y));
            }
        }

        /// <summary>Squared distance from the eye to the body's own water: radial where the eye is over a covered cell, else to the nearest
        /// wet/ring cell on the tile. Manifest bodies share the planet's centre, so a centre distance cannot tell them apart. Completely dry
        /// sheets return double.MaxValue. Callers that rank multiple bodies should compare covered before distance.</summary>
        internal static double DistanceSqToSurface(WaterLake lake, Vector3D eye, out bool covered)
        {
            covered = false;
            if (lake == null) return double.MaxValue;
            if (lake.Sheet == null || lake.Sheet.Grid == null) return Vector3D.DistanceSquared(eye, lake.Centre);
            var L = lake.Sheet; var g = L.Grid;
            if (L.Wet == null || L.Wet.Length < g.N * g.N || (L.WetCells <= 0 && L.RingCells <= 0))
                return double.MaxValue;
            var wb = GetWetBounds(L);
            if (wb.Empty) return double.MaxValue;
            Vector3D rel = eye - lake.Centre;
            double r = rel.Length();
            double level = g.R0 + L.Level;
            if (r < 1.0) return Vector3D.DistanceSquared(eye, lake.Centre);
            Vector3D dir = rel / r;
            if (Vector3D.Dot(dir, g.Up) > 0.5)
            {
                Vector2D uv = g.UV(dir);
                if (uv.X >= 0 && uv.Y >= 0 && uv.X < g.N && uv.Y < g.N && WaterBody.Covered(L, uv.X, uv.Y))
                {
                    covered = true;
                    return (r - level) * (r - level);
                }
                double u, v;
                NearestWetUV(L, wb, uv, out u, out v);
                Vector3D pt = lake.Centre + g.Dir(u, v) * level;
                return Vector3D.DistanceSquared(eye, pt) + 1.0;
            }
            Vector3D pu = lake.Centre + g.Dir(0.5 * (wb.MinX + wb.MaxX + 1.0), 0.5 * (wb.MinY + wb.MaxY + 1.0)) * level;
            return Vector3D.DistanceSquared(eye, pu) + 1.0;
        }

        internal static double DistanceSqToSurface(WaterLake lake, Vector3D eye)
        {
            bool covered;
            return DistanceSqToSurface(lake, eye, out covered);
        }

        internal static void Consider(WaterLake lake, Vector3D eye)
        {
            if (lake == null || lake.Sheet == null || lake.Waves == null) return;
            bool covered;
            double d = DistanceSqToSurface(lake, eye, out covered);
            if (d == double.MaxValue) return;
            if (_best == null || (covered && !_bestCovered) || (covered == _bestCovered && d < _bestD))
            {
                _bestCovered = covered;
                _bestD = d;
                _best = lake;
            }
        }

        /// <summary>After the lakes: the nearest is the one the worker builds.</summary>
        internal static void EndFrame()
        {
            _job = _best;
            if (_thread != null && !_thread.IsAlive) { _thread = null; _state = null; }
            if (_best != null && _thread == null && (_state == null || !_state.Stop) && Fault == null)
            {
                var state = new WorkerState();
                _state = state;
                _thread = new Thread(Loop) { IsBackground = true, Name = "HopelessWater.FourierSea" };
                _thread.Start(state);
                Log.Line("fourier sea: worker started (" + FftField.Cascades + " cascades of " + FftField.N + "^2)");
            }
        }

        /// <summary>A sea tile (manifest sea or the saved-ratio ocean). A rebuild publishes a new lake object for the same sea.</summary>
        internal static bool IsSea(WaterLake lake) { return lake != null && (lake.Body == -1 || lake.Body == -2); }

        static bool DrySea(WaterLake lake) { return IsSea(lake) && lake.Sheet != null && lake.Sheet.WetCells == 0; }

        internal static bool SamePlanet(WaterLake a, WaterLake b)
        {
            if (a == null || b == null) return false;
            if (a.PlanetId == 0 || b.PlanetId == 0) return true;
            return a.PlanetId == b.PlanetId;
        }

        static bool SameSession(WaterLake lake)
        {
            if (_pairEpoch != _epoch) return false;
            if (lake != null && lake.PlanetId != 0 && _pairPlanet != 0 && lake.PlanetId != _pairPlanet) return false;
            return true;
        }

        /// <summary>The pair for this lake, or the last wet sea pair while a sea tile is rebuilt or briefly dry. Never across a planet or session.</summary>
        internal static FftSea.Pair For(WaterLake lake)
        {
            if (lake == null || !SameSession(lake)) return null;
            var p = _pair;
            var owner = p != null && p.Cur != null ? p.Cur.Owner as WaterLake : null;
            var wetOwner = _wetSea != null && _wetSea.Cur != null ? _wetSea.Cur.Owner as WaterLake : null;
            if ((DrySea(lake) || DrySea(owner)) && _wetSea != null && IsSea(lake) && SamePlanet(lake, wetOwner)) return _wetSea;
            if (p == null || p.Cur == null) return null;
            if (ReferenceEquals(p.Cur.Owner, lake)) return p;
            if (IsSea(lake) && IsSea(owner) && SamePlanet(lake, owner)) return p;
            return null;
        }

        /// <summary>The published Fourier pair for this lake, or a same-planet water-lake share of the owner's pair (scaled). For() stays owner-only.</summary>
        internal static FftSea.Pair ForShared(WaterLake lake, out float scale)
        {
            var direct = For(lake);
            if (direct != null) { scale = 1f; return direct; }
            if (lake != null && (lake.Body >= 0 || lake.Body == -2) && lake.Liquid == Liquids.WaterKind && lake.Waves != null && SameSession(lake))
            {
                var p = _pair;
                var owner = p != null && p.Cur != null ? p.Cur.Owner as WaterLake : null;
                if (owner != null && owner.Liquid == Liquids.WaterKind && owner.Waves != null && SamePlanet(lake, owner) && !DrySea(owner))
                {
                    double ratio = lake.Waves.WindHs / Math.Max(owner.Waves.WindHs, 0.04);
                    if (ratio < 0.05) { scale = 1f; return null; }
                    scale = (float)Math.Min(1.35, ratio);
                    return p;
                }
            }
            scale = 1f;
            return null;
        }

        /// <summary>2026-10-25 the body the published pair is of (SeaBridge), or null.</summary>
        internal static WaterLake Lake { get { var p = _pair; return p != null ? p.Cur.Owner as WaterLake : null; } }

        /// <summary>The depth the spectrum's TMA factor and dispersion see: 0 (deep) for water over 100 m.</summary>
        internal static double DepthOf(WaterLake lake) { double d = lake.Sheet != null ? lake.Sheet.MaxDepth : 0; return d >= 100 ? 0 : Math.Max(2, d); }

        static FftField _writing;
        static FftField _pinA, _pinB;
        static FftField _showA, _showB;

        static FftField TakeFree(FftSea.Pair p)
        {
            lock (PublishGate)
            {
                for (int n = 0; n < Ring.Length; n++)
                {
                    var into = Ring[_next];
                    _next = (_next + 1) % Ring.Length;
                    if (!Live(into, p) && !ReferenceEquals(into, _writing))
                    {
                        _writing = into;
                        return into;
                    }
                }
            }
            return null;
        }

        static void ClearWriting(FftField into)
        {
            lock (PublishGate) { if (ReferenceEquals(_writing, into)) _writing = null; }
        }

        static void PublishCompleted(FftSea.Pair published, FftField into, int workEpoch, bool stop, WaterLake lake)
        {
            lock (PublishGate)
            {
                if (workEpoch == _epoch && !stop && published != null)
                {
                    _pair = published;
                    _pairEpoch = _epoch;
                    _pairPlanet = lake != null ? lake.PlanetId : 0;
                    if (IsSea(lake) && !DrySea(lake)) _wetSea = published;
                }
                if (ReferenceEquals(_writing, into)) _writing = null;
            }
        }

        /// <summary>Pin a and b only if neither is the slot being written and both still carry the stamps the game thread snapshotted.</summary>
        internal static bool TryPinRender(FftField a, FftField b, long stampA, long stampB)
        {
            lock (PublishGate)
            {
                if (a != null && (ReferenceEquals(a, _writing) || a.Stamp != stampA)) return false;
                if (b != null && (ReferenceEquals(b, _writing) || b.Stamp != stampB)) return false;
                _pinA = a;
                _pinB = b;
                return true;
            }
        }

        internal static void UnpinRender()
        {
            lock (PublishGate) { _pinA = null; _pinB = null; }
        }

        /// <summary>Lease the currently displayed handover pair under PublishGate so TakeFree cannot recycle either slot until handoff.</summary>
        internal static bool TryHoldDisplay(FftField a, FftField b, long stampA, long stampB)
        {
            lock (PublishGate)
            {
                if (a != null && (ReferenceEquals(a, _writing) || (stampA != 0 && a.Stamp != stampA))) return false;
                if (b != null && (ReferenceEquals(b, _writing) || (stampB != 0 && b.Stamp != stampB))) return false;
                _showA = a;
                _showB = b;
                return true;
            }
        }

        internal static void ClearDisplay()
        {
            lock (PublishGate) { _showA = null; _showB = null; }
        }

        internal static FftField TestRingSlot(int i) { return Ring[i]; }
        internal static FftField TestTakeFreeAndClear(FftSea.Pair published)
        {
            var slot = TakeFree(published);
            if (slot != null) ClearWriting(slot);
            return slot;
        }

        /// <summary>v0.2.26: phase-lock the Fourier worker directly to GpuData.PresentT / WaterBody.Time so the next
        /// field starts building only after presentT has passed Prev.Time (never overwriting an unconsumed pair) and is
        /// within buildLead of Cur.Time. Prevents skipping unconsumed pairs under simSpeed &lt; 1.0 (which caused 5-13 Hz
        /// uploads and ~1 s wave snaps) while halting cleanly during Esc-menu pauses and recovering from clock jumps.</summary>
        internal static bool ShouldDeferOrResync(double now, double presentT, bool same, double prevTime, double curTime, double buildLead,
            out double baseNow, out bool resync, out int waitMs)
        {
            baseNow = !double.IsNaN(presentT) && Math.Abs(presentT - now) <= 1.0 ? presentT : now;
            resync = false;
            waitMs = 0;
            if (!same || double.IsNaN(curTime)) return false;
            if (curTime - baseNow > 0.5 || baseNow - curTime > 0.5) { resync = true; return false; }
            double targetStart = curTime - buildLead;
            if (!double.IsNaN(prevTime) && prevTime > targetStart) targetStart = prevTime;
            if (baseNow < targetStart)
            {
                waitMs = Math.Max(1, Math.Min(5, (int)((targetStart - baseNow) * 1000.0)));
                return true;
            }
            return false;
        }

        static void Loop(object boxed)
        {
            var state = (WorkerState)boxed;
            int fails = 0;
            while (state != null && !state.Stop)
            {
                var lake = _job;
                if (Hold || lake == null || lake.Waves == null) { Thread.Sleep(5); continue; }
                try
                {
                    var p = _pair;
                    if (DrySea(lake)) { Thread.Sleep(TargetMs); continue; }
                    bool same = p != null && p.Cur != null && ReferenceEquals(p.Cur.Owner, lake);
                    double now = WaterBody.Time;
                    double stepMs = Math.Max(TargetMs, Math.Min(80.0, _paceMs));
                    double stepS = Math.Max(0.008, stepMs / 1000.0);
                    double buildLead = Math.Max(0.012, Math.Min(stepS - 0.004, (Math.Max(4.0, Math.Min(TargetMs, _paceMs)) + 14.0) / 1000.0));
                    double prevTime = same && p.Prev != null ? p.Prev.Time : double.NaN;
                    double baseNow; bool resync; int waitMs;
                    if (ShouldDeferOrResync(now, GpuData.PresentT, same, prevTime, same ? p.Cur.Time : double.NaN, buildLead, out baseNow, out resync, out waitMs))
                    {
                        Thread.Sleep(waitMs);
                        continue;
                    }
                    if (resync) same = false;
                    var into = TakeFree(p);
                    if (into == null) { Thread.Sleep(5); continue; }
                    try
                    {
                        int workEpoch = _epoch;
                        double t = same && p.Cur != null ? p.Cur.Time + stepS : baseNow + stepS;
                        if (t < baseNow + buildLead) t = baseNow + stepS;
                        double blend = Math.Max(0, Math.Min(1, (now - lake.BlendStart) / WaterLake.BlendSeconds));
                        // Invalidate stamp before mutating 'into' in place so concurrent DisplayedSea.Visual post-checks reject torn reads.
                        System.Threading.Interlocked.Exchange(ref into.Stamp, 0);
                        System.Threading.Thread.MemoryBarrier();
                        var F = Builder.Build(lake, lake.Waves, lake.OldWaves, blend, DepthOf(lake), t, into);
                        System.Threading.Thread.MemoryBarrier();
                        System.Threading.Interlocked.Exchange(ref F.Stamp, System.Threading.Interlocked.Increment(ref _stamp));
                        var published = new FftSea.Pair { Prev = same ? p.Cur : null, Cur = F, StampA = same && p.Cur != null ? p.Cur.Stamp : 0, StampB = F.Stamp };
                        PublishCompleted(published, into, workEpoch, state.Stop, lake);
                        NoteBuildMs(F.Milliseconds);
                        if (Builds == 1) Log.Line("fourier sea: first field in " + F.Milliseconds.ToString("0.0") + " ms -- lengths " + F.L[0].ToString("0") + "/" + F.L[1].ToString("0.0") + "/" + F.L[2].ToString("0.0") + " m, Hs " + (4 * F.Rms).ToString("0.00") + " m, choppiness " + F.Choppy.ToString("0.00") + ", breaking below J " + F.BreakJ.ToString("0.00") + " (" + (100 * F.BreakShare).ToString("0.00") + " % of the sea)");
                        fails = 0;
                        var hook = OnBeforePacingSleep;
                        if (hook != null) hook();
                    }
                    finally { ClearWriting(into); }
                }
                catch (Exception ex)
                {
                    fails++;
                    Log.Line("fourier sea: a build failed -- " + ex.Message);
                    if (fails >= 3) { Fault = ex.Message; lock (PublishGate) { _pair = null; } Log.Line("fourier sea: OFF after 3 failures (the wave bands draw the sea again)"); return; }
                    Thread.Sleep(200);
                }
            }
        }

        static long _stamp;

        /// <summary>A ring slot still published, held as the last wet sea, or pinned by the render thread.</summary>
        static bool Live(FftField f, FftSea.Pair p)
        {
            if (f == null) return false;
            if (p != null && (ReferenceEquals(f, p.Cur) || ReferenceEquals(f, p.Prev))) return true;
            var w = _wetSea;
            if (w != null && (ReferenceEquals(f, w.Cur) || ReferenceEquals(f, w.Prev))) return true;
            var pinA = _pinA; var pinB = _pinB;
            if (ReferenceEquals(f, pinA) || ReferenceEquals(f, pinB) || ReferenceEquals(f, _showA) || ReferenceEquals(f, _showB) || ReferenceEquals(f, _writing)) return true;
            return false;
        }

        /// <summary>Session unload: bump the epoch, stop the worker, then drop the published pair so an in-flight build cannot republish it.</summary>
        internal static void EndSession()
        {
            _epoch++;
            Stop();
            Builds = 0;
            lock (PublishGate)
            {
                _pair = null;
                _wetSea = null;
                _showA = null;
                _showB = null;
                _pairPlanet = 0;
                _pairEpoch = _epoch;
                _job = null;
            }
        }

        internal static void Stop()
        {
            var self = _thread;
            var state = _state;
            if (state != null) state.Stop = true;
            _job = null;
            bool joined = self == null || self == Thread.CurrentThread || !self.IsAlive || self.Join(2000);
            if (joined && ReferenceEquals(_thread, self)) { _thread = null; _state = null; }
            _paceMs = TargetMs;
        }

        /// <summary>Tests: publish this pair as if the worker had (Hold it first). A wet sea pair is the one a dry tile must keep.</summary>
        internal static void Use(FftSea.Pair p)
        {
            _pair = p;
            _pairEpoch = _epoch;
            var owner = p != null && p.Cur != null ? p.Cur.Owner as WaterLake : null;
            _pairPlanet = owner != null ? owner.PlanetId : 0;
            if (IsSea(owner) && !DrySea(owner)) _wetSea = p;
        }

        internal static bool WritingBusy { get { lock (PublishGate) return _writing != null; } }

        /// <summary>Tests: mark a slot as the in-flight write (the worker's TakeFree).</summary>
        internal static void TestBeginWrite(FftField into) { lock (PublishGate) _writing = into; }

        /// <summary>Tests: the worker's publish+clear, then a 1 ms sleep while the pin is taken (the hitch window).</summary>
        internal static void TestPublishUnlock(FftSea.Pair published, FftField into)
        {
            var owner = published != null && published.Cur != null ? published.Cur.Owner as WaterLake : null;
            PublishCompleted(published, into, _epoch, false, owner);
        }

        internal static string Status()
        {
            var p = _pair;
            return "fourier sea: " + (Fault != null ? "FAULT " + Fault : p == null ? "no field yet" : "lengths " + p.Cur.L[0].ToString("0") + "/" + p.Cur.L[1].ToString("0.0") + "/" + p.Cur.L[2].ToString("0.0") + " m, Hs " + (4 * p.Cur.Rms).ToString("0.00") + " m, a field every " + LastMs.ToString("0.0") + " ms, " + (100 * p.Cur.BreakShare).ToString("0.00") + " % breaking");
        }
    }
}
