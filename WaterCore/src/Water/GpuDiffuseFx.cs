// 2026-11-11 THE BODIES' AND THE SPLASHES' DIFFUSE PARTICLES (the Overlord: "use the new particles if possible ... anything that we can
// improve with them should be changed over"). The game thread says what happens -- a body moving through the water (Hydro's swimmer,
// Water's characters and hulls), a splash's drops (Hopeless Worlds' Splashes: the crown, the Worthington jet, the spume under a
// thruster) -- and the GPU does the rest in the falls' pool (GpuDiffuse D_BSpawn / D_Birth, then D_FStep: classified spray / foam /
// bubbles by where they are, the bricks' ground, drawn by Diffuse.hlsl as streaks, lace and clouds). This replaces the round CPU
// billboards (Splashes' drops, Hydro's 32 swimmer drops and 12 froth patches): nothing moves or draws on the game thread any more.
//   records    GpuDiffuseFx.Slots (256) records 256-511 of the pool's meta (bits 4-12), each the water's plane where its particles were born:
//              the point on the surface (the planet's own metres), the water's depth there, its current, how far its particles may go.
//              A body's record is kept by the body's id; a splash's by its point (1 m cells). Freed Keep s after its last use.
//   births     at most MaxBirths drops a frame (the rest counted, Dropped), copied as they are.
// Threads: the game thread writes under _lock; the render thread (GpuDiffuseDrive.FallStep) copies them out under it once a frame.
using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using VRageMath;
using DxDevice = SharpDX.Direct3D11.Device;
using DxBuffer = SharpDX.Direct3D11.Buffer;

namespace HopelessWater
{
    internal static class GpuDiffuseFx
    {
        internal const int Slots = 256, MaxBirths = 2048;
        internal const double Keep = 8;                 // s: a record outlives its last use by this (CHOSEN: the Worthington jet's drops fly ~6 s at 30 m/s)
        internal const double BodyFresh = 0.1;          // s: a body spawns while it was seen this recently (the game thread is slower than the render thread at times)
        internal const double PlaneDepth = 10;          // m: a splash's water depth where nothing better is known (CHOSEN: the fallback bottom then never stops a bubble; the bricks give the real ground)
        struct Rec { public long Key; public Vector3D At, Centre, Cur, Rel; public double Depth, Reach, Half, Last, Seen; public bool Used; }
        static readonly Rec[] _r = new Rec[Slots];
        static readonly object _lock = new object();
        static readonly List<float> _births = new List<float>(MaxBirths * 7); static readonly List<int> _birthRec = new List<int>(MaxBirths);
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        static DxBuffer _em, _bb; internal static ShaderResourceView EmSrv, BirthSrv;
        static readonly float[] _emData = new float[Slots * 16]; static float[] _bData = new float[MaxBirths * 8];
        internal static int BodiesLive, RecordsLive; internal static long Born, Dropped, Bodies, Stale, NoWater;
        internal static Func<double> TestNow;            // the Lab: its own frame clock
        static double Now { get { var t = TestNow; return t != null ? t() : _clock.Elapsed.TotalSeconds; } }

        /// <summary>The particles are taken on the GPU (else the old CPU effects draw as before).</summary>
        internal static bool Take { get { return TestTake || (GpuDiffuse.On && GpuDiffuseDrive.Ready && EmSrv != null); } }
        internal static bool TestTake;                     // the Lab
        internal static void Reset() { lock (_lock) { Array.Clear(_r, 0, _r.Length); _births.Clear(); _birthRec.Clear(); } _lastCliffSprayTime = double.NegativeInfinity; }

        internal static void DropDeviceGpu()
        {
            GpuWater.Drop(ref EmSrv); GpuWater.Drop(ref BirthSrv);
            GpuWater.Drop(ref _em); GpuWater.Drop(ref _bb);
        }

        internal static void Ensure(DxDevice dev)
        {
            if (_em != null) return;
            _em = new DxBuffer(dev, new BufferDescription { SizeInBytes = Slots * 64, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 64 });
            _bb = new DxBuffer(dev, new BufferDescription { SizeInBytes = MaxBirths * 32, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 32 });
            EmSrv = new ShaderResourceView(dev, _em); BirthSrv = new ShaderResourceView(dev, _bb);
        }

        static int Find(long key, double now)
        {   // its record, else a free one, else the oldest
            int free = -1, old = -1; double oldT = double.MaxValue;
            for (int i = 0; i < Slots; i++)
            {
                if (_r[i].Used && _r[i].Key == key) return i;
                if (!_r[i].Used || now - _r[i].Last > Keep) { if (free < 0) free = i; continue; }
                if (_r[i].Last < oldT) { oldT = _r[i].Last; old = i; }
            }
            int k = free >= 0 ? free : old; _r[k] = new Rec { Key = key, Used = true }; return k;
        }

        /// <summary>Game thread. The water's plane at a splash's point 'at' (on the surface): its record, or -1 (no water there).</summary>
        internal static int Plane(Vector3D at, Vector3D up, double reach)
        {
            var w = HydroLink.At(at - up * 0.05);
            if (!w.Hit || w.Frozen) { NoWater++; return -1; }
            return PlaneAt(at, reach, w.Centre, PlaneDepth);
        }
        /// <summary>The same where the water is known (the Lab).</summary>
        internal static int PlaneAt(Vector3D at, double reach, Vector3D centre, double depth)
        {
            long key = ((long)Math.Floor(at.X) * 73856093L) ^ ((long)Math.Floor(at.Y) * 19349663L) ^ ((long)Math.Floor(at.Z) * 83492791L) ^ 0x5A5A5A5AL;
            double now = Now;
            lock (_lock)
            {
                int k = Find(key, now); var r = _r[k];
                r.At = at; r.Centre = centre; r.Depth = depth; r.Cur = Vector3D.Zero; r.Rel = Vector3D.Zero; r.Half = 0;
                r.Reach = Math.Max(r.Reach, Math.Max(3, reach)); r.Last = now; _r[k] = r; return k;
            }
        }

        /// <summary>Game thread. A drop of a splash, born on record rec at pos (world) with vel (m/s).</summary>
        internal static void Drop(int rec, Vector3D pos, Vector3D vel)
        {
            lock (_lock)
            {
                if (rec < 0 || rec >= Slots || !_r[rec].Used) return;
                if (_birthRec.Count >= MaxBirths) { Dropped++; return; }
                var p = pos - _r[rec].Centre;
                _births.Add((float)p.X); _births.Add((float)p.Y); _births.Add((float)p.Z); _births.Add(0.5f * (GpuDiffuse.LifeMin + GpuDiffuse.LifeMax));
                _births.Add((float)vel.X); _births.Add((float)vel.Y); _births.Add((float)vel.Z); _birthRec.Add(rec);
                Born++;
            }
        }

        /// <summary>Game thread, each frame a body is in the water: id, the point of its waterline ahead (world), the planet's centre, the water's
        /// depth there, its current (m/s), the body's velocity through the water (m/s), half its waterline's width (m).</summary>
        internal static void Body(long id, Vector3D at, Vector3D centre, double depth, Vector3D current, Vector3D rel, double half)
        {
            double now = Now; Bodies++;
            lock (_lock)
            {
                int k = Find(id, now); var r = _r[k];
                r.At = at; r.Centre = centre; r.Depth = Math.Max(0.06, depth); r.Cur = current; r.Rel = rel; r.Half = half;
                double U = rel.Length(); r.Reach = Math.Max(r.Reach, Math.Max(3, U * U / 9.81 + 2 * half)); r.Last = r.Seen = now; _r[k] = r;
            }
        }

        /// <summary>Render thread, once a frame before the falls' kernels: the records into D_Em, the births into D_Births. Returns the births,
        /// or -1 when no record is live (then nothing of ours needs the kernels).</summary>
        internal static int Upload(DeviceContext ctx, Vector3D centre)
        {
            if (_em == null) return -1;
            int nb = Pack(centre, _emData, ref _bData);
            var m = ctx.MapSubresource(_em, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); SharpDX.Utilities.Write<float>(m.DataPointer, _emData, 0, _emData.Length); ctx.UnmapSubresource(_em, 0);
            if (nb > 0) { m = ctx.MapSubresource(_bb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); SharpDX.Utilities.Write<float>(m.DataPointer, _bData, 0, nb * 8); ctx.UnmapSubresource(_bb, 0); }
            return RecordsLive == 0 && nb == 0 ? -1 : nb;
        }

        /// <summary>Game-free (the Lab runs it): the records as D_Em's floats (Slots x 16) and this frame's births as D_Births' (8 a drop),
        /// relative to the planet's centre 'centre'; returns the births and sets RecordsLive / BodiesLive.</summary>
        internal static int Pack(Vector3D centre, float[] _emData, ref float[] _bData)
        {
            int nb, live = 0, bodies = 0; double now = Now;
            lock (_lock)
            {
                Array.Clear(_emData, 0, _emData.Length);
                for (int i = 0; i < Slots; i++)
                {
                    var r = _r[i]; if (!r.Used) continue;
                    if (now - r.Last > Keep) { _r[i].Used = false; continue; }
                    if (Vector3D.DistanceSquared(r.Centre, centre) > 1) { Stale++; continue; }     // another planet's: not drawn here
                    bool body = r.Half > 0 && now - r.Seen <= BodyFresh;
                    var a = r.At - r.Centre; int o = 16 * i; live++; if (body) bodies++;
                    _emData[o] = (float)a.X; _emData[o + 1] = (float)a.Y; _emData[o + 2] = (float)a.Z; _emData[o + 3] = body ? 1 : 2;
                    var up = Vector3D.Normalize(a); _emData[o + 4] = (float)up.X; _emData[o + 5] = (float)up.Y; _emData[o + 6] = (float)up.Z; _emData[o + 7] = (float)r.Depth;
                    _emData[o + 8] = (float)r.Cur.X; _emData[o + 9] = (float)r.Cur.Y; _emData[o + 10] = (float)r.Cur.Z; _emData[o + 11] = (float)r.Reach;
                    _emData[o + 12] = (float)r.Rel.X; _emData[o + 13] = (float)r.Rel.Y; _emData[o + 14] = (float)r.Rel.Z; _emData[o + 15] = (float)r.Half;
                }
                nb = _birthRec.Count;
                for (int b = 0; b < nb; b++)
                {
                    int o = 8 * b, rec = _birthRec[b];
                    for (int q = 0; q < 7; q++) _bData[o + q] = _births[7 * b + q];
                    _bData[o + 7] = BitConverter.ToSingle(BitConverter.GetBytes((uint)(1 | (3 << 2) | ((256 + rec) << 4))), 0);   // born spray (D_FStep classifies it), a splash's, its record
                }
                _births.Clear(); _birthRec.Clear();
            }
            RecordsLive = live; BodiesLive = bodies;
            return nb;
        }

        static double _lastCliffSprayTime = -10.0;
        static int _cliffSprayCursor;

        /// <summary>Game-free: true when a steep windward rock face (cliffW &gt; 0.65) receives an active breaking surge.</summary>
        internal static bool ShouldEmitCliffSpray(float cliffW, float windward, float surge01)
        {
            return cliffW > 0.65f && windward > 0.25f && surge01 > 0.58f;
        }

        /// <summary>Game-free: compute upward + seaward rebound spray velocity (m/s) for cliff-impact bursts.</summary>
        internal static Vector3D ComputeCliffSprayVelocity(Vector3D up, Vector3D shoreInwardWorld, float cliffW, float windward, float u10, int seed)
        {
            double speed = Math.Max(2.5, Math.Min(11.5, (2.2 + 0.35 * u10) * (0.55 + 0.45 * cliffW) * (0.50 + 0.50 * windward)));
            Vector3D offshore = -shoreInwardWorld;
            Vector3D tang = Vector3D.Cross(up, offshore);
            if (tang.LengthSquared() < 1e-6) tang = Vector3D.Zero; else tang = Vector3D.Normalize(tang);
            uint h = unchecked((uint)(seed * 747796405 + 2891336453));
            h = ((h >> ((int)(h >> 28) + 4)) ^ h) * 277803737u;
            double j0 = ((h & 0xFFFFu) / 65535.0) - 0.5;
            double j1 = (((h >> 16) & 0xFFFFu) / 65535.0) - 0.5;
            return up * (speed * (0.85 + 0.35 * j0)) + offshore * (speed * (0.48 + 0.25 * j1)) + tang * (speed * 0.40 * j0);
        }

        static float HalfToFloat(ushort h)
        {
            int s = (h >> 15) & 1;
            int e = (h >> 10) & 31;
            int m = h & 1023;
            float v;
            if (e == 0) v = (float)(m * (1.0 / 16777216.0));
            else if (e == 31) v = m == 0 ? float.PositiveInfinity : float.NaN;
            else v = (float)((1.0 + m * (1.0 / 1024.0)) * Math.Pow(2.0, e - 15));
            return s != 0 ? -v : v;
        }

        static bool SampleFineRelGround(SheetLake sheet, double cxM, double cyM, out float relH)
        {
            relH = 0f;
            if (sheet == null || sheet.Grid == null || sheet.Band == null || sheet.FineBlock == null || sheet.FineAtlas == null || sheet.Sub <= 1)
                return false;
            var g = sheet.Grid;
            int n = g.N, S = sheet.Sub;
            double u = cxM / g.Cell, v = cyM / g.Cell;
            int cx = (int)Math.Floor(u), cy = (int)Math.Floor(v);
            if (cx < 0 || cy < 0 || cx >= n || cy >= n) return false;
            int ci = cx + n * cy;
            if (!sheet.Band[ci]) return false;
            int blk = sheet.FineBlock[ci] - 1;
            if (blk < 0) return false;
            int fx = Math.Max(0, Math.Min(S - 1, (int)Math.Floor((u - cx) * S)));
            int fy = Math.Max(0, Math.Min(S - 1, (int)Math.Floor((v - cy) * S)));
            int width = GpuData.FineRow * S;
            int ix = (blk % GpuData.FineRow) * S + fx;
            int iy = (blk / GpuData.FineRow) * S + fy;
            int idx = iy * width + ix;
            if ((uint)idx >= (uint)sheet.FineAtlas.Length) return false;
            relH = HalfToFloat(sheet.FineAtlas[idx]);
            return !float.IsNaN(relH) && !float.IsInfinity(relH);
        }

        /// <summary>Zero-alloc game-thread cliff-impact spray emitter: probes the nearest windward shoreline around the camera
        /// at ~6 Hz using 2 m FineAtlas waterline walk + slope (M5) and emits 4-6 GPU diffuse spray droplets whenever
        /// steep rock (cliffW &gt; 0.65) meets a windward wave surge.</summary>
        internal static void TryEmitCliffSpray(WaterLake lake, Vector3D camPos, double time, float swashPhaseRad)
        {
            if (!Take || lake == null || lake.Sheet == null || lake.Sheet.Grid == null) return;
            var sf = lake.Sheet.PrebuiltShore;
            if (sf == null || !sf.HasShore) return;
            double dt = time - _lastCliffSprayTime;
            if (dt >= 0.0 && dt < 0.16) return;
            _lastCliffSprayTime = time;
            var g = lake.Sheet.Grid;
            Vector3D rel = camPos - lake.Centre;
            double r = rel.Length();
            if (r < 10.0) return;
            var uv = g.UV(rel);
            double cx = uv.X * g.Cell, cy = uv.Y * g.Cell;
            float distM, inX, inY;
            if (!sf.SampleSmoothed(cx, cy, out distM, out inX, out inY)) return;
            if (distM < -40f || distM > 140f) return;
            // Walk along shore-inward direction to the real waterline using 2 m FineAtlas samples (M5)
            double step = Math.Max(0.0, Math.Min(90.0, distM));
            double sx = cx + inX * step, sy = cy + inY * step;
            float fineStepM = lake.Sheet.Sub > 1 ? (float)(g.Cell / lake.Sheet.Sub) : 2.0f;
            float relAt;
            if (SampleFineRelGround(lake.Sheet, sx, sy, out relAt))
            {
                double dirSign = relAt < 0f ? 1.0 : -1.0;
                for (int k = 0; k < 16; k++)
                {
                    double nx = sx + inX * (dirSign * fineStepM);
                    double ny = sy + inY * (dirSign * fineStepM);
                    float nextRel;
                    if (!SampleFineRelGround(lake.Sheet, nx, ny, out nextRel)) break;
                    if ((relAt < 0f && nextRel >= 0f) || (relAt >= 0f && nextRel < 0f))
                    {
                        double frac = Math.Abs(nextRel - relAt) > 1e-4f ? Math.Abs(relAt) / Math.Abs(nextRel - relAt) : 0.5;
                        sx = sx + (nx - sx) * frac;
                        sy = sy + (ny - sy) * frac;
                        break;
                    }
                    sx = nx; sy = ny; relAt = nextRel;
                }
            }
            float bedSlope;
            float hPx, hMx, hPy, hMy;
            if (SampleFineRelGround(lake.Sheet, sx + fineStepM, sy, out hPx)
                && SampleFineRelGround(lake.Sheet, sx - fineStepM, sy, out hMx)
                && SampleFineRelGround(lake.Sheet, sx, sy + fineStepM, out hPy)
                && SampleFineRelGround(lake.Sheet, sx, sy - fineStepM, out hMy))
            {
                double inv2h = 0.5 / Math.Max(0.5, fineStepM);
                double fgx = (hPx - hMx) * inv2h, fgy = (hPy - hMy) * inv2h;
                bedSlope = (float)Math.Sqrt(fgx * fgx + fgy * fgy);
            }
            else
            {
                double gx, gy;
                SurfaceFrame.Ground(lake.Sheet, sx / g.Cell, sy / g.Cell, out gx, out gy);
                bedSlope = (float)Math.Sqrt(gx * gx + gy * gy);
            }
            float cliffW = Math.Max(0f, Math.Min(1f, (bedSlope - 0.8f) / 0.4f));
            double ang = lake.WindAngle;
            float wx = (float)Math.Cos(ang), wy = (float)Math.Sin(ang);
            float windward = inX * wx + inY * wy;
            float u10 = lake.Waves != null ? (float)lake.Waves.U10 : 6f;
            float surge01 = 0.5f + 0.5f * (float)Math.Cos(swashPhaseRad + 0.42f * (float)Math.Sin(swashPhaseRad) - 0.34f * (1f - (float)Math.Cos(swashPhaseRad)));
            if (!ShouldEmitCliffSpray(cliffW, windward, surge01)) return;
            Vector3D dir = g.Dir(sx / g.Cell, sy / g.Cell);
            Vector3D impactWorld = lake.Centre + dir * (g.R0 + lake.Sheet.Level + 0.35);
            if (Vector3D.DistanceSquared(impactWorld, camPos) > 120.0 * 120.0) return;
            Vector3D inWorld = Vector3D.Normalize(g.E1 * inX + g.E2 * inY);
            int rec = PlaneAt(impactWorld, 14.0, lake.Centre, 4.0);
            if (rec < 0) return;
            int count = cliffW > 0.85f ? 6 : 4;
            int seedBase = ++_cliffSprayCursor * 17;
            for (int k = 0; k < count; k++)
            {
                Vector3D vel = ComputeCliffSprayVelocity(dir, inWorld, cliffW, windward, u10, seedBase + k);
                Drop(rec, impactWorld + dir * (0.15 + 0.08 * k), vel);
            }
        }

        internal static string Describe()
        {
            return "records live " + RecordsLive + " (bodies " + BodiesLive + "), bodies sent " + Bodies + ", drops sent " + Born + ", over the frame's cap " + Dropped + ", other planet " + Stale + ", splashes off the water " + NoWater;
        }
    }
}
