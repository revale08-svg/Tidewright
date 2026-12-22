// 2026-11-11 THE STREAMS IN CENTIMETRES, NEAR THE PLAYER, ON THE GPU (the Overlord: "i want the solver to work in cm not meters"; "a ribbon will
// never look right. that is not water"). Part 2 of the streams (part 1: Hydro's Stream1D, the 1D channel network).
//
// WHAT IT IS. A window of N x N = 512 x 512 cells of Dx = 5 cm (25.6 m; 1024 cost 10+ ms of GPU a frame) round the camera (first or third person), in Hydro's region plane,
// wherever a stream of Stream1D's runs within ReachM of the camera. In it the water is the 2D shallow-water equations -- GpuSurf's kernels, the
// near-shore water's (Stelling & Duinmeijer 2003's staggered momentum-conservative scheme, the CPU core's line for line), compiled with SN 1024,
// hydrostatic (the pressure solve off: at 5 cm the stream is shallow against its waves; kh << 1), Manning n 0.030 -- on the REAL ground,
// read at 10 cm and interpolated to 5 cm: the water runs between the stream's own banks, round its rocks and through its 30 cm gaps.
//   THE STREAM COMES IN AND GOES OUT through the window's edge: its outer RelaxCells (1.2 m) are drawn toward the 1D stream's own solution
//   (Jacobsen, Fuhrman & Fredsoe 2012's relaxation, as the near-shore water's), its level and velocity at the nearest node -- in this variant
//   the zone fills dry cells too (the stream comes in over a dry edge). The window starts from the 1D solution (S_Reset).
//   DRAWN by Hydro's own program (GpuHydro's vertex layout, mode 5, the flow map): a compute kernel (R_Mesh) writes the mesh straight from the
//   simulation (a vertex every 4 cells, 20 cm; corners beside the water carried on at its level into the bank, so the depth test against the
//   game's ground draws the waterline at the pixel), nothing read back, nothing on the game thread. While it draws, Stream1D does not draw its
//   2 m surface inside the window (Basin.FineI0..), so there is one water there, not two.
// Everything on the render thread's context (GpuWater, before Hydro's draw) and workers; the game thread only hands over the window's place.
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.Direct3D11;
using VRageMath;
using HopelessHydro;
using HopelessWorlds;
using DxDevice = SharpDX.Direct3D11.Device;
using DxBuffer = SharpDX.Direct3D11.Buffer;
using Vector3D = VRageMath.Vector3D;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace HopelessWater
{
    internal static class GpuStream
    {
        internal const int N = 512, Step = 4, M = N / Step;   // 2026-11-11 512 (25.6 m): the game log's GPU time at 1024 (12.6 ms with Hydro's draw) turned the GPU water off            // cells; the mesh's vertex every Step cells
        internal const float Dx = 0.05f;                                 // m (5 cm)
        internal const double GroundDx = 0.10;                           // m: the ground read every 10 cm, interpolated to 5 cm
        internal const double ReachM = 20, RecentreM = 6;                // a stream node within ReachM of the camera; laid again past RecentreM
        internal const int RelaxCells = 24;                              // 1.2 m
        internal const int MaxVerts = M * M * 6;
        internal const float WetDepth = 0.003f;                          // m: a cell drawn as water from this depth
        internal static bool Off;                                        // test switch / fallback (the 1D stream's 2 m surface)
        internal static string Fault, Note = "no stream near";
        internal static long Laid, Fills, Frames, SubsTotal; internal static int LastSub; internal static double BuildMs, FillMs;

        /// <summary>The variant of GpuSurf's kernels: SN 1024; the relaxation zone fills dry cells; a new window starts from the target.</summary>
        internal static string SimSource
        {
            get
            {
                string s = GpuSurf.Source.Replace("#define SN 256", "#define SN 512")
                    .Replace("    if (d <= S_C.z) return;\n    float4 t = S_Tgt[a];", "    float4 t = S_Tgt[a];")
                    .Replace("S_Dd[a] = bed < 0 ? max(0, max(e, bed) - bed) : 0;", "S_Dd[a] = max(0, e - bed);")
                    .Replace("float4(bed < 0 ? e : bed, 0, 0, 1000 * floor(max(0, -bed) * 100) / 100)", "float4(max(e, bed), 0, 0, 1000 * floor(max(0, e - bed) * 100) / 100)");
                return s.Replace("HW_SURF: the near-shore water", "HW_STREAM (GpuStream.cs): the streams in cm, from the near-shore water's kernels");
            }
        }
        /// <summary>The checks: the variant took (every replacement found).</summary>
        internal static string SimCheck()
        {
            string s = SimSource;
            if (!s.Contains("#define SN 512")) return "SN not replaced";
            if (s.Contains("if (d <= S_C.z) return;\n    float4 t = S_Tgt[a];")) return "the relaxation's dry guard not removed";
            if (s.Contains("S_Dd[a] = bed < 0 ?")) return "the reset not replaced";
            return null;
        }

        internal const string MeshSource = @"
// HW_STREAM_MESH (GpuStream.cs): the stream window's surface as Hydro's vertices. Generated -- do not edit.
#define RN 512
#define RS 4
#define RM 128
cbuffer R_Cb : register(b0)
{
    float4 R_O;    // xyz cell (0,0)'s centre at the datum (m from the planet's centre); w dx
    float4 R_E1;   // xyz the window's x axis
    float4 R_E2;   // xyz the window's y axis
    float4 R_Up;   // xyz up
    float4 R_Eye;  // xyz the eye (m from the planet's centre)
    float4 R_T1;   // xyz Look.Frame(up)'s t1
    float4 R_T2;   // xyz its t2
    float4 R_C0;   // the codes: x VarCode, y MaskCode, z LiquidCode, w WindCode
    float4 R_C1;   // xyz CellNormal(up, the mesh's cell), w the phase
    float4 R_C2;   // x the rain's code (Look.RainStep x level), y the wet depth (m)
};
Texture2D<float4> R_Out : register(t0);         // GpuSurf's S_Out: surface, d/dx, d/dy, packed depth and foam
StructuredBuffer<float2> R_UV : register(t1);   // the face velocities
struct R_HV { float4 Pos; float4 Flow; float4 Bd0; float4 Bd1; float4 Bd2; };
RWStructuredBuffer<R_HV> R_V : register(u0);

float R_FlowCode(float3 f)
{
    float v = length(f);
    if (v < 0.05) return 0;
    float a = atan2(dot(f, R_T2.xyz), dot(f, R_T1.xyz)), fr = a / 6.2831853; fr -= floor(fr);
    float S = min(500, round(v * 10));
    return 2 + 2 * S + min(fr, 0.999);
}

R_HV R_Vert(uint ci, uint cj, float e, float d, float2 g, float2 uv)
{
    R_HV o;
    float3 p = R_O.xyz + R_E1.xyz * (ci * R_O.w) + R_E2.xyz * (cj * R_O.w) + R_Up.xyz * e;
    float3 gr = R_E1.xyz * g.x + R_E2.xyz * g.y, f = R_E1.xyz * uv.x + R_E2.xyz * uv.y;
    o.Pos = float4(p, dot(gr, R_T1.xyz));
    o.Flow = float4(f, dot(gr, R_T2.xyz));
    o.Bd0 = float4(R_C0.x, dot(p - R_Eye.xyz, R_Up.xyz), R_C0.y, d);
    o.Bd1 = float4(-1, R_FlowCode(f) + R_C2.x, R_C0.z, R_C0.w);
    o.Bd2 = R_C1;
    return o;
}

[numthreads(16, 16, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint qi = id.x, qj = id.y;
    if (qi >= RM || qj >= RM) return;
    uint base = (qi + RM * qj) * 6;
    R_HV z = (R_HV)0;
    uint ci[4], cj[4]; float e[4], d[4]; float2 g[4], uv[4];
    ci[0] = qi * RS; cj[0] = qj * RS; ci[1] = min(RN - 1, ci[0] + RS); cj[1] = cj[0]; ci[2] = ci[1]; cj[2] = min(RN - 1, cj[0] + RS); ci[3] = ci[0]; cj[3] = cj[2];
    int wet = 0; float es = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float4 o = R_Out[uint2(ci[k], cj[k])];
        e[k] = o.x; d[k] = floor(o.w) / 1000; g[k] = o.yz; uv[k] = R_UV[ci[k] + RN * cj[k]];
        if (d[k] > R_C2.y) { wet++; es += e[k]; }
    }
    if (wet == 0 || qi + 1 >= RM || qj + 1 >= RM) { [unroll] for (int q = 0; q < 6; q++) R_V[base + q] = z; return; }
    float em = es / wet;
    [unroll] for (int k2 = 0; k2 < 4; k2++) if (d[k2] <= R_C2.y) { e[k2] = em - 0.01; d[k2] = 0; uv[k2] = 0; g[k2] = 0; }   // carried on into the bank: the ground cuts it
    R_HV v0 = R_Vert(ci[0], cj[0], e[0], d[0], g[0], uv[0]), v1 = R_Vert(ci[1], cj[1], e[1], d[1], g[1], uv[1]);
    R_HV v2 = R_Vert(ci[2], cj[2], e[2], d[2], g[2], uv[2]), v3 = R_Vert(ci[3], cj[3], e[3], d[3], g[3], uv[3]);
    R_V[base] = v0; R_V[base + 1] = v1; R_V[base + 2] = v2;
    R_V[base + 3] = v0; R_V[base + 4] = v2; R_V[base + 5] = v3;
}
";

        // ================================================================== the game thread and the workers
        internal sealed class Window
        {
            internal double X0, Y0;                     // cell (0,0)'s centre in Hydro's grid (columns, fractional)
            internal double Datum;                      // m on the region's reference: the window's heights are over it
            internal float[] Bed = new float[N * N], Rlx = new float[N * N];
            internal int[] Near;                        // per cell, the nearest stream node within the window (-1 none)
            internal Vector3D O, E1, E2, Up, Centre;    // cell (0,0) at the datum (from the planet's centre), the axes, the planet's centre
            internal int Nodes, Unknown; internal string Note; internal int[] NodeList = new int[0];
        }
        internal sealed class Target { internal Window W; internal float[] Tgt; internal double MaxDepth, MaxSpeed; }

        static volatile Window _pub; static volatile Target _tgt; static Task<Window> _job; static Task<Target> _fill;
        static double _cx = double.NaN, _cy = double.NaN; static int _lastFill;
        internal static volatile bool Drawing;          // the render thread drew the window's mesh in the last frames
        static readonly float[] _codes = new float[16]; static readonly object _lock = new object();
        internal static Window Published { get { return _pub; } }

        /// <summary>Hydro's game thread, each drawn frame: where the window goes (or none), and this frame's codes for the mesh.</summary>
        internal static void Tick(Region R, Vector3D eye, Vector3 var, Vector3 wind, Vector3 phaseUp, float phase, int rain)
        {
            if (Off || Fault != null || R == null || R.Basin == null) { Stop(R); return; }
            Stream1D net = null; foreach (var s in HydroSession.Sources) if (s.Net != null && s.Net.Nodes > 0) { net = s.Net; break; }
            if (net == null) { Stop(R); Note = "no stream in the region"; return; }
            double gx, gy, gh; if (!R.ToGrid(eye, out gx, out gy, out gh)) { Stop(R); return; }
            double best = double.MaxValue; for (int k = 0; k < net.Nodes; k++) { double dx = (net.X[k] - gx) * R.Dx, dy = (net.Y[k] - gy) * R.Dx, d2 = dx * dx + dy * dy; if (d2 < best) best = d2; }
            if (Math.Sqrt(best) > ReachM) { Stop(R); Note = "the nearest stream is " + Math.Sqrt(best).ToString("0") + " m away (the window runs within " + ReachM + " m)"; return; }
            var j = _job;
            if (j != null && j.IsCompleted)
            {
                _job = null;
                if (j.IsFaulted) { Note = "the window's ground failed: " + j.Exception.GetBaseException().Message; }
                else if (j.Result != null) { _pub = j.Result; _tgt = null; Laid++; Note = j.Result.Note; Log.Line("gpu water: stream window " + Note); }
            }
            if (_job == null && (double.IsNaN(_cx) || Math.Max(Math.Abs(gx - _cx), Math.Abs(gy - _cy)) * R.Dx > RecentreM))
            {
                _cx = gx; _cy = gy; var Rr = R; var nn = net; double x0 = gx - N * Dx / R.Dx / 2, y0 = gy - N * Dx / R.Dx / 2;
                _job = Task.Run(() => Build(Rr, nn, x0, y0));
            }
            var w = _pub;
            if (w != null && (_fill == null || _fill.IsCompleted))
            {
                if (_fill != null && !_fill.IsFaulted && _fill.Result != null && ReferenceEquals(_fill.Result.W, _pub)) { _tgt = _fill.Result; Fills++; }
                _fill = null;
                int now = Environment.TickCount;
                if (_tgt == null || unchecked(now - _lastFill) > 500) { _lastFill = now; var nn = net; var ww = w; _fill = Task.Run(() => Fill(ww, nn)); }
            }
            // the codes for this frame's mesh (Emitter.TriGpu's, field for field)
            Vector3 up = (Vector3)R.Up, t1, t2; Look.Frame(up, out t1, out t2); var cn = Emitter.CellNormal(up, Dx * Step);
            lock (_lock)
            {
                _codes[0] = Look.VarCode(var); _codes[1] = Look.MaskCode; _codes[2] = GpuData.LiquidCode(Liquids.WaterKind, MoonLight.Code); _codes[3] = Look.WindCode(wind, phaseUp);
                _codes[4] = cn.X; _codes[5] = cn.Y; _codes[6] = cn.Z; _codes[7] = phase; _codes[8] = Look.RainStep * Math.Max(0, Math.Min(15, rain)); _codes[9] = WetDepth;
                _eye = eye; _t1 = t1; _t2 = t2;
            }
            // one water: the 1D stream's 2 m surface stops inside the window while the window draws (its relaxation zone and a column kept)
            var b = R.Basin;
            if (Drawing && w != null) { int m = (int)Math.Ceiling(RelaxCells * Dx / R.Dx) + 1; b.FineI0 = (int)Math.Floor(w.X0) + m; b.FineJ0 = (int)Math.Floor(w.Y0) + m; b.FineI1 = (int)Math.Floor(w.X0 + N * Dx / R.Dx) - m; b.FineJ1 = (int)Math.Floor(w.Y0 + N * Dx / R.Dx) - m; }
            else b.FineI1 = -1;
        }
        static Vector3D _eye; static Vector3 _t1, _t2;

        static void Stop(Region R) { _pub = null; _tgt = null; _cx = double.NaN; Drawing = false; if (R != null && R.Basin != null) R.Basin.FineI1 = -1; }

        /// <summary>The window's ground and relaxation weights, and each cell's nearest stream node (a worker).</summary>
        internal static Window Build(Region R, Stream1D net, double x0, double y0)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ground = HydroSession.StreamGround(R); if (ground == null) return null;
            var w = new Window { X0 = x0, Y0 = y0, Centre = R.Centre, E1 = R.E1, E2 = R.E2, Up = R.Up };
            // the ground every 10 cm (Gn x Gn), then 5 cm by bilinear interpolation
            int r = (int)Math.Round(GroundDx / Dx), Gn = N / r + 1; var gz = new double[Gn * Gn]; int unk = 0;
            Parallel.For(0, Gn, new ParallelOptions { MaxDegreeOfParallelism = 2 }, jj =>
            {
                for (int ii = 0; ii < Gn; ii++) { double h = ground(x0 + ii * r * Dx / R.Dx, y0 + jj * r * Dx / R.Dx); gz[ii + Gn * jj] = h; if (double.IsNaN(h)) System.Threading.Interlocked.Increment(ref unk); }
            });
            double lo = double.MaxValue; foreach (var h in gz) if (!double.IsNaN(h) && h < lo) lo = h;
            if (lo == double.MaxValue) { w.Note = "no ground under the window"; return null; }
            w.Datum = lo; w.Unknown = unk;
            for (int q = 0; q < gz.Length; q++) if (double.IsNaN(gz[q])) gz[q] = lo + 100;   // unknown ground: a wall
            for (int jj = 0; jj < N; jj++)
                for (int ii = 0; ii < N; ii++)
                {
                    int gi = ii / r, gj = jj / r; double fx = (ii % r) / (double)r, fy = (jj % r) / (double)r; int a = gi + Gn * gj;
                    double h = gz[a] * (1 - fx) * (1 - fy) + gz[a + 1] * fx * (1 - fy) + gz[a + Gn] * (1 - fx) * fy + gz[a + Gn + 1] * fx * fy;
                    int c = ii + N * jj; w.Bed[c] = (float)(h - lo);
                    int e = Math.Min(Math.Min(ii, jj), Math.Min(N - 1 - ii, N - 1 - jj));
                    w.Rlx[c] = e >= RelaxCells ? 1f : GpuSurf.Relax((e + 0.5) / RelaxCells);
                }
            // the nearest node to each cell (only the nodes in or near the window)
            var nodes = new System.Collections.Generic.List<int>(); double span = N * Dx / R.Dx;
            for (int k = 0; k < net.Nodes; k++) if (net.X[k] > x0 - 2 && net.Y[k] > y0 - 2 && net.X[k] < x0 + span + 2 && net.Y[k] < y0 + span + 2) nodes.Add(k);
            w.Nodes = nodes.Count; w.NodeList = nodes.ToArray(); w.Near = new int[N * N];
            var nx = new double[nodes.Count]; var ny = new double[nodes.Count]; for (int q = 0; q < nodes.Count; q++) { nx[q] = (net.X[nodes[q]] - x0) * R.Dx / Dx; ny[q] = (net.Y[nodes[q]] - y0) * R.Dx / Dx; }
            Parallel.For(0, N, new ParallelOptions { MaxDegreeOfParallelism = 2 }, jj =>
            {
                for (int ii = 0; ii < N; ii++)
                {
                    int bq = -1; double bd = double.MaxValue;
                    for (int q = 0; q < nx.Length; q++) { double dx = nx[q] - ii, dy = ny[q] - jj, d2 = dx * dx + dy * dy; if (d2 < bd) { bd = d2; bq = q; } }
                    w.Near[ii + N * jj] = bq >= 0 && Math.Sqrt(bd) * Dx < 20 ? nodes[bq] : -1;
                }
            });
            w.O = R.PlanePoint(x0, y0) - R.Centre + R.Up * lo;   // PlanePoint is on the reference radius already (Origin = Centre + Up R0)
            BuildMs = sw.Elapsed.TotalMilliseconds;
            w.Note = N + "^2 cells of " + (Dx * 100).ToString("0") + " cm at grid (" + x0.ToString("0.0") + ", " + y0.ToString("0.0") + "), " + w.Nodes + " stream nodes in it, ground read at "
                   + (GroundDx * 100).ToString("0") + " cm (" + unk + " unknown), relief " + (gz.Length > 0 ? (MaxOf(gz) - lo).ToString("0.0") : "-") + " m, built in " + BuildMs.ToString("0") + " ms";
            return w;
        }
        static double MaxOf(double[] a) { double m = double.MinValue; foreach (var v in a) if (v > m) m = v; return m; }

        /// <summary>The 1D stream's solution on the window's cells (a worker): surface (over the datum) and velocity at the nearest node where its
        /// ground is under the node's level; elsewhere dry (the bed, at rest).</summary>
        internal static Target Fill(Window w, Stream1D net)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var t = new float[N * N * 4]; var eta = (double[])net.Eta.Clone(); var nxs = net.Nx; var nys = net.Ny;
            Parallel.For(0, N, new ParallelOptions { MaxDegreeOfParallelism = 2 }, jj =>
            {
                for (int ii = 0; ii < N; ii++)
                {
                    int c = ii + N * jj, k = w.Near[c]; float bed = w.Bed[c]; int o = 4 * c;
                    t[o] = bed; t[o + 1] = 0; t[o + 2] = 0; t[o + 3] = 1;
                    if (k < 0 || double.IsNaN(eta[k])) continue;
                    float lv = (float)(eta[k] - w.Datum); if (lv <= bed) continue;
                    double u = net.Speed(k); t[o] = lv; t[o + 1] = (float)(u * nys[k]); t[o + 2] = (float)(-u * nxs[k]);
                }
            });
            double mh = 0, mu = 0; foreach (int k in w.NodeList) { mh = Math.Max(mh, net.Depth(k)); mu = Math.Max(mu, Math.Abs(net.Speed(k))); }
            FillMs = sw.Elapsed.TotalMilliseconds;
            return new Target { W = w, Tgt = t, MaxDepth = mh, MaxSpeed = mu };
        }

        // ================================================================== the render thread
        static ComputeShader[] _cs; static ComputeShader _mesh;
        static DxBuffer _bed, _src, _tgt4, _rlx, _up4, _up16, _cb, _meshCb, _verts;
        static DxBuffer[] _st; static ShaderResourceView _bedSrv, _srcSrv, _tgtSrv, _rlxSrv, _outSrv, _uvSrv; static UnorderedAccessView[] _uav; static UnorderedAccessView _vertUav;
        internal static ShaderResourceView VertSrv; static Texture2D _out;
        static bool _tried; internal static bool Ready; static Window _cur; static Target _curTgt; static double _lastT = double.NaN; static int _drawnTick;

        internal static void DropDeviceGpu()
        {
            Ready = _tried = false;
            _cur = null; _curTgt = null; _lastT = double.NaN;
            GpuWater.DropAll(_cs); GpuWater.DropAll(_uav); GpuWater.DropAll(_st);
            GpuWater.Drop(ref _mesh); GpuWater.Drop(ref _vertUav); GpuWater.Drop(ref VertSrv);
            GpuWater.Drop(ref _bedSrv); GpuWater.Drop(ref _srcSrv); GpuWater.Drop(ref _tgtSrv);
            GpuWater.Drop(ref _rlxSrv); GpuWater.Drop(ref _outSrv); GpuWater.Drop(ref _uvSrv);
            GpuWater.Drop(ref _bed); GpuWater.Drop(ref _src); GpuWater.Drop(ref _tgt4);
            GpuWater.Drop(ref _rlx); GpuWater.Drop(ref _up4); GpuWater.Drop(ref _up16);
            GpuWater.Drop(ref _cb); GpuWater.Drop(ref _meshCb);
            GpuWater.Drop(ref _verts); GpuWater.Drop(ref _out);
        }

        internal static bool Ensure(DxDevice dev, byte[][] sim, byte[] mesh)
        {
            if (Ready) return true; if (_tried) return false; _tried = true;
            try
            {
                if (sim == null || mesh == null) { Fault = "kernels not compiled"; Log.Line("gpu water: the stream window OFF -- " + Fault); return false; }
                _cs = new ComputeShader[sim.Length];
                for (int e = 0; e < sim.Length; e++) { if (sim[e] == null) { Fault = GpuSurf.Entries[e] + " (cm) did not compile"; Log.Line("gpu water: the stream window OFF -- " + Fault); return false; } _cs[e] = new ComputeShader(dev, sim[e]); }
                _mesh = new ComputeShader(dev, mesh);
                int n = N * N;
                Func<int, bool, DxBuffer> sb = (stride, uav) => new DxBuffer(dev, new BufferDescription { SizeInBytes = n * stride, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | (uav ? BindFlags.UnorderedAccess : 0), OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = stride });
                _bed = sb(4, false); _src = sb(4, false); _rlx = sb(4, false); _tgt4 = sb(16, false);
                _bedSrv = new ShaderResourceView(dev, _bed); _srcSrv = new ShaderResourceView(dev, _src); _rlxSrv = new ShaderResourceView(dev, _rlx); _tgtSrv = new ShaderResourceView(dev, _tgt4);
                _up4 = new DxBuffer(dev, new BufferDescription { SizeInBytes = n * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4 });
                _up16 = new DxBuffer(dev, new BufferDescription { SizeInBytes = n * 16, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 16 });
                var strides = new[] { 4, 8, 8, 16, 16, 16, 16 };
                _st = new DxBuffer[7]; _uav = new UnorderedAccessView[8];
                for (int k = 0; k < 7; k++) { _st[k] = sb(strides[k], true); _uav[k] = new UnorderedAccessView(dev, _st[k]); }
                _out = new Texture2D(dev, new Texture2DDescription { Width = N, Height = N, ArraySize = 1, MipLevels = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess });
                _outSrv = new ShaderResourceView(dev, _out); _uav[7] = new UnorderedAccessView(dev, _out); _uvSrv = new ShaderResourceView(dev, _st[1]);
                int vs = Marshal.SizeOf(typeof(GpuHVert));
                _verts = new DxBuffer(dev, new BufferDescription { SizeInBytes = MaxVerts * vs, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = vs });
                VertSrv = new ShaderResourceView(dev, _verts); _vertUav = new UnorderedAccessView(dev, _verts);
                _cb = new DxBuffer(dev, new BufferDescription { SizeInBytes = 64, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                _meshCb = new DxBuffer(dev, new BufferDescription { SizeInBytes = 160, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                Ready = true;
                Log.Line("gpu water: the stream window ready -- " + N + "^2 cells of " + (Dx * 100) + " cm (" + (N * Dx).ToString("0.0") + " m), hydrostatic, its mesh every " + Step + " cells (" + MaxVerts + " vertices)");
                return true;
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("gpu water: the stream window OFF -- " + ex); return false; }
        }

        static void Upload(DeviceContext ctx, DxBuffer up, DxBuffer dst, float[] data)
        {
            var box = ctx.MapSubresource(up, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            Utilities.Write(box.DataPointer, data, 0, data.Length); ctx.UnmapSubresource(up, 0);
            ctx.CopyResource(up, dst);
        }

        /// <summary>Render thread, each frame before Hydro's draw: step the window and write its mesh. Returns the vertices to draw (0: none) and
        /// the planet's centre they are measured from.</summary>
        internal static int Run(DeviceContext ctx, double t, float g, out Vector3D centre)
        {
            centre = Vector3D.Zero;
            var w = _pub; var tg = _tgt;
            if (!Ready || Off || ctx == null || w == null || tg == null || !ReferenceEquals(tg.W, w)) { if (unchecked(Environment.TickCount - _drawnTick) > 500) Drawing = false; return 0; }
            var cs0 = ctx.ComputeShader.Get(); var srv0 = ctx.ComputeShader.GetShaderResources(0, 4); var uav0 = ctx.ComputeShader.GetUnorderedAccessViews(0, 8); var cb0 = ctx.ComputeShader.GetConstantBuffers(0, 1);
            try
            {
                var c = ctx.ComputeShader; int groups = N / 16;
                Action<float[]> setCb = cb => { var b = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); Utilities.Write(b.DataPointer, cb, 0, cb.Length); ctx.UnmapSubresource(_cb, 0); };
                Action bind = () => { c.SetConstantBuffer(0, _cb); c.SetShaderResources(0, _bedSrv, _srcSrv, _tgtSrv, _rlxSrv); c.SetUnorderedAccessViews(0, _uav); };
                bool fresh = !ReferenceEquals(w, _cur);
                if (fresh || !ReferenceEquals(tg, _curTgt)) { c.SetShaderResources(0, new ShaderResourceView[4]); Upload(ctx, _up16, _tgt4, tg.Tgt); _curTgt = tg; }
                double dt = double.IsNaN(_lastT) ? 1 / 60.0 : t - _lastT; _lastT = t;
                if (fresh)
                {
                    c.SetShaderResources(0, new ShaderResourceView[4]);
                    Upload(ctx, _up4, _bed, w.Bed); Upload(ctx, _up4, _rlx, w.Rlx); Upload(ctx, _up4, _src, new float[N * N]);
                    bind(); setCb(GpuSurf.Cb(1 / 60f, g, Dx, 0.03f, 0, false));
                    c.Set(_cs[11]); ctx.Dispatch(groups, groups, 1);         // S_Reset: from the 1D stream's solution
                    _cur = w; dt = 0;
                }
                if (dt > 0)
                {
                    dt = Math.Min(dt, 1 / 30.0);
                    // CFL (Basin.Step's: half a cell a substep) at the window's own deepest and fastest stream (1.5 x the 1D solution's)
                    double hmax = Math.Max(0.1, Math.Min(2.0, tg.MaxDepth * 1.5)), umax = Math.Max(0.5, tg.MaxSpeed * 1.5);   // the streams in the window (the 1D solution), with room
                    int sub = Math.Max(1, Math.Min(16, (int)Math.Ceiling(dt * (Math.Sqrt(g * hmax) + umax) / (0.5 * Dx)))); LastSub = sub;
                    var cb = GpuSurf.Cb((float)(dt / sub), g, Dx, 0.03f, 0, false);
                    bind(); setCb(cb);
                    for (int s = 0; s < sub; s++)
                    {
                        c.Set(_cs[0]); ctx.Dispatch(groups, groups, 1);     // S_Mom
                        c.Set(_cs[5]); ctx.Dispatch(groups, groups, 1);     // S_Corr (no pressure solve: the hydrostatic velocities)
                        for (int e = 6; e <= 8; e++) { c.Set(_cs[e]); ctx.Dispatch(groups, groups, 1); }   // S_Flux, S_Lim, S_Cont
                        c.Set(_cs[10]); ctx.Dispatch(groups, groups, 1);    // S_Relax: the stream in and out at the edge
                        SubsTotal++;
                    }
                    c.Set(_cs[9]); ctx.Dispatch(groups, groups, 1);         // S_Out
                }
                // the mesh
                c.SetUnorderedAccessViews(0, new UnorderedAccessView[8]);
                float[] m = new float[40];
                lock (_lock)
                {
                    var O = w.O; var up = w.Up; var eye = _eye - w.Centre;
                    m[0] = (float)O.X; m[1] = (float)O.Y; m[2] = (float)O.Z; m[3] = Dx;
                    m[4] = (float)w.E1.X; m[5] = (float)w.E1.Y; m[6] = (float)w.E1.Z; m[8] = (float)w.E2.X; m[9] = (float)w.E2.Y; m[10] = (float)w.E2.Z;
                    m[12] = (float)up.X; m[13] = (float)up.Y; m[14] = (float)up.Z; m[16] = (float)eye.X; m[17] = (float)eye.Y; m[18] = (float)eye.Z;
                    m[20] = _t1.X; m[21] = _t1.Y; m[22] = _t1.Z; m[24] = _t2.X; m[25] = _t2.Y; m[26] = _t2.Z;
                    for (int q = 0; q < 8; q++) m[28 + q] = _codes[q]; m[36] = _codes[8]; m[37] = _codes[9];
                }
                var mb = ctx.MapSubresource(_meshCb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); Utilities.Write(mb.DataPointer, m, 0, m.Length); ctx.UnmapSubresource(_meshCb, 0);
                c.SetConstantBuffer(0, _meshCb); c.SetShaderResources(0, _outSrv, _uvSrv); c.SetUnorderedAccessView(0, _vertUav);
                c.Set(_mesh); ctx.Dispatch(M / 16, M / 16, 1);
                c.SetUnorderedAccessView(0, null); c.SetShaderResources(0, new ShaderResourceView[4]);
                Frames++; Drawing = true; _drawnTick = Environment.TickCount; centre = w.Centre;
                return MaxVerts;
            }
            catch (Exception ex) { Fault = ex.Message; Off = true; Drawing = false; Log.Line("gpu water: the stream window OFF (the 1D stream's surface draws) -- " + ex); return 0; }
            finally
            {
                ctx.ComputeShader.Set(cs0); ctx.ComputeShader.SetShaderResources(0, srv0); ctx.ComputeShader.SetUnorderedAccessViews(0, uav0); ctx.ComputeShader.SetConstantBuffers(0, cb0);
                foreach (var x in srv0) if (x != null) x.Dispose(); foreach (var x in uav0) if (x != null) x.Dispose(); foreach (var x in cb0) if (x != null) x.Dispose(); if (cs0 != null) cs0.Dispose();
            }
        }

        internal static string Describe()
        {
            return "STREAM WINDOW (cm, GPU): " + (Off ? "OFF" + (Fault != null ? " -- " + Fault : "") : Fault != null ? "OFF -- " + Fault : !Ready ? "not compiled yet" : _pub == null ? "idle" : Drawing ? "drawing" : "laid, not drawn yet")
                 + "; " + Note + "; " + Laid + " windows laid (last ground " + BuildMs.ToString("0") + " ms), " + Fills + " fills from the 1D streams (last " + FillMs.ToString("0") + " ms), " + Frames + " frames, " + SubsTotal + " substeps (last frame " + LastSub + ")";
        }
    }
}
