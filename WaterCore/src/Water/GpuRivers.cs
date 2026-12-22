// THE RIVERS ON THE GPU, AND WHAT HYDRO TELLS THE GPU WATER (0.10.0, 2026-10-23). Owner: "I landed on earthlike to find tons
// of water but zero lakes covered by our new tech. I need you to apply it everywhere".
//
// RIVERS: the manifest's river graph as ribbons, chosen by the very same shared code Hydro's far layer used
// (HopelessWorlds.FarRivers: node to downstream node, the river's own width and at least a pixel, the horizon, the budget), and
// drawn by the GPU water (GpuShader mode 2) with the codes Hydro's far layer sent (FarWater.Tri): Color (VarCode, NoCrest,
// MaskCode, -(depth + 1)), reflective = FlowCode(the current) + rain, AlphaCutout = WindCode(east, the phase frame's up), the
// phase frame the simulated region's own (else the camera's foot snapped, SnappedPhase), the cell the segment's length. A
// segment is drawn only where the ground holds a channel for it (Hydro 0.11.1, HasChannel: both banks w/2 + 2 m to the side
// of its middle no more than BankM under its surface), read a few hundred lookups a frame and kept.
//
// HYDRO: Hopeless Hydro 0.18.0 publishes where its simulated region is ("HopelessHydro.Region/1"), which of the manifest's
// lakes have their water in it ("HopelessHydro.LakeIn/1") and whether a column of it is wet ("HopelessHydro.WetAt/1"). The
// GPU water then draws every body -- Hydro's lakes and sea too -- and steps aside in that square for the water Hydro
// simulates there, as Hydro's own far layer stepped aside for it (FarWater: sea.Skip Inside(SeaIn), lakes.SkipTag
// LakeIn && Inside, rivers.Skip WetIn). An older Hydro publishes none of this: the GPU then draws Water's bodies alone and
// Hydro's far layer keeps its own (it is asked through "HopelessWater.FarAll/1", which says yes only for a frame drawn whole).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using VRageMath;
using HopelessWorlds;
using W = HopelessWorlds;

namespace HopelessWater
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuRiver
    {
        internal Vector4 A, B;      // the ends from the planet's centre (m); w: the drawn half-widths
        internal Vector4 SA, SB;    // the sides at the ends (unit); SB.w: the cell (m)
        internal Vector4 Up;        // the segment's up; w: the phase frame
        internal Vector4 Bd0, Bd1;  // Color; (custom projection, reflective, AlphaSaturation, AlphaCutout)
    }

    /// <summary>Hydro's region as it publishes it (Partner.PublishRegion, Hydro 0.18.0).</summary>
    internal sealed class HydroRegion
    {
        internal Vector3D Centre, Up, E1, E2; internal double R0, Side; internal bool SeaIn;
    }

    /// <summary>2026-10-26 STAGE B PART 2 (Hydro's ShoreOwn): the blocks of Hydro's region whose water Hydro draws and swims by depth (the
    /// shallows), as "HopelessHydro.Own/1" gives them. Water discards its own water there (the GPU shader, per block) and its swimmer
    /// steps aside there (WaterBody.At). The grid is Region.ToGrid's: column i = floor(dot(p, E1) / Dx + N / 2), p the gnomonic point at
    /// R0 round up; block (i / Block, j / Block).</summary>
    internal sealed class HydroOwn
    {
        internal int Version, N, Block, NB, Owned; internal double Dx, R0; internal Vector3D Centre, Up, E1, E2; internal byte[] Own;
        internal double BlockM { get { return Block * Dx; } }
        /// <summary>Is world point p over a block Hydro owns?</summary>
        internal bool At(Vector3D p)
        {
            Vector3D d = p - Centre; double r = d.Length(); if (r < 1) return false;
            d /= r; double cos = Vector3D.Dot(d, Up); if (cos < 0.5) return false;
            Vector3D q = d * (R0 / cos) - Up * R0;
            double x = Vector3D.Dot(q, E1) / Dx + N * 0.5, y = Vector3D.Dot(q, E2) / Dx + N * 0.5;
            if (!(x >= 0 && y >= 0 && x < N && y < N)) return false;
            int bx = (int)Math.Floor(x) / Block, by = (int)Math.Floor(y) / Block;
            return bx < NB && by < NB && Own[bx + NB * by] != 0;
        }
        /// <summary>Is this mask the region the GPU is told of (Region/1)? Else it is not used (a region moved between the two asks).</summary>
        internal bool Matches(HydroRegion R)
        {
            return R != null && (R.Centre - Centre).Length() < 1 && Vector3D.Dot(R.Up, Up) > 1 - 1e-9 && Vector3D.Dot(R.E1, E1) > 1 - 1e-9
                && Math.Abs(R.R0 - R0) < 1e-3 && Math.Abs(R.Side - N * Dx) < 1e-3;
        }
    }

    internal static class HydroLink
    {
        // 2026-10-26 stage B part 2: Hydro's blocks by depth (HydroOwn), asked once a frame (OwnRefresh), changed only when Hydro's version does
        const string OwnKey = "HopelessHydro.Own/1";
        static Func<double[], byte[]> _own; static volatile HydroOwn _ownSnap; static int _ownVer = -1; static bool _ownBroken;
        static readonly double[] _ownH = new double[18];
        internal static bool OwnOff;                        // /water own off (diagnosis only; default on)
        internal static Func<HydroOwn> TestOwn;             // the test kit's stand-in
        internal static long OwnSteppedAside;
        /// <summary>Hydro's blocks by depth, or null (none, switched off, or its bridge broke). Any thread.</summary>
        internal static HydroOwn Own { get { return OwnOff ? null : _ownSnap; } }
        /// <summary>The mask when it is this region's (the GPU's), else null.</summary>
        internal static HydroOwn OwnFor(HydroRegion R) { var o = Own; return o != null && o.Matches(R) ? o : null; }
        /// <summary>Game thread, once a frame: a new mask when Hydro has one.</summary>
        internal static void OwnRefresh()
        {
            if (TestOwn != null) { _ownSnap = TestOwn(); return; }
            Look();
            var f = _own; if (f == null || _ownBroken) { _ownSnap = null; _ownVer = -1; return; }
            _ownH[0] = _ownVer;
            byte[] b;
            try { b = f(_ownH); }
            catch (Exception ex) { _ownBroken = true; _ownSnap = null; Log.Line("gpu water: Hydro's ownership bridge broke (Water draws its bodies whole again) -- " + ex.Message); return; }
            if (b == null) return;                            // the same version
            _ownVer = (int)_ownH[0];
            int nb = (int)_ownH[4];
            if (b.Length == 0 || nb <= 0 || b.Length != nb * nb || _ownH[2] <= 0 || _ownH[3] <= 0) { _ownSnap = null; return; }
            var o = new HydroOwn
            {
                Version = _ownVer, N = (int)_ownH[1], Dx = _ownH[2], Block = (int)_ownH[3], NB = nb, R0 = _ownH[5],
                Centre = new Vector3D(_ownH[6], _ownH[7], _ownH[8]), Up = new Vector3D(_ownH[9], _ownH[10], _ownH[11]),
                E1 = new Vector3D(_ownH[12], _ownH[13], _ownH[14]), E2 = new Vector3D(_ownH[15], _ownH[16], _ownH[17]), Own = b
            };
            foreach (var x in b) if (x != 0) o.Owned++;
            _ownSnap = o;
        }
        internal static string OwnDescribe()
        {
            if (OwnOff) return "Hydro's shallows: OFF (/water own on)";
            if (_ownBroken) return "Hydro's shallows: its bridge broke";
            if (_own == null) return "Hydro's shallows: no Hydro with ownership by depth";
            var o = _ownSnap;
            return o == null ? "Hydro's shallows: none now" : "Hydro's shallows: " + o.Owned + " of " + (o.NB * o.NB) + " blocks of " + o.BlockM.ToString("0") + " m are Hydro's (version " + o.Version + "); Water's swimmer stepped aside " + OwnSteppedAside + " times";
        }

        const string RegionKey = "HopelessHydro.Region/1", LakeInKey = "HopelessHydro.LakeIn/1", WetAtKey = "HopelessHydro.WetAt/1";
        // 2026-10-24 Hydro's own water surface at a world point (Partner.PublishSurface): {depth under the moving surface (m), up (3),
        // the surface's distance from the planet's centre, the centre (3)}, or null where Hydro has no water of its own there
#if !PACKAGE
        const string SurfaceAtKey = "HopelessHydro.SurfaceAt/1";
        static Func<double, double, double, double[]> _surfaceAt;
#endif
        static int _age = int.MaxValue / 2; static bool _hydroThere, _lets;
        static Func<double[]> _region; static Func<int, bool> _lakeIn; static Func<double, double, double, bool> _wetAt;
        internal static bool Broken;
        /// <summary>The test kit's stand-in (no AppDomain bridge there).</summary>
        internal static Func<bool> TestLets;

        static void Look()
        {
            if (++_age < 120) return;
            _age = 0;
            try
            {
                _region = AppDomain.CurrentDomain.GetData(RegionKey) as Func<double[]>;
                _lakeIn = AppDomain.CurrentDomain.GetData(LakeInKey) as Func<int, bool>;
                _wetAt = AppDomain.CurrentDomain.GetData(WetAtKey) as Func<double, double, double, bool>;
#if !PACKAGE
                _surfaceAt = AppDomain.CurrentDomain.GetData(SurfaceAtKey) as Func<double, double, double, double[]>;
#endif
                _own = AppDomain.CurrentDomain.GetData(OwnKey) as Func<double[], byte[]>;
#if PACKAGE
                _hydroThere = true;   // 2026-11-08: Hydro is in the package itself (the assembly is not named HopelessWaters there)
#else
                _hydroThere = false;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string n = a.GetName().Name;
                    if (n != null && (n.StartsWith("HopelessHydro", StringComparison.Ordinal) || n == "HopelessWaters")) { _hydroThere = true; break; }
                }
#endif
            }
            catch (Exception) { _region = null; _lakeIn = null; _wetAt = null; }
            // Hydro absent: nobody else draws any of it. Hydro 0.18.0 on: it says where its own water is. An older Hydro: its far
            // layer draws its own bodies (it never asks FarAll).
            _lets = !_hydroThere || _region != null;
        }

        /// <summary>2026-10-26: is Hopeless Hydro loaded at all (its assembly in the AppDomain)?</summary>
        internal static bool HydroThere { get { if (TestLets != null) return !TestLets(); Look(); return _hydroThere; } }

        /// <summary>May the GPU water draw every body (Hydro's too)?</summary>
        internal static bool LetsAll { get { if (TestLets != null) return TestLets(); Look(); return _lets && !Broken; } }

        /// <summary>The simulated region on the planet centred at 'centre', or null.</summary>
        internal static HydroRegion Region(Vector3D centre)
        {
            Look();
            var f = _region; if (f == null || Broken) return null;
            double[] v;
            try { v = f(); } catch (Exception ex) { Broken = true; Log.Line("gpu water: Hydro's region bridge broke -- " + ex.Message); return null; }
            if (v == null || v.Length < 15) return null;
            var c = new Vector3D(v[0], v[1], v[2]);
            if ((c - centre).Length() > 10) return null;          // another planet's
            return new HydroRegion { Centre = c, Up = new Vector3D(v[3], v[4], v[5]), E1 = new Vector3D(v[6], v[7], v[8]), E2 = new Vector3D(v[9], v[10], v[11]), R0 = v[12], Side = v[13] * v[14], SeaIn = v.Length > 15 && v[15] > 0.5 };
        }

        internal static bool LakeIn(int lake)
        {
            var f = _lakeIn; if (f == null || Broken) return false;
            try { return f(lake); } catch (Exception ex) { Broken = true; Log.Line("gpu water: Hydro's LakeIn bridge broke -- " + ex.Message); return false; }
        }

        /// <summary>Is Hydro's simulated water in at planet direction d (its column wet)? Callable off the game thread, as Hydro's own
        /// far layer calls it.</summary>
        internal static Func<Vector3D, bool> WetAt()
        {
            var f = _wetAt; if (f == null || Broken) return null;
            return d => { try { return f(d.X, d.Y, d.Z); } catch (Exception) { return false; } };
        }

        /// <summary>2026-10-24: the water at p -- Water's own bodies (WaterBody), else Hydro's simulated water (its SurfaceAt): for the
        /// interaction field's sources and the grids' buoyancy, so both mods' water is pushed and floats things.</summary>
        internal static WaterSample At(Vector3D p)
        {
            var s = WaterBody.At(p);
            if (s.Hit) return s;
#if PACKAGE
            if (Broken) return s;
            try
            {
                // The packaged modules share an assembly; do not allocate a legacy bridge
                // packet for each submerged hull sample.
                var w = HopelessHydro.HydroSession.WaterAt(p);
                return w.Hit && !double.IsNaN(w.Depth) ? FromHydro(w) : s;
            }
            catch (Exception ex) { Broken = true; Log.Line("gpu water: Hydro's surface sample failed -- " + ex.Message); return s; }
#else
            Look();
            var f = _surfaceAt; if (f == null || Broken) return s;
            double[] v;
            try { v = f(p.X, p.Y, p.Z); } catch (Exception ex) { Broken = true; Log.Line("gpu water: Hydro's SurfaceAt bridge broke -- " + ex.Message); return s; }
            if (v == null || v.Length < 8 || double.IsNaN(v[0])) return s;
            var r = new WaterSample { Hit = true, Depth = v[0], Up = new Vector3D(v[1], v[2], v[3]), Centre = new Vector3D(v[5], v[6], v[7]), Lake = "Hydro" };
            r.SurfaceRadius = v[4]; r.Wave = 0; r.Ring = v.Length > 8 && v[8] == 1;   // 2026-11-10 Hydro's water on a ring
            return r;
#endif
        }

#if PACKAGE
        internal static WaterSample FromHydro(HopelessHydro.HydroSession.Sample w) =>
            new WaterSample { Hit = true, Depth = w.Depth, Up = w.Up, Centre = w.Centre, SurfaceRadius = w.SurfaceRadius, Lake = "Hydro", Ring = w.Ring };
#endif

        internal static string Describe()
        {
            Look();
            return !_hydroThere ? "no Hopeless Hydro: the GPU draws every body" : _region != null ? "Hopeless Hydro 0.18.0+: the GPU draws every body, Hydro's simulated square its own" : "an older Hopeless Hydro: its far layer draws its own bodies";
        }
    }

    /// <summary>The rivers GaianProphesy cut into this world (its save's &lt;planet&gt;.rivers), as Hydro takes them (Hydration.Prophesied,
    /// through the same shared ProphesyRivers.ForSave): where the world has them, the river graph is theirs -- their courses, their
    /// water surface in the carved channels -- and the lakes, the sea and the masks stay the manifest's. Until the file is there (a
    /// first load writes it a little after) it is looked for again every 10 s for 10 minutes, as Hydro does.</summary>
    internal static class ProphesyLink
    {
        static Manifest _for, _got; static string _save, _sub; static long _lookedAt; static int _looks;
        internal static string Note = "not asked";
        /// <summary>The render kit's / the checks' stand-in for the save folder (no session there).</summary>
        internal static Func<string> TestSave;

        static string SavePath()
        {
            if (TestSave != null) return TestSave();
            var ses = Sandbox.Game.World.MySession.Static;
            return ses != null ? ses.CurrentPath : null;
        }

        internal static Manifest Rivers(Manifest m, string sub)
        {
            if (m == null) return null;
            string save = SavePath();
            if (!ReferenceEquals(_for, m) || _save != save || _sub != sub) { _for = m; _save = save; _sub = sub; _got = null; _looks = 0; _lookedAt = 0; }
            if (_got != null) return _got;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_looks > 60 || (_looks > 0 && now - _lookedAt < 10 * System.Diagnostics.Stopwatch.Frequency)) return m;
            _lookedAt = now; _looks++;
            int state; string note; var g = ProphesyRivers.ForSave(m, save, sub, out state, out note);
            if (state == 1) { _got = g; Note = "the rivers GaianProphesy cut in this world (" + note; Log.Line("gpu water: " + sub + "'s rivers are " + Note); return g; }
            Note = state == 0 ? "the manifest's (no prophesied rivers in this world's save: " + note + ")" : "the manifest's (the prophesied rivers could not be read: " + note;
            if (_looks == 1 || state == 2) Log.Line("gpu water: " + sub + "'s rivers are " + Note);
            return m;
        }
    }

    internal static class GpuRivers
    {
        internal const int MaxSegments = FarRivers.BudgetDefault / 2;
        internal const int GroundLookupsPerFrame = 300;     // Hydro's FarWater.GroundLookupsPerFrame
        internal const double BankM = 0.2;                  // Hydro's FarWater.BankM

        static Manifest _for; static double _k = double.NaN;
        static FarRivers _a, _b;
        static Task _job;
        static Vector3D _built = new Vector3D(double.NaN, 0, 0);
        static int _frames;
        static readonly Dictionary<long, double> _ground = new Dictionary<long, double>();
        static int _looked;
        internal static long NoChannel; internal static string Describe = "no rivers yet";
        /// <summary>The ground's radius under direction d near radius r (the render kit sets its own; else FarBodies.Ground).</summary>
        internal static Func<Vector3D, double, double> Ground;

        internal static void Forget() { _for = null; _a = _b = null; _job = null; _ground.Clear(); _built = new Vector3D(double.NaN, 0, 0); }

        /// <summary>This frame's segments, for a camera at 'cam' from the planet's centre (game thread).</summary>
        internal static GpuRiver[] Frame(Manifest m, double k, Vector3D cam, HydroRegion region, Func<Vector3D, bool> wet, Func<Vector3D, double, double> ground, bool wait, int rainLvl = 0)
        {
            if (m == null || m.Nodes == null || m.Nodes.Length == 0) return new GpuRiver[0];
            if (!ReferenceEquals(_for, m) || _k != k)
            {
                _for = m; _k = k; _job = null; _ground.Clear(); _built = new Vector3D(double.NaN, 0, 0);
                _a = new FarRivers(m, k) { Budget = 2 * MaxSegments }; _b = new FarRivers(m, k) { Budget = 2 * MaxSegments };
                Log.Line("gpu water: rivers of " + m.Planet + ", " + _a.Segments + " segments" + (m.Prophesied ? " (the courses GaianProphesy cut)" : " (the manifest's graph)"));
            }
            if (_job != null && (_job.IsCompleted || wait))
            {
                if (wait) _job.Wait();
                var j = _job; _job = null;
                if (j.IsFaulted) throw new InvalidOperationException("the river selection failed", j.Exception != null ? j.Exception.GetBaseException() : null);
                var t = _a; _a = _b; _b = t;
                Describe = _a.Describe();
            }
            double above = Math.Max(2.0, cam.Length() - (double.IsNaN(m.SeaRadius) ? m.MinRadius : m.SeaRadius) * k);
            _frames++;
            if (_job == null && (double.IsNaN(_built.X) || (cam - _built).Length() > Math.Max(2.0, 0.004 * above) || _frames >= 120))
            {
                _frames = 0; _built = cam;
                var b = _b; b.Skip = wet;
                Vector3D at = cam;
                _job = Task.Run(() => b.Build(at));
                if (wait) { _job.Wait(); var j = _job; _job = null; if (j.IsFaulted) throw j.Exception.GetBaseException(); var t = _a; _a = _b; _b = t; Describe = _a.Describe(); }
            }
            var r = _a;
            if (r == null || r.Chosen.Count == 0) return new GpuRiver[0];
            // the codes (Hydro's FarWater: the region's phase frame, else the camera's foot snapped)
            float phase = region != null ? W.Look.PhaseCode((Vector3)region.Up) : FarBodies.SnappedPhase(Vector3D.Normalize(cam));
            Vector3 phaseUp = W.Look.PhaseUp(phase);
            float liquid = GpuData.LiquidCode(Liquids.WaterKind, W.MoonLight.Code);
            float varCode = W.Look.VarCode(W.Look.VarSamples(W.Look.LandWind));   // Hydro with its weather off; Water has no weather of its own
            if (rainLvl < 0) rainLvl = 0; else if (rainLvl > 15) rainLvl = 15;
            var list = new List<GpuRiver>(r.Chosen.Count);
            _looked = 0;
            for (int q = 0; q < r.Chosen.Count && list.Count < MaxSegments; q++)
            {
                int sg = r.Chosen[q];
                Vector3D pa = r.From(sg), pb = r.To(sg);
                if (!HasChannel(pa, pb, r.Width(sg), ground)) { NoChannel++; continue; }
                Vector3 up = (Vector3)r.Up(sg);
                Vector3 flow = (Vector3)(Vector3D.Normalize(pb - pa) * r.Speed(sg));
                float depth = (float)Math.Max(0.2, r.Depth(sg));
                Vector3 t1, t2; W.Look.Frame(up, out t1, out t2);
                Vector3 east = Vector3.Cross(Vector3.Up, phaseUp); east = east.LengthSquared() < 1e-6f ? t1 : Vector3.Normalize(east);
                Vector3 sa = (Vector3)r.SideFrom(sg), sb = (Vector3)r.SideTo(sg);
                list.Add(new GpuRiver
                {
                    A = new Vector4((float)pa.X, (float)pa.Y, (float)pa.Z, (float)r.HalfA[q]),
                    B = new Vector4((float)pb.X, (float)pb.Y, (float)pb.Z, (float)r.HalfB[q]),
                    SA = new Vector4(sa, 0), SB = new Vector4(sb, (float)r.Length(sg)),
                    Up = new Vector4(up, phase),
                    Bd0 = new Vector4(varCode, W.Look.NoCrest, W.Look.MaskCode, -(depth + 1)),
                    Bd1 = new Vector4(-1f, W.Look.WithRain(W.Look.FlowCode(flow, up), rainLvl), liquid, W.Look.WindCode(east, phaseUp)),
                });
            }
            return list.ToArray();
        }

        static long Key(Vector3D d) { return ((long)Math.Round((d.X + 1) * 4e5) * 800003L + (long)Math.Round((d.Y + 1) * 4e5)) * 800003L + (long)Math.Round((d.Z + 1) * 4e5); }

        static double GroundAt(Vector3D d, double r, Func<Vector3D, double, double> ground)
        {
            long key = Key(d); double g;
            if (_ground.TryGetValue(key, out g)) return g;
            if (_looked >= GroundLookupsPerFrame) return double.NaN;
            _looked++;
            g = ground(d, r);
            if (_ground.Count > 400000) _ground.Clear();
            _ground[key] = g;
            return g;
        }

        /// <summary>Hydro 0.11.1's HasChannel, number for number: both banks beside the middle stand at the surface or above.</summary>
        internal static bool HasChannel(Vector3D pa, Vector3D pb, double w, Func<Vector3D, double, double> ground)
        {
            if (ground == null) return true;
            Vector3D mid = 0.5 * (pa + pb); double r = mid.Length(); if (r < 1) return false;
            Vector3D up = mid / r, along = pb - pa; along -= up * Vector3D.Dot(along, up);
            if (along.LengthSquared() < 1e-6) return false;
            Vector3D side = Vector3D.Normalize(Vector3D.Cross(up, along));
            double off = 0.5 * w + 2;
            for (int s = -1; s <= 1; s += 2)
            {
                Vector3D d = Vector3D.Normalize(mid + side * (s * off));
                double g = GroundAt(d, r, ground);
                if (double.IsNaN(g) || g < r - BankM) return false;
            }
            return true;
        }
    }
}
