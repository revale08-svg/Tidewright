// 2026-11-08 THE NEAR-SHORE WATER IN THE GAME (GpuSurf's kernels): where its window lies, its seabed, and its steps on the GPU.
//
// THE WINDOW. GpuSurf.N x N columns of Dx = 2 m (512 m), in the sea tile's plane, round the camera, its corner on whole cells. It is laid
// again (and starts again from the sea outside, faded in over FadeIn seconds so the change does not pop) when the camera is more than
// Recentre metres from its centre. It runs only where there is a shore to run for: some water in it shallower than ShoreDepth (the
// open sea, where the sea outside is already right, costs nothing).
// THE BED. Read straight from the planet's heightmap (GpuWakeDepth's read, SheetLakes.Surf.Height: off the game thread), N x N reads on a
// worker, published to the render thread when done: bed = the ground's radius - the sea's level (m; under 0: under water).
// THE STEP (render thread, the water's own context, before its draws -- as GpuWake): per frame dt (at most 1/30 s), split into substeps by
// the deepest water's long-wave speed (Basin.Step's CFL: half a column a substep); each substep: S_Fill (the sea outside, at the
// relaxation zone: what the shader draws there), then GpuSurf's kernels in order; per frame S_Out (the draw's texture).
// The relaxation zone is the window's outer RelaxCells columns (Jacobsen et al. 2012's weight): the sea comes in there and what goes out
// is taken up.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX;
using SharpDX.Direct3D11;
using VRageMath;
using DxDevice = SharpDX.Direct3D11.Device;
using DxBuffer = SharpDX.Direct3D11.Buffer;
using Vector3D = VRageMath.Vector3D;

namespace HopelessWater
{
    internal static class GpuSurfDrive
    {
        internal const float Dx = 2f;
        internal const double Recentre = 128;           // m from the window's centre before it is laid again (a quarter of the window)
        internal const double ShoreDepth = 20;          // m: the window runs when some of its water is shallower than this
        internal const int RelaxCells = 24;             // the relaxation zone (48 m: about a wavelength of the long cascade's shorter waves)
        internal const float FadeIn = 3f;               // s: a new window fades in over this (the sea outside fades out)
        /// <summary>Deep water is held to the sea outside as well: the one-layer model (its vertical velocity linear over the depth) is
        /// right while the waves are long against the depth -- Yamazaki et al. 2009's dispersion w^2 = g k^2 h / (1 + (kh)^2 / 4) is within
        /// 5 % of Airy's to kh ~ 1.5 and 40 % slow at kh 12 (a 100 m wave in 200 m of water). So water deeper than RelaxDeep follows the
        /// sea outside exactly, water shallower than FreeDepth is free, and between them Jacobsen's weight hands over: the waves come in
        /// through the deep water as the sea outside draws them and the model takes over where they start to feel the bottom (kh 1 for a
        /// 60 m wave at 10 m).</summary>
        internal const double FreeDepth = 10, RelaxDeep = 30;
        internal static volatile bool OceanSolverEnabled = false;
        internal static volatile bool Off;              // fault isolation; /water surf on retries

        internal sealed class Window
        {
            internal int Ci, Cj;                        // the corner, in cells of Dx in the plane
            internal float[] Bed = new float[GpuSurf.N * GpuSurf.N];
            internal float[] Rlx = new float[GpuSurf.N * GpuSurf.N];
            internal object Key; internal int Serial; internal double Level; internal TangentGrid Grid; internal VRageMath.Vector3D Centre;   // 2026-11-10 the plane and the planet (GpuDiffuse: the bricks)
            internal bool Run;                          // there is a shore to run for
            internal int Wet, Shallow, Dry, Shore, Cliff, Samples, Generation; internal double MaxDepth, Ms, Steepest;
            internal string Note;
        }

        internal const int Strip = 64;               // cells: one 128 m slide of the 512 m window
        static readonly Window[] Ring = { new Window(), new Window(), new Window(), new Window() };
        static int _ring, _gen;
        sealed class SurfJob { internal Window Result; internal string Error; internal volatile bool Done; internal object Key; }
        static volatile Window _pub;
        static readonly int[] _readRefs = new int[4];
        static readonly object SlotGate = new object();
        static SurfJob _job; static object _key; static int _serial; static double _cx = double.NaN, _cy = double.NaN;
        static bool _catchingUp;
        internal static int Builds, LastSamples; internal static string Note = "not laid yet";
        internal static Window Published { get { return _pub; } }

        /// <summary>Render thread. Lease the published window under the writer's lock if it still matches expectedKey. The game thread must not call this.</summary>
        internal static bool TryAcquireRead(object expectedKey, out Window win, out int slot)
        {
            win = null; slot = -1;
            lock (SlotGate)
            {
                var w = _pub;
                if (w == null || (expectedKey != null && !ReferenceEquals(w.Key, expectedKey))) return false;
                for (int i = 0; i < Ring.Length; i++)
                {
                    if (!ReferenceEquals(Ring[i], w)) continue;
                    _readRefs[i]++;
                    win = w;
                    slot = i;
                    return true;
                }
            }
            return false;
        }

        internal static void ReleaseRead(int slot)
        {
            if (slot < 0 || slot >= _readRefs.Length) return;
            lock (SlotGate) { if (_readRefs[slot] > 0) _readRefs[slot]--; }
        }

        internal static bool Inline;

        internal static void Reset()
        {
            lock (SlotGate) { _pub = null; }
            _job = null; _key = null; _cx = double.NaN; _cur = null; _curGen = 0; _catchingUp = false;
            BedReadDrive.RequestRelease();
        }

        static Window Take()
        {
            lock (SlotGate)
            {
                for (int n = 0; n < Ring.Length; n++)
                {
                    int i = _ring;
                    _ring = (_ring + 1) % Ring.Length;
                    var into = Ring[i];
                    if (!ReferenceEquals(into, _pub) && _readRefs[i] == 0 && !ReferenceEquals(into, _cur)) return into;
                }
            }
            return null;
        }

        internal static int SlideSamples(int dci, int dcj)
        {
            int n = GpuSurf.N, ax = Math.Abs(dci), ay = Math.Abs(dcj);
            if (ax == 0 && ay == 0) return 0;
            if (ax >= n || ay >= n) return n * n;
            if (ay == 0) return n * ax;
            if (ax == 0) return n * ay;
            return n * ax + (n - ax) * ay;
        }

        /// <summary>Clamp a recenter to one strip so a 128 m trigger reuses 192 of 256 cells, not a 128-cell / 50% jump.</summary>
        internal static void ClampSlide(int prevI, int prevJ, ref int ci, ref int cj)
        {
            int dci = ci - prevI, dcj = cj - prevJ;
            if (dci > Strip) ci = prevI + Strip;
            else if (dci < -Strip) ci = prevI - Strip;
            if (dcj > Strip) cj = prevJ + Strip;
            else if (dcj < -Strip) cj = prevJ - Strip;
        }

        /// <summary>The game thread, each frame: the window for the sea tile's plane (lake, key) at its level (m from the centre), round the
        /// camera at plane point (cx, cy).</summary>
        internal static void Tick(WaterLake lake, object key, double level, double cx, double cy)
        {
            if (!OceanSolverEnabled || Off || lake == null || lake.Sheet == null || double.IsNaN(level) || level <= 0) return;
            if (!ReferenceEquals(key, _key)) { _key = key; _pub = null; _cx = double.NaN; _catchingUp = false; }
            var j = _job;
            if (j != null)
            {
                if (!j.Done) return;
                _job = null;
                if (j.Error == null && j.Result != null && ReferenceEquals(j.Result.Key, _key)) { _pub = j.Result; Builds++; Note = j.Result.Note; LastSamples = j.Result.Samples; }
                else if (j.Error != null) Note = j.Error;
            }
            var w = _pub;
            int wantCi = (int)Math.Floor(cx / Dx) - GpuSurf.N / 2, wantCj = (int)Math.Floor(cy / Dx) - GpuSurf.N / 2;
            bool jumped = !double.IsNaN(_cx) && Math.Max(Math.Abs(cx - _cx), Math.Abs(cy - _cy)) >= Recentre;
            bool need = double.IsNaN(_cx) || jumped || _catchingUp
                     || (w == null && _job == null && !double.IsNaN(_cx) && Math.Abs(cx - _cx) + Math.Abs(cy - _cy) > Recentre / 4);
            if (!need) return;
            bool useMap = GpuWakeDepth.UsesHeightmap;
            PlanetSurface surf = useMap ? SheetLakes.Surf : null;
            if (useMap && surf == null) return;
            int ci = wantCi, cj = wantCj;
            var prev = _pub;
            int rawCi = ci, rawCj = cj;
            if (prev != null) ClampSlide(prev.Ci, prev.Cj, ref ci, ref cj);
            if (prev != null && (ci != rawCi || cj != rawCj)) _catchingUp = true;
            var g = lake.Sheet.Grid; var centre = lake.Centre; var k = _key; int serial = ++_serial; int gen = ++_gen;
            Func<Vector3D, Vector3D, double> ground = useMap ? (Func<Vector3D, Vector3D, double>)((c, d) => GpuWakeDepth.SampleHeightmap(surf, c, d)) : GpuWakeDepth.Ground;
            var job = new SurfJob { Key = k };
            Action build = () =>
            {
                try
                {
                    var slot = Take();
                    if (slot == null) job.Error = "no free bed slot";
                    else
                    {
                        var made = Build(g, centre, level, ci, cj, k, serial, ground, slot, prev);
                        if (made != null) made.Generation = gen;
                        job.Result = made;
                    }
                }
                catch (Exception ex) { job.Error = "the bed's build failed: " + ex.Message; }
                job.Done = true;
            };
            if (Inline) build();
            else if (!BedReadDrive.Post(build, useMap ? surf : null)) return;
            if (double.IsNaN(_cx) || prev == null) { _cx = (ci + GpuSurf.N / 2) * Dx; _cy = (cj + GpuSurf.N / 2) * Dx; }
            else { _cx += (ci - prev.Ci) * Dx; _cy += (cj - prev.Cj) * Dx; }
            if (_catchingUp && Math.Max(Math.Abs(cx - _cx), Math.Abs(cy - _cy)) < 64) _catchingUp = false;
            if (Inline)
            {
                _job = null;
                if (job.Error == null && job.Result != null && ReferenceEquals(job.Result.Key, _key)) { _pub = job.Result; Builds++; Note = job.Result.Note; LastSamples = job.Result.Samples; }
                else if (job.Error != null) Note = job.Error;
            }
            else _job = job;
        }

        /// <summary>The window's bed and relaxation weights (any thread). into/prev: the triple-buffer slot and the published window to slide.</summary>
        internal static Window Build(TangentGrid g, Vector3D centre, double level, int ci, int cj, object key, int serial, Func<Vector3D, Vector3D, double> ground = null, Window into = null, Window prev = null)
        {
            if (ground == null) ground = GpuWakeDepth.Ground;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = GpuSurf.N;
            var w = into ?? new Window();
            w.Ci = ci; w.Cj = cj; w.Key = key; w.Serial = serial; w.Level = level; w.Grid = g; w.Centre = centre;
            w.Wet = w.Shallow = w.Dry = w.Shore = w.Cliff = w.Samples = 0; w.MaxDepth = w.Steepest = 0; w.Note = null; w.Run = false;
            int dci = n, dcj = n;
            bool slide = prev != null && prev.Bed != null && ReferenceEquals(prev.Grid, g) && prev.Level == level && prev.Note != null && prev.Note.IndexOf("no heightmap") < 0;
            if (slide) { dci = ci - prev.Ci; dcj = cj - prev.Cj; slide = SlideSamples(dci, dcj) < n * n; }
            for (int jj = 0; jj < n; jj++)
                for (int ii = 0; ii < n; ii++)
                {
                    int c = ii + n * jj;
                    int si = ii + dci, sj = jj + dcj;
                    bool reuse = slide && si >= 0 && sj >= 0 && si < n && sj < n;
                    float bed;
                    if (reuse) bed = prev.Bed[si + n * sj];
                    else
                    {
                        double x = (ci + ii + 0.5) * Dx, y = (cj + jj + 0.5) * Dx;
                        double gr = ground(centre, g.Dir(x / g.Cell, y / g.Cell));
                        if (double.IsNaN(gr)) { w.Note = "no heightmap under the window"; w.Ms = sw.Elapsed.TotalMilliseconds; w.Samples = LastSamples = w.Samples; return w; }
                        bed = (float)(gr - level);
                        w.Samples++;
                    }
                    w.Bed[c] = bed;
                    if (bed < 0) { w.Wet++; if (-bed < ShoreDepth) w.Shallow++; w.MaxDepth = Math.Max(w.MaxDepth, -bed); } else w.Dry++;
                    w.Rlx[c] = RelaxWeight(ii, jj, bed);
                }
            int shore = 0, cliff = 0; double steep = 0;
            for (int jj = 0; jj < n; jj++)
                for (int ii = 0; ii < n; ii++)
                {
                    int c = ii + n * jj; if (w.Bed[c] >= 0) continue;
                    int q0 = ii + 1 < n ? c + 1 : -1, q1 = jj + 1 < n ? c + n : -1, q2 = ii > 0 ? c - 1 : -1, q3 = jj > 0 ? c - n : -1;
                    Face(q0, c, w, ref shore, ref cliff, ref steep);
                    Face(q1, c, w, ref shore, ref cliff, ref steep);
                    Face(q2, c, w, ref shore, ref cliff, ref steep);
                    Face(q3, c, w, ref shore, ref cliff, ref steep);
                }
            w.Shore = shore; w.Cliff = cliff; w.Steepest = steep;
            w.Run = w.Shallow > 0 && w.Wet > n * n / 50;
            w.Ms = sw.Elapsed.TotalMilliseconds;
            LastSamples = w.Samples;
            w.Note = "window " + n + "^2 of " + Dx + " m at cell (" + ci + ", " + cj + "): " + w.Wet + " wet (" + w.Shallow + " under " + ShoreDepth + " m, deepest " + w.MaxDepth.ToString("0.0") + " m), "
                   + w.Dry + " dry; the bed: " + w.Shore + " shore faces (wet beside dry), steepest wet slope 1:" + (w.Steepest > 0 ? (1 / w.Steepest).ToString("0.0") : "-") + ", " + w.Cliff + " cliff faces (steeper than 1:1: a wall to the waves); " + (w.Run ? "RUNS" : "idle (no shore in it)") + "; bed read in " + w.Ms.ToString("0") + " ms (" + w.Samples + " heightmap reads)";
            return w;
        }

        static void Face(int q, int c, Window w, ref int shore, ref int cliff, ref double steep)
        {
            if (q < 0) return;
            double rise = Math.Abs(w.Bed[q] - w.Bed[c]) / Dx;
            if (w.Bed[q] >= 0) shore++;
            if (rise > 1) cliff++; else if (rise > steep) steep = rise;
        }

        /// <summary>The relaxation weight of window column (ii, jj) over a bed at bed (m): the outer RelaxCells, and water deeper than
        /// FreeDepth (the Lab's beach uses the same).</summary>
        internal static float RelaxWeight(int ii, int jj, float bed)
        {
            int n = GpuSurf.N, e = Math.Min(Math.Min(ii, jj), Math.Min(n - 1 - ii, n - 1 - jj));
            float edge = e >= RelaxCells ? 1f : GpuSurf.Relax((e + 0.5) / RelaxCells);
            float deep = bed >= -FreeDepth ? 1f : GpuSurf.Relax((RelaxDeep + bed) / (RelaxDeep - FreeDepth));
            return Math.Min(edge, deep);
        }

        /// <summary>The substeps for one frame of dt: half a column a substep at the deepest water's long-wave speed and 3 m/s of flow
        /// (Basin.Step's CFL), at most 4.</summary>
        internal static int Substeps(double dt, double maxDepth, double g)
        {
            int s = (int)Math.Ceiling(dt * (Math.Sqrt(g * Math.Max(0.1, maxDepth)) + 3) / (0.5 * Dx));
            return Math.Max(1, Math.Min(4, s));
        }

        // ================================================================== the render thread
        static ComputeShader[] _cs; static ComputeShader _fill;
        static DxBuffer _bed, _src, _tgt, _rlx, _up, _cb, _fillCb;
        static DxBuffer[] _st;                                   // D, UV, UV2, Qf, Nh, C1, C2
        static ShaderResourceView _bedSrv, _srcSrv, _tgtSrv, _rlxSrv, _outSrv;
        static UnorderedAccessView[] _uav; static UnorderedAccessView _tgtUav;
        static Texture2D _out;
        static bool _tried; internal static bool Ready; internal static string Fault;
        static Window _cur; static int _curGen; static double _start = double.NaN, _lastT = double.NaN;
        internal static ShaderResourceView[] DiffInputs; internal static float LastDt;   // 2026-11-10 the diffuse particles: the window's buffers, the step's dt this frame (0: none)
        internal static long Steps, SubsTotal, Frames, Resets; internal static int LastSub; internal static float Weight;
        static readonly float[] _fillData = new float[4];

        /// <summary>Make the kernels and buffers (render thread, once the background compile is done). main: GpuSurf.Entries' bytecode;
        /// fill: S_Fill's (GpuSurf.FillSource).</summary>
        internal static bool Ensure(DxDevice dev, Func<int, byte[]> main, byte[] fill)
        {
            if (Ready) return true;
            if (_tried) return false;
            _tried = true;
            try
            {
                _cs = new ComputeShader[GpuSurf.Entries.Length];
                for (int e = 0; e < _cs.Length; e++)
                {
                    var b = main(e);
                    if (b == null) { Fault = GpuSurf.Entries[e] + " did not compile"; Log.Line("gpu water: the near-shore water OFF -- " + Fault); return false; }
                    _cs[e] = new ComputeShader(dev, b);
                }
                if (fill == null) { Fault = "S_Fill did not compile"; Log.Line("gpu water: the near-shore water OFF -- " + Fault); return false; }
                _fill = new ComputeShader(dev, fill);
                int n = GpuSurf.N * GpuSurf.N;
                Func<int, bool, DxBuffer> sb = (stride, uav) => new DxBuffer(dev, new BufferDescription { SizeInBytes = n * stride, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | (uav ? BindFlags.UnorderedAccess : BindFlags.None), OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = stride });
                _bed = sb(4, false); _src = sb(4, false); _rlx = sb(4, false); _tgt = sb(16, true);
                _bedSrv = new ShaderResourceView(dev, _bed); _srcSrv = new ShaderResourceView(dev, _src); _rlxSrv = new ShaderResourceView(dev, _rlx);
                _tgtSrv = new ShaderResourceView(dev, _tgt); _tgtUav = new UnorderedAccessView(dev, _tgt);
                // the upload buffer for the bed and the weights (dynamic, copied into the default ones: a deferred context keeps a dynamic
                // resource's contents for one command list only -- GpuWater.FftUpload)
                _up = new DxBuffer(dev, new BufferDescription { SizeInBytes = n * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4 });
                var strides = new[] { 4, 8, 8, 16, 16, 16, 16 };
                _st = new DxBuffer[7]; _uav = new UnorderedAccessView[8];
                for (int k = 0; k < 7; k++) { _st[k] = sb(strides[k], true); _uav[k] = new UnorderedAccessView(dev, _st[k]); }
                _out = new Texture2D(dev, new Texture2DDescription { Width = GpuSurf.N, Height = GpuSurf.N, ArraySize = 1, MipLevels = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess });
                _outSrv = new ShaderResourceView(dev, _out); _uav[7] = new UnorderedAccessView(dev, _out);
                DiffInputs = new[] { _bedSrv, new ShaderResourceView(dev, _st[0]), new ShaderResourceView(dev, _st[1]), new ShaderResourceView(dev, _st[3]), new ShaderResourceView(dev, _st[4]) };   // 2026-11-10 GpuDiffuse reads them (t0-t4)
                _cb = new DxBuffer(dev, new BufferDescription { SizeInBytes = 64, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                _fillCb = new DxBuffer(dev, new BufferDescription { SizeInBytes = 16, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                Ready = true;
                Log.Line("gpu water: the near-shore water ready -- " + _cs.Length + " kernels + S_Fill; a window of " + GpuSurf.N + "^2 x " + Dx + " m, " + GpuSurf.Sweeps + " pressure sweeps a substep");
                return true;
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("gpu water: the near-shore water OFF -- " + ex); return false; }
        }

        static void DropGpu(IDisposable d) { if (d == null) return; try { d.Dispose(); } catch { } }

        /// <summary>Device NativePointer changed: drop every DX11 object so Ensure recreates them on the new device.</summary>
        internal static void DropDeviceGpu()
        {
            Ready = false;
            _tried = false;
            if (_cs != null) foreach (var s in _cs) DropGpu(s);
            _cs = null;
            DropGpu(_fill); _fill = null;
            if (DiffInputs != null)
            {
                for (int i = 0; i < DiffInputs.Length; i++)
                    if (DiffInputs[i] != _bedSrv) DropGpu(DiffInputs[i]);
            }
            DiffInputs = null;
            DropGpu(_bedSrv); DropGpu(_srcSrv); DropGpu(_tgtSrv); DropGpu(_rlxSrv); DropGpu(_outSrv); DropGpu(_tgtUav);
            _bedSrv = _srcSrv = _tgtSrv = _rlxSrv = _outSrv = null; _tgtUav = null;
            if (_uav != null) foreach (var u in _uav) DropGpu(u);
            _uav = null;
            if (_st != null) foreach (var s in _st) DropGpu(s);
            _st = null;
            DropGpu(_bed); DropGpu(_src); DropGpu(_tgt); DropGpu(_rlx); DropGpu(_up); DropGpu(_cb); DropGpu(_fillCb); DropGpu(_out);
            _bed = _src = _tgt = _rlx = _up = _cb = _fillCb = null; _out = null;
            _cur = null; _curGen = 0; Weight = 0; LastDt = 0; _start = double.NaN; _lastT = double.NaN;
        }

        static void UploadTo(DeviceContext ctx, DxBuffer dst, float[] data)
        {
            var box = ctx.MapSubresource(_up, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            Utilities.Write(box.DataPointer, data, 0, data.Length); ctx.UnmapSubresource(_up, 0);
            ctx.CopyResource(_up, dst);
        }

        /// <summary>The surface for the draw (t50), or null.</summary>
        internal static ShaderResourceView Field { get { return Ready && _cur != null && Weight > 0 ? _outSrv : null; } }

        /// <summary>One frame of the window on ctx, for the sea body whose constant buffer (b12, hwCb) and Fourier sea (fftSrv) are bound for
        /// its draw; w: the published window (the game thread's); t: the water's time. Fills GpuWake.RenderCb's HW_NhL / HW_NhOn.</summary>
        internal static void Step(DeviceContext ctx, Window w, DxBuffer hwCb, ShaderResourceView fftSrv, double t, float g, GpuDiffuse.Skim skim)
        {
            int at = GpuWake.SurfCbAt;
            GpuWake.RenderCb[at + 4] = 0; Weight = 0; LastDt = 0;
            if (!OceanSolverEnabled || Off) return;
            bool shore = Ready && !Off && ctx != null && w != null && w.Run && hwCb != null;
            if (!shore)
            {
                if (ctx != null && w != null && skim.On > 0.5f && fftSrv != null && GpuDiffuseDrive.Ready)
                {
                    double idle = double.IsNaN(_lastT) ? 1 / 60.0 : t - _lastT; _lastT = t;
                    if (idle > 0) GpuDiffuseDrive.Step(ctx, null, (float)Math.Min(idle, 1 / 30.0), g, w, skim, fftSrv);
                }
                _cur = w != null && w.Run ? _cur : null;
                return;
            }
            var cs0 = ctx.ComputeShader.Get();
            var srv0 = ctx.ComputeShader.GetShaderResources(0, 4);
            var uav0 = ctx.ComputeShader.GetUnorderedAccessViews(0, 8);
            var cb0 = ctx.ComputeShader.GetConstantBuffers(0, 1);
            var cb12 = ctx.ComputeShader.GetConstantBuffers(12, 1);
            var fft0 = ctx.ComputeShader.GetShaderResources(46, 1);
            try
            {
                var c = ctx.ComputeShader;
                int groups = GpuSurf.N / 16;
                bool fresh = w.Generation != _curGen;
                // the sea outside, at the window's columns (S_Fill: needs the water's constant buffer and the Fourier sea)
                Action fillTgt = () =>
                {
                    _fillData[0] = w.Ci * Dx; _fillData[1] = w.Cj * Dx; _fillData[2] = Dx; _fillData[3] = 0;
                    var fb = ctx.MapSubresource(_fillCb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                    Utilities.Write(fb.DataPointer, _fillData, 0, 4); ctx.UnmapSubresource(_fillCb, 0);
                    c.SetConstantBuffer(0, _fillCb); c.SetConstantBuffer(12, hwCb);
                    c.SetShaderResources(0, new ShaderResourceView[4]);   // S_Tgt leaves t2 before it is written as u0
                    c.SetShaderResource(0, _bedSrv); c.SetShaderResource(46, fftSrv);
                    c.SetUnorderedAccessView(0, _tgtUav);
                    c.Set(_fill); ctx.Dispatch(groups, groups, 1);
                    c.SetUnorderedAccessView(0, null); c.SetShaderResource(46, null);
                };
                Action bindMain = () =>
                {
                    c.SetConstantBuffer(0, _cb);
                    c.SetShaderResources(0, _bedSrv, _srcSrv, _tgtSrv, _rlxSrv);
                    c.SetUnorderedAccessViews(0, _uav);
                };
                Action<float[]> setCb = cb => { var b = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); Utilities.Write(b.DataPointer, cb, 0, cb.Length); ctx.UnmapSubresource(_cb, 0); };
                double dt = double.IsNaN(_lastT) ? 1 / 60.0 : t - _lastT; _lastT = t;
                if (fresh)
                {
                    UploadTo(ctx, _bed, w.Bed); UploadTo(ctx, _rlx, w.Rlx);
                    if (_src != null && Resets == 0) UploadTo(ctx, _src, new float[GpuSurf.N * GpuSurf.N]);
                    fillTgt(); bindMain();
                    setCb(GpuSurf.Cb(1 / 60f, g, Dx, 0.03f, 0, true));
                    c.Set(_cs[11]); ctx.Dispatch(groups, groups, 1);         // S_Reset
                    _cur = w; _curGen = w.Generation; _start = t; Resets++; dt = 0;
                }
                if (dt > 0)
                {
                    dt = Math.Min(dt, 1 / 30.0); LastDt = (float)dt;
                    int sub = Substeps(dt, w.MaxDepth, g); LastSub = sub;
                    var cb = GpuSurf.Cb((float)(dt / sub), g, Dx, 0.03f, 0, true, (float)Math.Exp(-dt / FftSea.TauWhitecap));
                    for (int s = 0; s < sub; s++)
                    {
                        fillTgt(); bindMain(); setCb(cb);
                        c.Set(_cs[0]); ctx.Dispatch(groups, groups, 1);
                        c.Set(_cs[1]); ctx.Dispatch(groups, groups, 1);
                        c.Set(_cs[2]); ctx.Dispatch(groups, groups, 1);
                        for (int k = 0; k < GpuSurf.Sweeps; k++) { c.Set(_cs[3]); ctx.Dispatch(groups, groups, 1); c.Set(_cs[4]); ctx.Dispatch(groups, groups, 1); }
                        for (int e = 5; e <= 8; e++) { c.Set(_cs[e]); ctx.Dispatch(groups, groups, 1); }
                        c.Set(_cs[10]); ctx.Dispatch(groups, groups, 1);       // S_Relax
                        SubsTotal++;
                    }
                    c.Set(_cs[9]); ctx.Dispatch(groups, groups, 1);            // S_Out
                    Steps++;
                }
                GpuTimer.Mark(ctx, 2);                                         // the near-shore water's own GPU time ends here
                if (LastDt > 0) try { GpuDiffuseDrive.Step(ctx, DiffInputs, LastDt, g, w, skim, fftSrv); } catch (Exception ex) { GpuDiffuse.On = false; GpuDiffuseDrive.Fault = "step: " + ex.Message; Log.Line("gpu water: diffuse particles OFF (the water goes on) -- " + ex); }   // 2026-11-10 spray, foam, bubbles on the same buffers (GpuTimer part 3)
                c.SetUnorderedAccessViews(0, new UnorderedAccessView[8]);
                c.SetShaderResources(0, new ShaderResourceView[4]);
                Frames++;
            }
            finally
            {
                ctx.ComputeShader.Set(cs0);
                ctx.ComputeShader.SetShaderResources(0, srv0);
                ctx.ComputeShader.SetUnorderedAccessViews(0, uav0);
                ctx.ComputeShader.SetConstantBuffers(0, cb0);
                ctx.ComputeShader.SetConstantBuffers(12, cb12);
                ctx.ComputeShader.SetShaderResources(46, fft0);
                foreach (var x in srv0) if (x != null) x.Dispose();
                foreach (var x in uav0) if (x != null) x.Dispose();
                foreach (var x in cb0) if (x != null) x.Dispose();
                foreach (var x in cb12) if (x != null) x.Dispose();
                foreach (var x in fft0) if (x != null) x.Dispose();
                if (cs0 != null) cs0.Dispose();
            }
            Weight = (float)Math.Max(0, Math.Min(1, (t - _start) / FadeIn));
            GpuWake.RenderCb[at] = w.Ci * Dx; GpuWake.RenderCb[at + 1] = w.Cj * Dx; GpuWake.RenderCb[at + 2] = Dx; GpuWake.RenderCb[at + 3] = 1f / (GpuSurf.N * Dx);
            GpuWake.RenderCb[at + 4] = Weight; GpuWake.RenderCb[at + 5] = RelaxCells;
        }

        internal static string Describe()
        {
            return (!OceanSolverEnabled ? "OFF (default; cellular shore foam active)" : Off ? "OFF -- " + Fault : !Ready ? "not compiled yet" : _cur == null ? "no window running" : "running, weight " + Weight.ToString("0.00"))
                 + "; " + Note + "; " + Steps + " steps, " + SubsTotal + " substeps (last frame " + LastSub + "), " + Resets + " windows laid, " + Builds + " beds read";
        }
    }
}
