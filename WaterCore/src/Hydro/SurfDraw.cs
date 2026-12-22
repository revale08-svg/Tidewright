// HopelessHydro 0.11.0 -- THE SURF, the game's side (Surf.cs is the model).
//
//   - SurfDriver.Tick (game thread, between water steps, while the basin is still): the swell's direction is the
//     wind's followed slowly (LagTau: the sea near a coast is the wind's integrated over the fetch, hours on Earth,
//     CHOSEN shorter); the basin is copied and the surf solved on a worker when the region, the sea, the heading,
//     the height or the period has moved enough, or every ResolveS. A new solve keeps the crests where they were at
//     the column nearest the camera and is faded in over BlendS.
//   - NearLod.Animate lays the solved surface on the mesh (sea corners: SurfView.Eta).
//   - DrawSurf: a copy of each near sea triangle where waves can break, a few cm over the surface, for the shader's
//     foam (marker -2.5): per vertex the peak component's phase in time and the breaking index; per triangle the
//     unbroken rms height, the period, the waves' heading. The foam layer is drawn over the water (weighted OIT
//     gives the layer of higher alpha the pixel: opaque foam over translucent water), so the water's own look is
//     untouched under it.
//   - DrawSwash: the dry beach beside the sea out to the swash's reach, a few cm over the ground (marker -2.75):
//     per vertex the phase the bores reach the still-water line with and the distance up the beach; per triangle
//     R2, the slope, the period. The shader runs each bore up and back (Shen & Meyer) and leaves the sand wet.
using System;
using System.Threading.Tasks;
using VRage.Utils;
using VRageMath;
using VRageRender;
using HopelessWorlds;

namespace HopelessHydro
{
    /// <summary>What the mesh needs of the surf: the solved field (and the one it is fading from), the weight, and
    /// the shader's world frame (where each crest's height wanders).</summary>
    internal sealed class SurfView
    {
        public SurfField Cur, Prev;
        public double W = 1;
        public double O1, A1i, A1j, O2, A2i, A2j;           // shader frame coordinates of corner (I, J): O + A I + A J
        readonly double[] _show = new double[SurfField.K];

        /// <summary>Elevation (m) and slope at corner (I, J), d m from the camera, time t; false when no sea column
        /// touches it. Game thread (the fields' corner caches are not shared between threads).</summary>
        public bool Eta(int I, int J, double cell0, double d, double t, out double e, out double gx, out double gy)
        {
            e = gx = gy = 0;
            var f = Cur; if (f == null) return false;
            // nothing of the swell shows this far out on this mesh (the open sea's wavelengths are the longest): flat
            bool any = false;
            for (int i = 0; i < SurfField.K && !any; i++) if (Swell.Show(2 * Math.PI * f.G / (f.Om[i] * f.Om[i]), d, cell0) > 0) any = true;
            var p = f.AtCached(I, J); if (p == null) return false;
            if (!any) return true;
            double n1 = O1 + A1i * I + A1j * J, n2 = O2 + A2i * I + A2j * J;
            Shows(p, d, cell0);
            e = f.Eta(p, t, n1, n2, _show, out gx, out gy);
            var g = Prev;
            if (g != null && W < 1)
            {
                double e2 = 0, gx2 = 0, gy2 = 0;
                var q = g.N == f.N ? g.AtCached(I, J) : null;
                if (q != null) { Shows(q, d, cell0); e2 = g.Eta(q, t, n1, n2, _show, out gx2, out gy2); }
                e = W * e + (1 - W) * e2; gx = W * gx + (1 - W) * gx2; gy = W * gy + (1 - W) * gy2;
            }
            return true;
        }

        void Shows(SurfField.Point p, double d, double cell0)
        {
            for (int i = 0; i < SurfField.K; i++)
            {
                double k = Math.Sqrt(p.Gx[i] * p.Gx[i] + p.Gy[i] * p.Gy[i]);
                _show[i] = k > 1e-6 ? Swell.Show(2 * Math.PI / k, d, cell0) : 0;     // the LOCAL wavelength (shorter as it shoals)
            }
        }
    }

    internal static class SurfDriver
    {
        internal static bool Off, OverlayOff;
        internal static readonly SurfView View = new SurfView();
        internal const double LagTau = 600;                   // s, CHOSEN: the swell turns with the wind this slowly
        internal const double TurnRad = 5 * Math.PI / 180;    // a new solve after the swell turns this far, CHOSEN (wide: a gusting wind must not queue back-to-back solves)
        internal const double BlendS = 8;                     // s, CHOSEN: a new solve fades in over this
        internal const double ResolveS = 240;                 // s, CHOSEN: and at least this often (the water moves)
        internal const double MinResolveS = 25;               // s, CHOSEN: and never sooner than this after the last (unless the region or its size changed)
        internal const double HsChange = 0.18, TpChange = 0.08, SeaChange = 0.08;
        internal const double SurfReach = 450;                // m: the foam layer is drawn this far out, CHOSEN
        internal const double SwashReachM = 250;              // m: the swash this far out, CHOSEN
        internal const int MaxSurfTris = 6000, MaxSwashTris = 4000;
        internal const double RhoMin = 0.3;                   // a triangle gets foam only where a wave of q 1/0.3 = 3.3 x rms could break
        internal const double Lift = 0.03, SwashLift = 0.04;  // m over the surface / the ground, CHOSEN
        internal const float MarkSurf = -2.5f, MarkSwash = -2.75f;

        static Region _region; static Task<SurfField> _job; static Region _jobRegion;
        static double[] _inBed; static long[] _inD; static bool[] _inKnown;     // the solve's input copy, reused (touched only while no solve is running)
        static double _lag = double.NaN, _lastNow = double.NaN, _lastSolve = double.NegativeInfinity, _blendStart;
        internal static long Solves, Faults, Launches; internal static string Fault; internal static string Last = "not solved";
        internal static int SurfTris, SwashTris, SurfSkipped, SwashSkipped;
        internal static double LagHeading { get { return _lag; } }

        static double Wrap(double a) { a %= 2 * Math.PI; if (a > Math.PI) a -= 2 * Math.PI; if (a < -Math.PI) a += 2 * Math.PI; return a; }

        internal static bool Active { get { return !Off && View.Cur != null && View.Cur.Any; } }

        /// <summary>Game thread, between steps (the basin is still). heading: the wind's now (rad, E1/E2); eye: the
        /// camera's grid position (columns).</summary>
        internal static void Tick(Region R, double sea, Swell sw, double now, double heading, double eyeI, double eyeJ)
        {
            if (Off || R == null) return;
            if (!ReferenceEquals(_region, R)) { _region = R; View.Cur = View.Prev = null; _lastSolve = double.NegativeInfinity; }
            double dt = double.IsNaN(_lastNow) ? 0 : Math.Max(0, Math.Min(5, now - _lastNow)); _lastNow = now;
            _lag = double.IsNaN(_lag) ? heading : _lag + Wrap(heading - _lag) * (1 - Math.Exp(-dt / LagTau));
            if (_job != null)
            {
                if (!_job.IsCompleted) return;
                var job = _job; _job = null;
                if (job.IsFaulted || job.Result == null)
                {
                    Faults++; Fault = job.Exception != null ? job.Exception.GetBaseException().ToString() : "no field";
                    Log.Line("the surf solve threw (" + Faults + "): " + Fault);
                    if (Faults >= 3) { Off = true; Log.Line("the surf is OFF after 3 faults: the sea meets the shore as in 0.10.1 (no breaking, no swash)"); }
                }
                else if (ReferenceEquals(_jobRegion, R))
                {
                    Solves++;
                    View.Prev = View.Cur; View.Cur = job.Result; _blendStart = now; View.W = View.Prev == null ? 1 : 0;
                    Last = job.Result.Describe();
                    if (Solves <= 5 || Solves % 50 == 0) Log.Line("surf solve " + Solves + ": " + Last);
                }
            }
            View.W = Math.Min(1, (now - _blendStart) / BlendS); if (View.W >= 1) View.Prev = null;
            if (_job != null) return;
            bool can = !double.IsNaN(sea) && sw != null && sw.On && sw.Hs > 0;
            if (!can) { if (View.Cur != null) { View.Cur = View.Prev = null; Last = "no sea here (or no swell)"; } return; }
            var f = View.Cur;
            bool urgent = f == null || f.N != R.N;
            if (!urgent && now >= _lastSolve && now - _lastSolve < MinResolveS) return;
            bool need = urgent || Math.Abs(Wrap(_lag - f.Heading)) > TurnRad || Math.Abs(sw.Hs - f.Hs0) > HsChange * f.Hs0 + 0.02
                     || Math.Abs(sw.Tp - f.Tp) > TpChange * f.Tp || Math.Abs(sea - f.Sea) > SeaChange || now - _lastSolve > ResolveS;
            if (!need) return;
            var b = R.Basin; int n2 = b.N * b.N;
            var s = new SurfInput { N = b.N, Dx = b.Dx, G = b.G, Sea = sea, Hs0 = sw.Hs, Tp = sw.Tp, Heading = _lag };
            // _job == null here, so no worker is reading these: safe to overwrite in place
            if (_inBed == null || _inBed.Length != b.Bed.Length) _inBed = new double[b.Bed.Length];
            if (_inD == null || _inD.Length != b.D.Length) _inD = new long[b.D.Length];
            if (_inKnown == null || _inKnown.Length != b.Known.Length) _inKnown = new bool[b.Known.Length];
            Buffer.BlockCopy(b.Bed, 0, _inBed, 0, b.Bed.Length * sizeof(double));
            Buffer.BlockCopy(b.D, 0, _inD, 0, b.D.Length * sizeof(long));
            Buffer.BlockCopy(b.Known, 0, _inKnown, 0, b.Known.Length * sizeof(bool));
            s.Bed = _inBed; s.D = _inD; s.Known = _inKnown;
            for (int i = 0; i < Swell.K; i++) { s.Om[i] = sw.Om[i]; s.Dir[i] = _lag + Swell.DirOff[i]; s.Phase0[i] = Swell.Phase0[i]; }
            if (f != null && f.N == b.N) { s.Match = f; s.AnchorC = Nearest(f, eyeI, eyeJ); }
            _lastSolve = now; _jobRegion = R; Launches++;
            _job = Task.Run(() => SurfField.Compute(s));
        }

        /// <summary>The sea column of f nearest grid point (gi, gj) within 96 columns, or -1.</summary>
        static int Nearest(SurfField f, double gi, double gj)
        {
            int N = f.N, ci = (int)Math.Floor(gi), cj = (int)Math.Floor(gj), best = -1; long bd = long.MaxValue;
            for (int r = 0; r <= 96 && best < 0; r += 4)
                for (int j = Math.Max(0, cj - r); j <= Math.Min(N - 1, cj + r); j++)
                    for (int i = Math.Max(0, ci - r); i <= Math.Min(N - 1, ci + r); i++)
                    {
                        int c = i + N * j; if (!f.SeaCol[c]) continue;
                        long d = (long)(i - ci) * (i - ci) + (long)(j - cj) * (j - cj);
                        if (d < bd) { bd = d; best = c; }
                    }
            return best;
        }

        /// <summary>Set the shader's world frame for this region (phaseUp: Look.PhaseUp of the region's phase code).</summary>
        internal static void Frame(Region R, Vector3 phaseUp)
        {
            Vector3 t1, t2; Look.Frame(phaseUp, out t1, out t2);
            Vector3D T1 = t1, T2 = t2;
            Vector3D o = R.PlanePoint(0, 0), ei = R.PlanePoint(1, 0) - o, ej = R.PlanePoint(0, 1) - o;
            View.O1 = Vector3D.Dot(o, T1); View.A1i = Vector3D.Dot(ei, T1); View.A1j = Vector3D.Dot(ej, T1);
            View.O2 = Vector3D.Dot(o, T2); View.A2i = Vector3D.Dot(ei, T2); View.A2j = Vector3D.Dot(ej, T2);
        }


        /// <summary>The foam layer over the listed near triangles (NearLod.T). corner: corner position and up of a
        /// mesh vertex. Returns the triangles drawn.</summary>
        internal static int DrawSurf(Region R, NearLod lod, Vector3D eye, Func<SurfaceMesh, int, Vector3D> corner, MyStringId mat, float phaseCode, Vector3 phaseUp, double t, int budget)
        {
            SurfTris = 0; SurfSkipped = 0;
            var f = View.Cur; if (OverlayOff || f == null || budget <= 0) return 0;
            Vector3 T1, T2; Look.Frame(phaseUp, out T1, out T2);
            double clock = SurfField.Clock(f.Om[SurfField.Dom], t) - f.Phase0[SurfField.Dom];
            float T = (float)(2 * Math.PI / f.Om[SurfField.Dom]);
            Vector3 e1 = (Vector3)R.E1, e2 = (Vector3)R.E2;
            int cap = Math.Min(MaxSurfTris, budget);
            for (int q = 0; q < lod.Tris && SurfTris < cap; q++)
            {
                int k = 4 * q; var m = lod.Mesh[lod.T[k]]; int a = lod.T[k + 1], b = lod.T[k + 2], c = lod.T[k + 3];
                int M = m.M, s = m.Stride;
                var _pa = f.AtCached(a % M * s, a / M * s); var _pb = f.AtCached(b % M * s, b / M * s); var _pc = f.AtCached(c % M * s, c / M * s);
                if (_pa == null && _pb == null && _pc == null) continue;
                var any = _pa ?? _pb ?? _pc;
                if (_pa == null) _pa = any; if (_pb == null) _pb = any; if (_pc == null) _pc = any;
                if (Math.Max(_pa.Rho, Math.Max(_pb.Rho, _pc.Rho)) < RhoMin) continue;
                Vector3D pa = corner(m, a), pb = corner(m, b), pc = corner(m, c);
                Vector3D mid = (pa + pb + pc) / 3.0;
                double dist = Vector3D.Distance(eye, mid);
                if (dist > SurfReach) { SurfSkipped++; continue; }
                Vector3 up = (Vector3)Vector3D.Normalize(mid - R.Centre);
                Vector3D lift = (Vector3D)up * Lift;
                // the waves' heading at this triangle, in the shader's frame
                double gx = (_pa.Gx[SurfField.Dom] + _pb.Gx[SurfField.Dom] + _pc.Gx[SurfField.Dom]) / 3, gy = (_pa.Gy[SurfField.Dom] + _pb.Gy[SurfField.Dom] + _pc.Gy[SurfField.Dom]) / 3;
                Vector3 dirW = e1 * (float)gx + e2 * (float)gy;
                float dirA = (float)Math.Atan2(Vector3.Dot(dirW, T2), Vector3.Dot(dirW, T1));
                double fade = 1 - Smooth((dist - 0.75 * SurfReach) / (0.25 * SurfReach));
                MyTriangleBillboard bb;
                MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
                bb.Position0 = pa + lift; bb.Position1 = pb + lift; bb.Position2 = pc + lift; bb.Position3 = pa + lift;
                bb.UV0 = new Vector2((float)(_pa.Phi[SurfField.Dom] - _pa.Ph - clock), (float)_pa.Rho);
                bb.UV1 = new Vector2((float)(_pb.Phi[SurfField.Dom] - _pb.Ph - clock), (float)_pb.Rho);
                bb.UV2 = new Vector2((float)(_pc.Phi[SurfField.Dom] - _pc.Ph - clock), (float)_pc.Rho);
                bb.Normal0 = up; bb.Normal1 = up; bb.Normal2 = up;
                bb.Color = new Vector4((float)((_pa.Hrms + _pb.Hrms + _pc.Hrms) / 3), T, dirA, 0);
                bb.AlphaCutout = MarkSurf;
                bb.Reflectivity = (float)fade;
                bb.SoftParticleDistanceScale = phaseCode;
                Common(ref bb, eye, mid, mat);
                MyRenderProxy.AddBillboard(bb);
                SurfTris++;
            }
            return SurfTris;
        }

        static double Smooth(double u) { u = Math.Max(0, Math.Min(1, u)); return u * u * (3 - 2 * u); }

        static void Common(ref MyTriangleBillboard bb, Vector3D eye, Vector3D mid, MyStringId mat)
        {
            // drawn over the water (sorted a little nearer, for the engine's sorted path; OIT takes the higher alpha)
            double d = Math.Max(0, Vector3D.Distance(eye, mid) - 0.05);
            bb.DistanceSquared = (float)(d * d);
            bb.BlendType = MyBillboard.BlendTypeEnum.Standard;
            bb.Material = mat;
            bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1;
            bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
        }

        /// <summary>The swash over the dry beach columns near the camera.</summary>
        internal static int DrawSwash(Region R, Vector3D eye, MyStringId mat, float phaseCode, Vector3 phaseUp, double t, int budget)
        {
            SwashTris = 0; SwashSkipped = 0;
            var f = View.Cur; if (OverlayOff || f == null || f.SwashColumns == 0 || budget < 2) return 0;
            Vector3 T1, T2; Look.Frame(phaseUp, out T1, out T2);
            var b = R.Basin; int N = R.N;
            double ex, ey, eh; if (!R.ToGrid(eye, out ex, out ey, out eh)) return 0;
            int rc = (int)Math.Ceiling(SwashReachM / R.Dx);
            int i0 = Math.Max(1, (int)ex - rc), i1 = Math.Min(N - 2, (int)ex + rc), j0 = Math.Max(1, (int)ey - rc), j1 = Math.Min(N - 2, (int)ey + rc);
            double clock = SurfField.Clock(f.Om[SurfField.Dom], t) - f.Phase0[SurfField.Dom];
            float T = (float)(2 * Math.PI / f.Om[SurfField.Dom]);
            int cap = Math.Min(MaxSwashTris, budget);
            // nearest first: rings out from the camera
            for (int r = 0; r <= rc && SwashTris + 2 <= cap; r++)
                for (int j = Math.Max(j0, (int)ey - r); j <= Math.Min(j1, (int)ey + r) && SwashTris + 2 <= cap; j++)
                    for (int i = Math.Max(i0, (int)ex - r); i <= Math.Min(i1, (int)ex + r) && SwashTris + 2 <= cap; i++)
                    {
                        if (Math.Max(Math.Abs(i - (int)ex), Math.Abs(j - (int)ey)) != r) continue;
                        int c = i + N * j;
                        if (float.IsNaN(f.ShoreX[c])) continue;
                        double dxm = (i + 0.5 - ex) * R.Dx, dym = (j + 0.5 - ey) * R.Dx;
                        if (dxm * dxm + dym * dym > SwashReachM * SwashReachM) { SwashSkipped++; continue; }
                        // corners: the ground (CornerBed) + the lift; per corner the column's distance and phase
                        // (the corner's own: the mean of the swash columns touching it, so neighbours share their edges)
                        Vector3D p00 = Ground(R, b, i, j, ex, ey), p10 = Ground(R, b, i + 1, j, ex, ey), p01 = Ground(R, b, i, j + 1, ex, ey), p11 = Ground(R, b, i + 1, j + 1, ex, ey);
                        Vector2 u00 = SwashUv(f, i, j, clock, c), u10 = SwashUv(f, i + 1, j, clock, c), u01 = SwashUv(f, i, j + 1, clock, c), u11 = SwashUv(f, i + 1, j + 1, clock, c);
                        Vector3D mid = (p00 + p11) * 0.5;
                        Vector3 up = (Vector3)Vector3D.Normalize(mid - R.Centre);
                        double dist = Vector3D.Distance(eye, mid);
                        float fade = (float)(1 - Smooth((dist - 0.75 * SwashReachM) / (0.25 * SwashReachM)));
                        // up the beach: the way the distance from the still-water line grows, in the shader's frame
                        double ux = Diff(f.ShoreX, c, 1, i, N), uy = Diff(f.ShoreX, c, N, j, N);
                        Vector3 upW = (Vector3)R.E1 * (float)ux + (Vector3)R.E2 * (float)uy;
                        float upA = (float)Math.Atan2(Vector3.Dot(upW, T2), Vector3.Dot(upW, T1));
                        var col = new Vector4(f.Run2[c], f.Beta[c], T, upA);
                        Swash(p00, p10, p11, u00, u10, u11, up, col, fade, phaseCode, eye, mid, mat);
                        Swash(p00, p11, p01, u00, u11, u01, up, col, fade, phaseCode, eye, mid, mat);
                        SwashTris += 2;
                    }
            return SwashTris;
        }

        /// <summary>Corner (I, J) of the ground, lifted SwashLift and more with distance from the camera (ex, ey grid):
        /// the terrain is drawn coarser far off and would cover a sheet a few cm over the ground read (CHOSEN 2 mm a metre).</summary>
        static Vector3D Ground(Region R, Basin b, int I, int J, double ex, double ey)
        {
            double d = Math.Sqrt((I - ex) * (I - ex) + (J - ey) * (J - ey)) * R.Dx;
            return R.CornerWorld(I, J, HydroSession.CornerBed(b, I, J) + SwashLift + 0.002 * d);
        }

        /// <summary>The difference of a column field along one axis (stride 1 or N) at column c (position k on that
        /// axis), central where both sides have it.</summary>
        static double Diff(float[] a, int c, int stride, int k, int N)
        {
            bool lo = k > 0 && !float.IsNaN(a[c - stride]), hi = k < N - 1 && !float.IsNaN(a[c + stride]);
            return lo && hi ? (a[c + stride] - a[c - stride]) * 0.5 : hi ? a[c + stride] - a[c] : lo ? a[c] - a[c - stride] : 0;
        }

        /// <summary>Corner (I, J) of the swash: (the bores' phase at the still-water line, distance up the beach m), the
        /// mean over the swash columns touching it (or column c's own).</summary>
        static Vector2 SwashUv(SurfField f, int I, int J, double clock, int c)
        {
            int N = f.N, k = 0; double th = 0, x = 0;
            for (int dj = -1; dj <= 0; dj++)
                for (int di = -1; di <= 0; di++)
                {
                    int i = I + di, j = J + dj; if (i < 0 || j < 0 || i >= N || j >= N) continue;
                    int u = i + N * j; if (float.IsNaN(f.ShoreX[u])) continue;
                    // a neighbour fed by another stretch of shore (its phase far from this column's) is left out
                    if (Math.Abs(f.ShoreTheta[u] - f.ShoreTheta[c]) > Math.PI) continue;
                    th += f.ShoreTheta[u]; x += f.ShoreX[u]; k++;
                }
            if (k == 0) { th = f.ShoreTheta[c]; x = f.ShoreX[c]; k = 1; }
            return new Vector2((float)(th / k - clock), (float)(x / k));
        }

        static void Swash(Vector3D a, Vector3D b, Vector3D c, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 up, Vector4 col, float fade, float phaseCode, Vector3D eye, Vector3D mid, MyStringId mat)
        {
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.Position0 = a; bb.Position1 = b; bb.Position2 = c; bb.Position3 = a;
            bb.UV0 = ua; bb.UV1 = ub; bb.UV2 = uc;
            bb.Normal0 = up; bb.Normal1 = up; bb.Normal2 = up;
            bb.Color = col;
            bb.AlphaCutout = MarkSwash;
            bb.Reflectivity = fade;
            bb.SoftParticleDistanceScale = phaseCode;
            Common(ref bb, eye, mid, mat);
            MyRenderProxy.AddBillboard(bb);
        }

        // ------------------------------------------------------------------ the surf's own texture and material
        internal const string TexResource = "HopelessHydro.assets.Surf.dds";
        internal const long TexBytes = 1398228;                  // sha256 a209e021b2b8a71a...
        internal static string TexPath, TexFault;
        internal static string MaterialName { get { return Brand.Prefix + "_Surf"; } }
        static MyStringId _mat; static bool _requested;

        /// <summary>Write the embedded surf texture to folder\Textures\HopelessHydroSurf.dds and read it back.</summary>
        internal static void WriteTexture(string folder)
        {
            try
            {
                byte[] want;
                using (var input = HopelessWorlds.WLog.Open(TexResource))
                {
                    if (input == null) throw new InvalidOperationException("the surf texture " + TexResource + " is missing from the DLL and asset folder");
                    using (var ms = new System.IO.MemoryStream()) { input.CopyTo(ms); want = ms.ToArray(); }
                }
                if (want.Length != TexBytes) throw new InvalidOperationException("the embedded surf texture is " + want.Length + " bytes, not " + TexBytes);
                string path = System.IO.Path.Combine(folder, "Textures", Brand.Prefix + "Surf.dds");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                bool same = false;
                if (System.IO.File.Exists(path)) { var got0 = System.IO.File.ReadAllBytes(path); same = got0.Length == want.Length; for (int i = 0; same && i < want.Length; i++) if (got0[i] != want[i]) same = false; }
                if (!same) System.IO.File.WriteAllBytes(path, want);
                var got = System.IO.File.ReadAllBytes(path);
                same = got.Length == want.Length; for (int i = 0; same && i < want.Length; i++) if (got[i] != want[i]) same = false;
                if (!same) throw new System.IO.IOException("the surf texture on disk does not match the embedded one after writing it");
                TexPath = path;
                Log.Line("surf: its texture written and read back (" + got.Length + " bytes, 512 x 512, 10 mips: lace, white water, bubbles, streaks) -> " + path);
            }
            catch (Exception ex) { TexFault = ex.Message; TexPath = null; Log.Line("surf: NO texture -- " + ex.Message + "; the foam and the swash are not drawn (the waves still break on the mesh)"); }
        }

        /// <summary>The surf's material: the water's (lit, soft-particle), on the surf texture. Null until the texture is written.</summary>
        static MyTransparentMaterial Material()
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(MaterialName), MyTransparentMaterialTextureType.FileTexture,
                TexPath, TexPath, 1f, true, false,
                Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2.0f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }

        /// <summary>The surf's material once the renderer has it (asked for on first use); false until then.</summary>
        internal static bool Mat(out MyStringId id)
        {
            id = _mat;
            if (TexPath == null) return false;
            if (!_requested) { _mat = MyStringId.GetOrCompute(MaterialName); RenderHook.RequestTransparent(MaterialName, Material); _requested = true; id = _mat; }
            return RenderHook.TransparentReady(MaterialName);
        }

        internal static string Status()
        {
            if (Off) return "surf OFF (" + Faults + " faults: " + Fault + ")";
            var f = View.Cur;
            return "surf: " + (f == null ? Last : f.Describe()) + "; " + Solves + " solves of " + Launches + " (the swell's heading followed at " + (double.IsNaN(_lag) ? "-" : (_lag * 180 / Math.PI).ToString("0")) + " deg" + (View.W < 1 ? ", fading in " + (View.W * 100).ToString("0") + " %" : "") + "); drawn " + SurfTris + " foam and " + SwashTris + " swash triangles" + (OverlayOff ? " (overlay OFF)" : "");
        }
    }
}
