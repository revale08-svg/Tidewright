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
        static readonly List<float> _births = new List<float>(); static readonly List<int> _birthRec = new List<int>();
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        static DxBuffer _em, _bb; internal static ShaderResourceView EmSrv, BirthSrv;
        static readonly float[] _emData = new float[Slots * 16]; static float[] _bData = new float[MaxBirths * 8];
        internal static int BodiesLive, RecordsLive; internal static long Born, Dropped, Bodies, Stale, NoWater;
        internal static Func<double> TestNow;            // the Lab: its own frame clock
        static double Now { get { var t = TestNow; return t != null ? t() : _clock.Elapsed.TotalSeconds; } }

        /// <summary>The particles are taken on the GPU (else the old CPU effects draw as before).</summary>
        internal static bool Take { get { return TestTake || (GpuDiffuse.On && GpuDiffuseDrive.Ready && EmSrv != null); } }
        internal static bool TestTake;                     // the Lab
        internal static void Reset() { lock (_lock) { Array.Clear(_r, 0, _r.Length); _births.Clear(); _birthRec.Clear(); } }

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

        internal static string Describe()
        {
            return "records live " + RecordsLive + " (bodies " + BodiesLive + "), bodies sent " + Bodies + ", drops sent " + Born + ", over the frame's cap " + Dropped + ", other planet " + Stale + ", splashes off the water " + NoWater;
        }
    }
}
