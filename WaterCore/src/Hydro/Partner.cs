// HOPELESS WATER AS PARTNER (Hopeless Worlds, 2026-10-21). Owner: Hopeless Water draws the oceans and the bigger bodies,
// Hydro the flowing water and the smaller lakes; GaianProphesy's manifest (v4) says who owns each body. Hydro steps aside
// for a body only when Water is there AND says it draws that planet's water: otherwise Hydro draws everything, as before.
// Found the Interop way (no assembly reference either way): AppDomain data under a string key, a delegate of mscorlib types.
//   "HopelessWater.Draws/1"  Func<string planetSubtype, bool>   true: Water draws that planet's Water-owned bodies
//   "HopelessWater.Far/1"    Func<string planetSubtype, bool> (stage 3 step 3) true: Water also draws that planet's bodies from
//                            orbit down; Hydro's far layer then leaves them all to it
//   "HopelessWater.Near/1"   Func<string planetSubtype, int body, double x, double y, double z, double reach, bool>
//                            (stage 3, 2026-10-21) true: Water draws body (-1 the sea, else the manifest's lake) at planet-frame
//                            direction (x, y, z) and reach m round it -- its built tile holds it and its moving surface reaches it.
//                            Everywhere else Hydro draws Water's bodies too (its far layer, its region), and swims them.
using System;
using VRageMath;

namespace HopelessHydro
{
    internal static class Partner
    {
        internal const string DrawsKey = "HopelessWater.Draws/1";
        static Func<string, bool> _draws; static int _age = 120; static bool _broken;   // _age starts due: the first ask looks
        internal static int Asked, Yes;

        /// <summary>Whether Hopeless Water draws this planet's Water-owned bodies (looked up at most every 2 s; a partner that
        /// throws is never asked again: the two plugins then ignore each other, which is where they started).</summary>
        internal static bool Draws(string planet)
        {
            if (_broken || planet == null) return false;
            if (++_age > 120) { _age = 0; try { _draws = AppDomain.CurrentDomain.GetData(DrawsKey) as Func<string, bool>; } catch (Exception) { _draws = null; } }
            if (_draws == null) return false;
            try { Asked++; bool y = _draws(planet); if (y) Yes++; return y; }
            catch (Exception ex) { _broken = true; Log.Line("Hopeless Water's draws-bridge threw (Hydro draws everything again): " + ex.Message); return false; }
        }

        internal const string FarKey = "HopelessWater.Far/1";
        static Func<string, bool> _far; static int _farAge = 120;
        /// <summary>Stage 3 step 3: whether Hopeless Water draws this planet's bodies from orbit down too (its own far layer,
        /// from Water 0.9.0). Then Hydro's far layer draws none of Water's bodies; before that (Water 0.8.0) Hydro draws them
        /// wherever Water's near surface does not (Near).</summary>
        internal static bool Far(string planet)
        {
            if (_broken || planet == null) return false;
            if (++_farAge > 120) { _farAge = 0; try { _far = AppDomain.CurrentDomain.GetData(FarKey) as Func<string, bool>; } catch (Exception) { _far = null; } }
            if (_far == null) return false;
            try { return _far(planet); }
            catch (Exception ex) { _broken = true; Log.Line("Hopeless Water's far-bridge threw (Hydro draws everything again): " + ex.Message); return false; }
        }

        internal const string NearKey = "HopelessWater.Near/1";
        static Func<string, int, double, double, double, double, bool> _near; static int _nearAge = 120;
        internal static long NearAsked, NearYes;
        /// <summary>Whether Hopeless Water draws this body here (and reach m round it). False when Water does not say so, or
        /// its bridge broke: then Hydro draws and swims the body itself.</summary>
        internal static bool Near(string planet, int body, Vector3D dir, double reach)
        {
            if (_broken || planet == null || body < -1) return false;
            if (++_nearAge > 120) { _nearAge = 0; try { _near = AppDomain.CurrentDomain.GetData(NearKey) as Func<string, int, double, double, double, double, bool>; } catch (Exception) { _near = null; } }
            if (_near == null) return false;
            try { NearAsked++; bool y = _near(planet, body, dir.X, dir.Y, dir.Z, reach); if (y) NearYes++; return y; }
            catch (Exception ex) { _broken = true; Log.Line("Hopeless Water's near-bridge threw (Hydro draws everything again): " + ex.Message); return false; }
        }

        // 0.18.0 (owner, 2026-10-22: "apply it everywhere"): Hopeless Water's GPU water draws ALL of a planet's far water -- the sea,
        // every lake of either owner, and the rivers -- as GPU meshes with the shared water shader (Water 0.10.0, GpuWater.cs).
        //   "HopelessWater.FarAll/1"  Func<string planetSubtype, bool>  true: Hydro's far layer draws none of that planet's water.
        // It steps aside for Hydro's simulated region itself, as this far layer did: Hydro publishes where that region is and
        // what it holds (PublishRegion), so the near water stays Hydro's.
        internal const string FarAllKey = "HopelessWater.FarAll/1";
        static Func<string, bool> _farAll; static int _farAllAge = 120;
        internal static bool FarAll(string planet)
        {
            if (_broken || planet == null) return false;
            if (++_farAllAge > 120) { _farAllAge = 0; try { _farAll = AppDomain.CurrentDomain.GetData(FarAllKey) as Func<string, bool>; } catch (Exception) { _farAll = null; } }
            if (_farAll == null) return false;
            try { return _farAll(planet); }
            catch (Exception ex) { _broken = true; Log.Line("Hopeless Water's far-all bridge threw (Hydro draws its far water again): " + ex.Message); return false; }
        }

        /// <summary>0.18.0: what Hopeless Water's GPU water needs to step aside for the simulated region, as this far layer does
        /// (FarWaterLayer: a lake whose water is in the region is not drawn in the region; a river is not drawn where the
        /// region's water has reached it). Three AppDomain entries, mscorlib types only:
        ///   "HopelessHydro.Region/1"  Func&lt;double[]&gt;: null, or the hydrated region on the planet being drawn: planet centre (3),
        ///                             up (3), E1 (3), E2 (3), R0, N, Dx -- its columns are the gnomonic plane round up at R0
        ///                             (Region.ToGrid), N x N of Dx metres, centred on up; then 1 when its own ocean is in (HydrationDriver.SeaIn:
        ///                             Hydro draws the sea there), else 0
        ///   "HopelessHydro.LakeIn/1"  Func&lt;int, bool&gt;: the manifest's lake L has its water in that region
        ///   "HopelessHydro.WetAt/1"   Func&lt;double, double, double, bool&gt;: the region's column under planet direction (x, y, z) is
        ///                             wet (FarWaterLayer.WetIn)</summary>
        /// <summary>2026-11-10: the lips of region R as "HopelessHydro.Falls/1" gives them (the Lab calls it for its own region).</summary>
        internal const int FallSegs = 8;
        /// <summary>2026-11-10: the lips of region R as "HopelessHydro.Falls/1" gives them (the Lab calls it for its own region):
        /// { Dx, g, Segs, then per lip: out over the edge (3), up (3), q (m^2/s), the drop (m), the pool's depth at the foot (m, 2026-11-10: the
        /// diffuse particles' plunge pool; 0: the water lands on rock), and Segs + 1 points of the nappe from the
        /// planet's centre (3 each) }. The path: off the lip at Rouse's brink speed, a free fall (x = V_b t, z = g t^2 / 2) of equal time
        /// steps down to the body's level; where the ground (the region's own beds, the highest of the 4 round) stands in its way the water runs down the
        /// rock face instead -- the point is moved out to where the ground is under it, 0.15 m clear (a cascade, not a free fall).</summary>
        // The game thread builds this path every frame (GpuFalls). A cliff of seeps is thousands of lips.
        // 2026-11-13 13:57: that list was about 4.4 MB and 15-190 ms a frame, and 256 of them drew at once. The
        // volume still spills on every lip (Basin.Outfall). Only the sheets near the camera, with a real drop, are pathed.
        internal const int FallDrawMax = 32;
        internal static Vector3D DrawEye; internal static bool DrawEyeSet;
        static readonly int[] _drawAt = new int[FallDrawMax];
        static readonly float[] _drawSc = new float[FallDrawMax];

        internal static double[] FallsOf(Region R)
        {
            if (R == null) return null;
            var lips = R.Basin.Lips; if (lips.Length == 0) return null;
            int nkeep = 0; float worst = 0;
            for (int li = 0; li < lips.Length; li++)
            {
                var lp0 = lips[li];
                float drop = lp0.Top - lp0.Bottom;
                if (drop < 2f || lp0.Q < 0.02f) continue;
                float sc = drop;
                if (DrawEyeSet)
                {
                    int ci = lp0.C % R.N, cj = lp0.C / R.N;
                    double d = Vector3D.Distance(DrawEye, R.PlanePoint(ci + 0.5, cj + 0.5));
                    if (d > 700) continue;
                    sc = drop * (float)(200.0 / (200.0 + d));
                }
                if (nkeep < FallDrawMax)
                {
                    _drawAt[nkeep] = li; _drawSc[nkeep] = sc;
                    if (nkeep == 0 || sc < worst) worst = sc;
                    nkeep++;
                    if (nkeep == FallDrawMax) { worst = _drawSc[0]; for (int t = 1; t < nkeep; t++) if (_drawSc[t] < worst) worst = _drawSc[t]; }
                }
                else if (sc > worst)
                {
                    int w = 0; for (int t = 1; t < nkeep; t++) if (_drawSc[t] < _drawSc[w]) w = t;
                    _drawAt[w] = li; _drawSc[w] = sc;
                    worst = _drawSc[0]; for (int t = 1; t < nkeep; t++) if (_drawSc[t] < worst) worst = _drawSc[t];
                }
            }
            if (nkeep == 0) return null;
            var B = R.Basin; double g = B.G; int S = FallSegs, per = 9 + 3 * (S + 1);
            var o = new double[3 + per * nkeep]; o[0] = R.Dx; o[1] = g; o[2] = S; int k = 3;
            Func<double, double, double> bed = (x, y) =>
            {
                x -= 0.5; y -= 0.5; int i0 = (int)Math.Floor(x), j0 = (int)Math.Floor(y); double fx = x - i0, fy = y - j0;
                Func<int, int, double> at = (i, j) => { i = Math.Max(0, Math.Min(R.N - 1, i)); j = Math.Max(0, Math.Min(R.N - 1, j)); return B.Bed[i + R.N * j]; };
                // 2026-11-10 the HIGHEST of the four columns round the point, not their blend: any surface drawn through these heights
                // (the game's mesher, the Lab's grid) lies under it, so the sheet clears the rock as drawn (Lab: blended, 34 of 38
                // sheets ran inside the drawn cliff)
                return Math.Max(Math.Max(at(i0, j0), at(i0 + 1, j0)), Math.Max(at(i0, j0 + 1), at(i0 + 1, j0 + 1)));
            };
            for (int kept = 0; kept < nkeep; kept++)
            {
                var lp = lips[_drawAt[kept]];
                int i = lp.C % R.N, j = lp.C / R.N;
                double ox = lp.Dir == 0 ? 1 : lp.Dir == 1 ? -1 : 0, oy = lp.Dir == 2 ? 1 : lp.Dir == 3 ? -1 : 0;
                double fx = i + 0.5 + 0.5 * ox, fy = j + 0.5 + 0.5 * oy;           // the lip: the face's middle (columns)
                var d = Vector3D.Normalize(R.PlanePoint(fx, fy) - R.Centre);
                var outw = lp.Dir == 0 ? R.E1 : lp.Dir == 1 ? -R.E1 : lp.Dir == 2 ? R.E2 : -R.E2;
                outw = Vector3D.Normalize(outw - d * Vector3D.Dot(outw, d));
                double H = lp.Top - lp.Bottom, yb, vb; Basin.Brink(lp.Q, g, out yb, out vb);
                double T = Math.Sqrt(2 * H / g);
                o[k++] = outw.X; o[k++] = outw.Y; o[k++] = outw.Z; o[k++] = d.X; o[k++] = d.Y; o[k++] = d.Z; o[k++] = lp.Q; o[k++] = H;
                int kPool = k++;   // the pool's depth, once the foot is known (below)
                double xPrev = 0;
                for (int s = 0; s <= S; s++)
                {
                    double t = T * s / S, x = vb * t, z = lp.Top - yb * 0.5 - 0.5 * g * t * t;
                    if (s == S) z = lp.Bottom;
                    x = Math.Max(x, xPrev);
                    // the rock face: step out until the ground is under the water (0.15 m clear), at most 6 columns
                    for (int w = 0; w < 120 && bed(fx + ox * x / R.Dx, fy + oy * x / R.Dx) > z - 0.15; w++) x += R.Dx * 0.05;
                    xPrev = x;
                    var p = Vector3D.Normalize(R.PlanePoint(fx + ox * x / R.Dx, fy + oy * x / R.Dx) - R.Centre) * (R.R0 + z);
                    o[k++] = p.X; o[k++] = p.Y; o[k++] = p.Z;
                }
                {   // the pool: the lower body's level over the ground at the foot (the blend of the four columns there: the water's own bed)
                    double xf = xPrev, ffx = fx + ox * xf / R.Dx - 0.5, ffy = fy + oy * xf / R.Dx - 0.5; int i0 = (int)Math.Floor(ffx), j0 = (int)Math.Floor(ffy); double tx = ffx - i0, ty = ffy - j0;
                    Func<int, int, double> at = (ii, jj) => { ii = Math.Max(0, Math.Min(R.N - 1, ii)); jj = Math.Max(0, Math.Min(R.N - 1, jj)); return B.Bed[ii + R.N * jj]; };
                    double bf = (at(i0, j0) * (1 - tx) + at(i0 + 1, j0) * tx) * (1 - ty) + (at(i0, j0 + 1) * (1 - tx) + at(i0 + 1, j0 + 1) * tx) * ty;
                    o[kPool] = Math.Max(0, lp.Bottom - bf);
                }
            }
            return o;
        }

        /// <summary>2026-11-11 (Hopeless Waters' diffuse particles in the rapids and the river mouths): a window of n x n of region R's columns
        /// from column (ci, cj), as the GPU's near-shore window lays its own (GpuSurf's buffers: bed, depth, face velocities, the surface's
        /// vertical speed, breaking): { float[] bed (m on R0), float[] depth, float[] uv (2 a column: U, V), float[] qf (4 a column: x 1 =
        /// spawn nothing here, w the surface's vertical speed), float[] nh (4: z 1 breaking), double[] { Centre (3), Up (3), E1 (3), E2 (3),
        /// R0, N, Dx, ci, cj } }. A column under Water's body (blocked, or a mouth zone Water draws) is that body's still water at its level and
        /// spawns nothing (Water's own particles are there); an unknown one or one off the region is dry ground. Null on a ring.</summary>
        internal static object[] ColumnsOf(Region R, int ci, int cj, int n)
        {
            if (R == null || R.Ring) return null;
            var B = R.Basin; int N = R.N; var bed = new float[n * n]; var dep = new float[n * n]; var uv = new float[2 * n * n]; var qf = new float[4 * n * n]; var nh = new float[4 * n * n];
            var ws = B.Ws; var brk = B.Breaking;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int a = i + n * j, gi = ci + i, gj = cj + j;
                    if (gi < 0 || gj < 0 || gi >= N || gj >= N) { bed[a] = 1000; qf[4 * a] = 1; continue; }
                    int c = gi + N * gj;
                    if (!B.Known[c]) { bed[a] = 1000; qf[4 * a] = 1; continue; }
                    bed[a] = (float)B.Bed[c];
                    bool other = B.Blocked(c) || (B.NoDraw != null && B.NoDraw[c]);
                    if (other)
                    {
                        float l = B.BodyLevel != null ? B.BodyLevel[c] : float.NaN;
                        dep[a] = float.IsNaN(l) ? 0 : Math.Max(0, l - (float)B.Bed[c]); qf[4 * a] = 1; continue;
                    }
                    dep[a] = (float)B.Depth(c);
                    uv[2 * a] = B.U[c]; uv[2 * a + 1] = B.V[c];
                    if (ws != null) qf[4 * a + 3] = ws[c];
                    if (brk != null) nh[4 * a + 2] = brk[c];
                }
            return new object[] { bed, dep, uv, qf, nh, new double[] { R.Centre.X, R.Centre.Y, R.Centre.Z, R.Up.X, R.Up.Y, R.Up.Z, R.E1.X, R.E1.Y, R.E1.Z, R.E2.X, R.E2.Y, R.E2.Z, R.R0, N, R.Dx, ci, cj } };
        }

        internal static void PublishRegion()
        {
            AppDomain.CurrentDomain.SetData("HopelessHydro.Region/1", (Func<double[]>)(() =>
            {
                var R = HydrationDriver.HydratedRegion;
                if (R == null || R.Ring) return null;   // 2026-11-10: a ring's region is not a planet's gnomonic square: Water does not draw it
                return new[] { R.Centre.X, R.Centre.Y, R.Centre.Z, R.Up.X, R.Up.Y, R.Up.Z, R.E1.X, R.E1.Y, R.E1.Z, R.E2.X, R.E2.Y, R.E2.Z, R.R0, R.N, R.Dx, ReferenceEquals(HydrationDriver.SeaIn, R) ? 1.0 : 0.0 };
            }));
            // 2026-11-11 the columns round a world point for the diffuse particles: { x, y, z (world), n } -> ColumnsOf the window centred there
            AppDomain.CurrentDomain.SetData("HopelessHydro.Columns/1", (Func<double[], object[]>)(q =>
            {
                var R = HydrationDriver.HydratedRegion; if (R == null || R.Ring || q == null || q.Length < 4) return null;
                double x, y, h; if (!R.ToGrid(new Vector3D(q[0], q[1], q[2]), out x, out y, out h)) return null;
                int n = (int)q[3], ci = (int)Math.Floor(x) - n / 2, cj = (int)Math.Floor(y) - n / 2;
                if (ci + n <= 0 || cj + n <= 0 || ci >= R.N || cj >= R.N) return null;
                return ColumnsOf(R, ci, cj, n);
            }));
            AppDomain.CurrentDomain.SetData("HopelessHydro.LakeIn/1", (Func<int, bool>)(L => HydrationDriver.LakeIn(L)));
            AppDomain.CurrentDomain.SetData("HopelessHydro.WetAt/1", (Func<double, double, double, bool>)((x, y, z) =>
            {
                var R = HydroSession.Region;
                return R != null && FarWaterLayer.WetIn(R, new Vector3D(x, y, z));
            }));
            AppDomain.CurrentDomain.SetData(OwnKey, (Func<double[], byte[]>)OwnAnswer);
        }

        // 2026-10-26 STAGE B PART 2 (ShoreOwn): the blocks of the region whose water Hydro draws and swims by depth (the shallows), so
        // Hopeless Water discards its own water and its swimmer steps aside there:
        //   "HopelessHydro.Own/1"  Func<double[] h, byte[]>: h[0] in: the version the caller holds. Returns null when that is still the
        //                          version, else the mask (NB x NB bytes, 1: Hydro's; empty: none) and fills h (at least 18 long):
        //                          version, N, Dx, Block, NB, R0, centre (3), up (3), E1 (3), E2 (3) -- the region's grid as Region.ToGrid
        //                          reads it (column i = floor(dot(p, E1) / Dx + N / 2), p the gnomonic point at R0 round up)
        internal const string OwnKey = "HopelessHydro.Own/1";
        internal static byte[] OwnAnswer(double[] h)
        {
            if (h == null || h.Length < 18) return null;
            var R = HydrationDriver.HydratedRegion;
            var m = R != null && !R.Ring && ReferenceEquals(R, HydroSession.Region) ? HydroSession.OwnFor(R) : null;
            int ver = m != null ? m.Version : 0;
            if ((int)h[0] == ver) return null;
            h[0] = ver;
            if (m == null) { for (int k = 1; k < 18; k++) h[k] = 0; return new byte[0]; }
            h[1] = R.N; h[2] = R.Dx; h[3] = ShoreOwn.Block; h[4] = m.NB; h[5] = R.R0;
            h[6] = R.Centre.X; h[7] = R.Centre.Y; h[8] = R.Centre.Z; h[9] = R.Up.X; h[10] = R.Up.Y; h[11] = R.Up.Z;
            h[12] = R.E1.X; h[13] = R.E1.Y; h[14] = R.E1.Z; h[15] = R.E2.X; h[16] = R.E2.Y; h[17] = R.E2.Z;
            return (byte[])m.Own.Clone();
        }

        // 2026-10-24 THE INTERACTION (Hopeless Water's GpuWake: waves, wakes, displacement, downwash, splashes, grid buoyancy). Water runs
        // it for both mods' water; Hydro publishes its own surface so Water's sources push it and float grids on it, and takes the
        // field back for the near water it draws:
        //   "HopelessHydro.SurfaceAt/1"    Func<double, double, double, double[]>: Hydro's own water at a world point: {depth under
        //                                  the moving surface (m), up (3), the surface's distance from the centre, the centre (3)},
        //                                  or null (no water of Hydro's there; where Water draws, it is Water's: WaterAt)
        //   "HopelessWater.WakeAt/1"       read: the field at a world point {h, gradient (3, world), foam}, or null
        //   "HopelessWater.Interaction/1"  read: Water's interaction is running -- Hydro's own player wake and splash stand aside
        internal static void PublishSurface()
        {
            // 2026-11-10 WATERFALLS (Falls.cs, task #107): the lips spilling the last step, as FallsOf gives them
            AppDomain.CurrentDomain.SetData("HopelessHydro.Falls/1", (Func<double[]>)(() => FallsOf(HydroSession.Region)));
            AppDomain.CurrentDomain.SetData("HopelessHydro.SurfaceAt/1", (Func<double, double, double, double[]>)((x, y, z) =>
            {
                var w = HydroSession.WaterAt(new Vector3D(x, y, z));
                if (!w.Hit) return null;
                return new[] { w.Depth, w.Up.X, w.Up.Y, w.Up.Z, w.SurfaceRadius, w.Centre.X, w.Centre.Y, w.Centre.Z, w.Ring ? 1.0 : 0.0 };   // [8] 2026-11-10: 1 on a ring
            }));
        }
        static Func<double, double, double, double[]> _wakeAt; static Func<bool> _interaction; static int _wakeAge = 120;
        static void LookWake()
        {
            if (++_wakeAge < 120) return;
            _wakeAge = 0;
            try { _wakeAt = AppDomain.CurrentDomain.GetData("HopelessWater.WakeAt/1") as Func<double, double, double, double[]>; _interaction = AppDomain.CurrentDomain.GetData("HopelessWater.Interaction/1") as Func<bool>; }
            catch (Exception) { _wakeAt = null; _interaction = null; }
        }
        /// <summary>Is Water's interaction running (so Hydro's own wake and splash stand aside)?</summary>
        internal static bool WaterInteracts
        {
            get { if (_broken) return false; LookWake(); var f = _interaction; if (f == null) return false; try { return f(); } catch (Exception ex) { _broken = true; Log.Line("Hopeless Water's interaction bridge threw (Hydro's own wake and splash again): " + ex.Message); return false; } }
        }
        /// <summary>Water's field at a world point: {h, gradient (3), foam}, or null.</summary>
        internal static double[] WakeAt(Vector3D p)
        {
            if (_broken) return null; LookWake(); var f = _wakeAt; if (f == null) return null;
            try { return f(p.X, p.Y, p.Z); } catch (Exception ex) { _broken = true; Log.Line("Hopeless Water's wake bridge threw: " + ex.Message); return null; }
        }

        // 2026-10-25 STAGE B OF THE HYBRID SHORE (Hopeless Tides' layered FFT over column water, owner: "could that be applied to space
        // engineers?"): Water's sea -- its Fourier sea and swells, scaled by the depth (FftSea.ShoreScale), exactly what it draws -- laid on
        // this region's sea columns, faded in by depth over the surf (NearLod.Animate), so the two mods' seas are one surface where they meet.
        //   "HopelessWater.SeaAt/1"  Func<double[] q, int n, bool rest, double[] o, int>: n points q[5k..] = world (3), mesh cell (m), depth
        //                            (m); o[7k..] = height over the still level, horizontal motion (world 3), slope (world gradient 3);
        //                            o[7k] NaN where Water does not answer
        internal const string SeaAtKey = "HopelessWater.SeaAt/1";
        static Func<double[], int, bool, double[], int> _seaAt; static int _seaLooked = int.MinValue; static bool _seaBroken;
        internal static long SeaAsked, SeaAnswered;
        internal static Func<double[], int, bool, double[], int> SeaFn
        {
            get
            {
                if (_seaBroken) return null;
                int now = Environment.TickCount;
                if (_seaLooked == int.MinValue || now - _seaLooked > 2000) { _seaLooked = now; try { _seaAt = AppDomain.CurrentDomain.GetData(SeaAtKey) as Func<double[], int, bool, double[], int>; } catch (Exception) { _seaAt = null; } }
                return _seaAt;
            }
        }
        /// <summary>Water's sea at n points (see above); 0 and every o[7k] NaN when Water is not there or its bridge broke.</summary>
        internal static int SeaAt(double[] q, int n, bool rest, double[] o)
        {
            var f = SeaFn;
            if (f == null) { for (int k = 0; k < n && 7 * k < o.Length; k++) o[7 * k] = double.NaN; return 0; }
            try { int got = f(q, n, rest, o); SeaAsked += n; SeaAnswered += got; return got; }
            catch (Exception ex) { _seaBroken = true; Log.Line("Hopeless Water's sea bridge threw (the surf alone again): " + ex.Message); for (int k = 0; k < n && 7 * k < o.Length; k++) o[7 * k] = double.NaN; return 0; }
        }

        internal static string Describe() { return "partner: " + (_broken ? "Hopeless Water's bridge broke" : _draws == null ? "no Hopeless Water drawing (Hydro draws every body)" : "Hopeless Water draws its bodies (" + Yes + "/" + Asked + " asks yes; where: " + NearYes + "/" + NearAsked + " places yes)"); }
    }
}
