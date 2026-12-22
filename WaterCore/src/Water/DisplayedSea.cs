// THE DISPLAYED SEA (0.1.3, 2026-12-13). The eye's visual depth, taken from the surface the GPU DRAWS.
//
// 4.mp4: the camera is under the drawn wave canopy and the seabed has no underwater fog for half a second. The CPU asked
// WaterBody.At -- the latest PUBLISHED Fourier pair at the simulation clock -- while GpuWater draws its LEASED display pair at the
// presentation clock's place (selectedFrac), with the horizontal chop and the shared pair's amplitude scale. The two surfaces
// differ by a wave's height, so the drawn crest stood over the eye while the CPU still said "above the water".
//
// GpuWater publishes what it drew (Publish, render thread, one seqlock-guarded instance: no allocation); the game thread's fog,
// wash and HW_Optic.y read it (Visual / VisualAt) and fall back to WaterBody.At when nothing is drawing, the snapshot is old, its
// pair has been recycled, or it belongs to another body. WaterBody.At itself is untouched: buoyancy, swimming and forces stay on
// the published surface.
using System;
using System.Threading;
using VRageMath;

namespace HopelessWater
{
    /// <summary>What GpuWater drew for the eye's body: the pair, where between its fields the clock was, the amplitude scale.</summary>
    internal sealed class DisplayedWaveSnapshot
    {
        internal WaterLake Lake;
        internal FftSea.Pair Pair;
        internal long StampA, StampB;
        internal float Frac, FftScale;
        internal double StillRadius;
        internal Vector3D Centre;
        internal int SessionGen, Ticks;
    }

    internal static class DisplayedSea
    {
        /// <summary>The one threshold of "under the water" for the fog, the wash and the shader (HW_EyeUnder): 2 mm of numerical tolerance,
        /// not the 3 cm dead band that left the seabed unfogged under a crest.</summary>
        internal const float UnderwaterEpsilon = 0.002f;
        internal const int StaleMs = 500;

        static readonly object _writeLock = new object();
        static readonly DisplayedWaveSnapshot _snap = new DisplayedWaveSnapshot();
        static int _seq, _gen;
        [ThreadStatic] static DisplayedWaveSnapshot _read;
        /// <summary>Tests set this (ms) to move the clock; 0: Environment.TickCount.</summary>
        internal static int TestTick;

        static int Now() { return TestTick != 0 ? TestTick : Environment.TickCount; }

        internal static bool Submerged(double depth) { return depth > UnderwaterEpsilon; }

        /// <summary>Render thread, when the body's display pair is drawn.</summary>
        internal static void Publish(WaterLake lake, FftSea.Pair pair, float frac, float fftScale)
        {
            if (lake == null || lake.Sheet == null || lake.Sheet.Grid == null || pair == null || pair.Cur == null) return;
            lock (_writeLock)
            {
                Interlocked.Increment(ref _seq);                         // odd: being written (single writer via _writeLock)
                _snap.Lake = lake; _snap.Pair = pair;
                _snap.StampA = pair.Prev != null ? Interlocked.Read(ref pair.Prev.Stamp) : 0;
                _snap.StampB = Interlocked.Read(ref pair.Cur.Stamp);
                _snap.Frac = frac; _snap.FftScale = fftScale;
                _snap.StillRadius = lake.Sheet.Grid.R0 + lake.Sheet.Level; _snap.Centre = lake.Centre;
                _snap.SessionGen = Volatile.Read(ref _gen); _snap.Ticks = Now();
                Interlocked.Increment(ref _seq);
            }
        }

        /// <summary>Session end / a reset: nothing is displayed, and any snapshot taken before is of another session.</summary>
        internal static void Clear()
        {
            lock (_writeLock)
            {
                Interlocked.Increment(ref _gen);
                Interlocked.Increment(ref _seq);
                _snap.Lake = null; _snap.Pair = null; _snap.StampA = _snap.StampB = 0;
                Interlocked.Increment(ref _seq);
            }
        }

        static bool Read(out DisplayedWaveSnapshot s)
        {
            s = _read ?? (_read = new DisplayedWaveSnapshot());
            for (int attempt = 0; attempt < 3; attempt++)
            {
                int a = Volatile.Read(ref _seq);
                if ((a & 1) != 0) continue;
                s.Lake = _snap.Lake; s.Pair = _snap.Pair; s.StampA = _snap.StampA; s.StampB = _snap.StampB;
                s.Frac = _snap.Frac; s.FftScale = _snap.FftScale; s.StillRadius = _snap.StillRadius; s.Centre = _snap.Centre;
                s.SessionGen = _snap.SessionGen; s.Ticks = _snap.Ticks;
                Thread.MemoryBarrier();
                if (Volatile.Read(ref _seq) == a) return s.Lake != null;
            }
            return false;
        }

        static bool StampsMatch(FftSea.Pair p, long stampA, long stampB)
        {
            if (p == null || p.Cur == null || stampB == 0) return false;
            if (Interlocked.Read(ref p.Cur.Stamp) != stampB) return false;
            long prevStamp = p.Prev != null ? Interlocked.Read(ref p.Prev.Stamp) : 0;
            return prevStamp == stampA;
        }

        /// <summary>The sample as the eye sees the water: its depth under the DRAWN surface. The same sample (WaterBody.At's) when the GPU
        /// is not drawing this body's Fourier sea, the snapshot is stale or of another session, or its pair has been recycled.</summary>
        internal static WaterSample Visual(Vector3D eye, WaterSample s, double t)
        {
            if (!s.Hit || s.Frozen || s.Ring || s.Owner == null || s.Owner.Sheet == null) return s;
            DisplayedWaveSnapshot d;
            if (!Read(out d) || !ReferenceEquals(d.Lake, s.Owner) || d.SessionGen != Volatile.Read(ref _gen)) return s;
            if (unchecked(Now() - d.Ticks) > StaleMs) return s;
            var p = d.Pair;
            if (!StampsMatch(p, d.StampA, d.StampB)) return s;
            var lake = s.Owner; var sheet = lake.Sheet; var g = sheet.Grid;
            double r = (eye - lake.Centre).Length();
            if (r < 1) return s;
            var plane = lake.Plane(eye);
            double gx, gy;
            double bed = Math.Max(0, sheet.Level - SurfaceFrame.Ground(sheet, plane.X / g.Cell, plane.Y / g.Cell, out gx, out gy));
            if (!lake.InGrid(plane.X, plane.Y)) bed = -1;
            double wave = lake.SurfaceDisplayed(plane.X, plane.Y, t, p, d.Frac, d.FftScale, bed);
            Thread.MemoryBarrier();
            if (!StampsMatch(p, d.StampA, d.StampB) || double.IsNaN(wave) || double.IsInfinity(wave)) return s;
            s.Wave = wave;
            s.Depth = s.SurfaceRadius + wave - r;
            return s;
        }

        internal static WaterSample Visual(Vector3D eye, WaterSample s) { return Visual(eye, s, WaterBody.Time); }

        /// <summary>The game thread's eye sample for everything the player SEES (fog, wash, HW_Optic.y); physics keeps WaterBody.At.</summary>
        internal static WaterSample VisualAt(Vector3D eye) { return Visual(eye, WaterBody.At(eye), WaterBody.Time); }
    }
}
