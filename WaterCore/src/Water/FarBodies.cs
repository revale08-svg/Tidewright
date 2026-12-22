// WATER'S BODIES FROM ORBIT DOWN (stage 3 step 3, 2026-10-21). The owner's plan: "FarWater moves into Water". Hopeless
// Water draws the sea and the lakes it owns (the manifest's owners) from orbit down, with the far layer's own cells (the shared
// HopelessWorlds.FarSea quadtree, OceanMask and LakeMask that Hydro's far layer has used since 0.8.0: a cell's chord sag and
// angular size seen from the camera decide its level, nodes behind the horizon are dropped, a budget is kept), so Water draws
// its water on its own -- Hydro or not -- and Hydro's far layer leaves Water's bodies to it ("HopelessWater.Far/1").
//   - near the player Water's own tiles take over: a far cell is not drawn where Water's moving surface holds all of it
//     (SheetLakes.NearIn, the cell's whole reach), as Hydro's far layer did for Water 0.8.0.
//   - each cell flat at its body's level, in its liquid, the depth under it from the planet's own surface (a few hundred
//     lookups a frame, kept); lakes clipped where they would hang over lower ground (LakeClip, Hydro's 0.11.1).
//   - the cover the place's climate keeps (IceLook.Cover), as on Water's near tiles and Hydro's far sea.
//   - the phase frame: the sea tile's when Water has one (its waves' detail continues across the hand-over), else the
//     camera's foot snapped to about 2 km (Hydro's SnappedPhase).
// CHOSEN: budgets (sea 4000, lakes 2000 triangles) below Hydro's: the engine draws 32,768 billboards a frame for everything, and
// Water's near surface may take 18,000.
using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class FarBodies
    {
        internal static bool Off;
        internal static string Fault;
        internal static bool On { get { return !Off && Fault == null && MovingSurface.Active; } }
        internal const int SeaBudget = 4000, LakeBudget = 2000;
        internal const double MoveShare = 0.004; internal const int RebuildFrames = 120;
        internal const float DefaultDepth = 40f; internal const int DepthLookupsPerFrame = 300, GroundLookupsPerFrame = 300;

        static Manifest _m; static object _planet; static double _k = 1, _refR, _seaR = double.NaN;
        static FarSea _sea, _seaB, _lakes, _lakesB; static LakeMask _mask;
        static Vector3D _built = new Vector3D(double.NaN, 0, 0); static int _frames;
        static System.Threading.Tasks.Task _rebuild;
        static readonly Dictionary<long, float> _depth = new Dictionary<long, float>(), _lakeDepth = new Dictionary<long, float>();
        static readonly Dictionary<long, double> _ground = new Dictionary<long, double>();
        static readonly List<Vector3D> _quads = new List<Vector3D>();
        static int _groundLooked, _groundFrame;
        static float _phase; static Vector3 _phaseUp = Vector3.Up;
        internal static int LastTriangles, SeaTriangles, LakeTriangles, IceTriangles, Rebuilds; internal static long LeftToNear, LakesDropped;
        internal static double LastMs; static readonly System.Diagnostics.Stopwatch _sw = new System.Diagnostics.Stopwatch();
        internal static string Note = "not drawn yet";

        internal static string Describe()
        {
            return "far: " + (Off ? "OFF" : Fault != null ? "FAULT " + Fault : Note) + "; " + LastTriangles + " triangles (sea " + SeaTriangles + ", lakes " + LakeTriangles + ", ice " + IceTriangles + "), "
                 + LeftToNear + " cells left to the near surface, " + LastMs.ToString("0.00") + " ms";
        }

        internal static void Forget()
        {
            _m = null; _planet = null; _seaR = double.NaN; _sea = _seaB = _lakes = _lakesB = null; _mask = null; _rebuild = null;
            _depth.Clear(); _lakeDepth.Clear(); _ground.Clear(); _built = new Vector3D(double.NaN, 0, 0); LastTriangles = 0;
        }

        static long Key(Vector3D d) { return ((long)Math.Round((d.X + 1) * 4e5) * 800003L + (long)Math.Round((d.Y + 1) * 4e5)) * 800003L + (long)Math.Round((d.Z + 1) * 4e5); }

        /// <summary>Every frame, from MovingSurface.Draw (the shader path only: the far cells are drawn per pixel).</summary>
        internal static void Draw(Vector3D eye)
        {
            LastTriangles = SeaTriangles = LakeTriangles = IceTriangles = 0;
            if (!On) return;
            _sw.Restart();
            try { DrawInner(eye); }
            catch (Exception ex) { Fault = ex.Message; Log.Line("far bodies FAULT (off; Hydro's far layer draws Water's bodies again): " + ex); Forget(); }
            finally { LastMs = _sw.Elapsed.TotalMilliseconds; }
        }

        static void DrawInner(Vector3D eye)
        {
            var m = SheetLakes.Man; var sub = SheetLakes.DrawsSub; var surf = SheetLakes.Surface;
            if (m == null || sub == null || surf == null) { Note = "no manifest bodies here"; return; }
            var planet = surf.Planet;
            double curSavedRatio;
            bool curSavedSea = OceanConfig.Ratios.TryGetValue(surf.PlanetId, out curSavedRatio) && OceanConfig.Valid(curSavedRatio);
            double curSeaR = curSavedSea && planet != null ? planet.MinimumRadius * curSavedRatio : (double.IsNaN(m.SeaRadius) ? double.NaN : m.SeaRadius * SheetLakes.ManK);
            bool seaRChanged = double.IsNaN(_seaR) != double.IsNaN(curSeaR) || (!double.IsNaN(curSeaR) && Math.Abs(curSeaR - _seaR) > 1.0);
            if (!ReferenceEquals(m, _m) || !ReferenceEquals(planet, _planet) || seaRChanged)
            {
                Forget(); _m = m; _planet = planet; _k = SheetLakes.ManK; _seaR = curSeaR;
                // the saved ocean ratio is the sea. The manifest radius is the disc that sat in the sky.
                bool savedSea = curSavedSea;
                bool sea = (savedSea || m.SeaOwner == 1) && !double.IsNaN(m.SeaRadius);
                double seaR = curSeaR;
                var om = sea ? new OceanMask(m) : null;
                if (sea) { _sea = new FarSea(seaR, om) { Budget = SeaBudget, WarmStart = true }; _seaB = new FarSea(seaR, om) { Budget = SeaBudget, WarmStart = true }; }
                _refR = sea ? seaR : m.MinRadius * _k;
                var owners = m.LakeOwner; double lo = double.MaxValue, hi = double.MinValue; int lakes = 0;
                if (m.LakeIds != null && owners != null)
                    for (int L = 0; L < m.Lakes.Length && L < owners.Length; L++) if (owners[L] == 1 && m.Lakes[L].Area > 0) { lo = Math.Min(lo, m.Lakes[L].Level * _k); hi = Math.Max(hi, m.Lakes[L].Level * _k); lakes++; }
                if (lakes > 0)
                {
                    _mask = WaterLakes(m);
                    var mask = _mask; double kk = _k, rr = _refR, lo2 = lo, hi2 = hi;
                    Func<FarSea> make = () => new FarSea(rr, (a, b, c, d) => mask.Pick(a, b, c, d)) { Budget = LakeBudget, RMin = lo2, RMax = hi2, HorizonExtra = hi2 > rr ? Math.Acos(rr / hi2) : 0, RelaxEps = true, WarmStart = true, TagRadius = tag => mask.Level(tag) * kk };
                    _lakes = make(); _lakesB = make();
                }
                Log.Line("far bodies: " + surf.Name + " -- Water draws " + (sea ? "the sea (" + Liquids.Of(m.SeaKind).Name + ")" + (lakes > 0 ? " and " : "") : "") + (lakes > 0 ? lakes + " lakes" : sea ? "" : "nothing") + " from orbit down; Hydro's far layer leaves them to it");
            }
            Vector3D centre = surf.Centre, cam = eye - centre;
            double above = Math.Max(2.0, cam.Length() - _refR);
            _frames++;
            if (_rebuild != null && _rebuild.IsCompleted)
            {
                var job = _rebuild; _rebuild = null;
                if (job.IsFaulted) throw new InvalidOperationException("the far selection failed", job.Exception != null ? job.Exception.GetBaseException() : null);
                var t = _sea; _sea = _seaB; _seaB = t; t = _lakes; _lakes = _lakesB; _lakesB = t;
                Rebuilds++;
                Note = (_sea != null ? "sea " + _sea.Describe() : "no sea") + "; " + (_lakes != null ? "lakes " + _lakes.Describe() : "no lakes");
            }
            if (_rebuild == null && (double.IsNaN(_built.X) || (cam - _built).Length() > Math.Max(2.0, MoveShare * above) || _frames >= RebuildFrames))
            {
                _frames = 0; _built = cam;
                // the phase frame: the sea tile's own when Water has one (its near waves continue), else the foot snapped
                Site tile = null; foreach (var s in SheetLakes.BodySnap) if (s.Body == -1 && s.Lake != null) { tile = s; break; }
                _phase = tile != null ? Look.PhaseCode((Vector3)tile.Lake.Grid.Up) : SnappedPhase(Vector3D.Normalize(cam));
                _phaseUp = Look.PhaseUp(_phase);
                var sea = _seaB; var lakes = _lakesB;
                if (sea != null && _sea != null) sea.Relaxed = _sea.Relaxed;
                if (lakes != null && _lakes != null) lakes.Relaxed = _lakes.Relaxed;
                Vector3D at = cam;
                _rebuild = System.Threading.Tasks.Task.Run(() => { if (sea != null) sea.Build(at); if (lakes != null) lakes.Build(at); });
            }
            var mp = planet; var snap = SheetLakes.BodySnap; int looked = 0;
            Vector3 var = Look.VarSamples(SheetLakes.BodyWind);
            if (_sea != null)
            {
                byte kind = Emitter.Drawable(m.SeaKind); bool salt = m.SeaSalt != 0;
                for (int i = 0; i < _sea.Cells; i++)
                {
                    Vector3D cd = _sea.Centre(i); double cellM = _sea.CellAngle[i] * _sea.SeaR;
                    if (SheetLakes.NearIn(snap, -1, cd, 0.75 * cellM, eye, centre, MovingSurface.MaxRange)) { LeftToNear++; continue; }
                    float depth = DepthUnder(mp, centre, cd, _sea.SeaR, _depth, ref looked);
                    Vector3D a = centre + _sea.Corners[4 * i] * _sea.SeaR, b = centre + _sea.Corners[4 * i + 1] * _sea.SeaR, c = centre + _sea.Corners[4 * i + 2] * _sea.SeaR, d = centre + _sea.Corners[4 * i + 3] * _sea.SeaR;
                    double hi = Ice(eye, m, m.SeaKind, salt, cd, _sea.SeaR / Math.Max(1e-9, _k), depth, a, b, c, d);
                    if (SeaIce.HidesWater(hi, hi, hi)) continue;   // opaque ice: no water under it
                    Tri(eye, var, a, b, c, (Vector3)cd, depth, cellM, kind); Tri(eye, var, a, c, d, (Vector3)cd, depth, cellM, kind);
                    SeaTriangles += 2;
                }
            }
            if (_lakes != null)
            {
                for (int i = 0; i < _lakes.Cells; i++)
                {
                    int tag = _lakes.CellTag[i]; double r = _mask.Level(tag) * _k; if (double.IsNaN(r)) continue;
                    if (!SheetLakes.BasinLevel(tag - 1, ref r)) continue;           // 2026-10-28: its tile found no closed basin there
                    if (_sea != null && SheetLakes.IsLakeSubmergedUnderSea(r, _sea.SeaR)) continue;
                    Vector3D cd = _lakes.Centre(i); double cellM = _lakes.CellAngle[i] * r;
                    if (SheetLakes.NearIn(snap, tag - 1, cd, 0.75 * cellM, eye, centre, MovingSurface.MaxRange)) { LeftToNear++; continue; }
                    float depth = DepthUnder(mp, centre, cd, r, _lakeDepth, ref looked);
                    byte lk = m.LakeKind != null && tag - 1 < m.LakeKind.Length ? m.LakeKind[tag - 1] : Liquids.WaterKind;
                    byte kind = Emitter.Drawable(lk);
                    Vector3 lv = Look.VarSamples(SheetLakes.BodyWind);
                    _quads.Clear(); double rr = r;
                    LakesDropped += LakeClip.Emit(_lakes.Corners[4 * i], _lakes.Corners[4 * i + 1], _lakes.Corners[4 * i + 2], _lakes.Corners[4 * i + 3], r, tag, dd => GroundAt(mp, centre, dd, rr), dd => _mask.OwnAt(dd), _quads);
                    for (int q = 0; q + 3 < _quads.Count; q += 4)
                    {
                        Vector3D a = centre + _quads[q] * r, b = centre + _quads[q + 1] * r, c = centre + _quads[q + 2] * r, d = centre + _quads[q + 3] * r;
                        double partM = _quads.Count > 4 ? cellM * 0.5 : cellM;
                        double hl = Ice(eye, m, lk, false, cd, r / Math.Max(1e-9, _k), depth, a, b, c, d);
                        if (SeaIce.HidesWater(hl, hl, hl)) continue;
                        Tri(eye, lv, a, b, c, (Vector3)cd, depth, partM, kind); Tri(eye, lv, a, c, d, (Vector3)cd, depth, partM, kind);
                        LakeTriangles += 2;
                    }
                }
            }
            LastTriangles = SeaTriangles + LakeTriangles + IceTriangles;
        }

        /// <summary>Game-free: the lake mask Water's far layer chooses from -- the lakes the manifest gives Water (none of Hydro's).</summary>
        internal static LakeMask WaterLakes(Manifest m)
        {
            var owners = m.LakeOwner;
            return new LakeMask(m, L => owners != null && L < owners.Length && owners[L] == 1 && m.Lakes[L].Area > 0);
        }

        /// <summary>The cover a far cell's climate keeps (the manifest's mean at the water's height there).</summary>
        /// <summary>The ice a far cell carries (drawn; its thickness returned, 0 none).</summary>
        static double Ice(Vector3D eye, Manifest m, byte kind, bool salt, Vector3D dir, double levelM, float depth, Vector3D a, Vector3D b, Vector3D c, Vector3D d)
        {
            if (SeaIce.Off || m.ClimMean == null) return 0;
            double mean, day; if (!m.ClimateAt(dir, levelM - m.R, out mean, out day)) return 0;
            double h = double.NaN;
            double rot = 0;
            if (!double.IsNaN(SeaIce.Today)) { var cs = IceSeason.Cover(kind, salt, mean, IceSeason.Lat(dir.Y), SeaIce.Today, depth); h = cs.H; rot = cs.Stage == IceSeason.Spring ? cs.Rot : 0; }   // 2026-10-29 our own seasons (the tiles' rule)
            if (double.IsNaN(h)) h = IceLook.Cover(kind, salt, mean, depth);
            if (h < IceModel.MinShow) return 0;
            var up = (Vector3)dir; double rho = salt ? 1025 : Liquids.Of(kind).Density;
            var mat = Emitter.Material(Liquids.WaterKind);
            IceLook.Tri(eye, a, b, c, up, up, up, h, h, h, 0, rot, mat, rho); IceLook.Tri(eye, a, c, d, up, up, up, h, h, h, 0, rot, mat, rho);
            IceTriangles += 2;
            return h;
        }

        /// <summary>The ground's radius under a direction near radius r: the planet's own surface (the render kit sets its own).</summary>
        internal static Func<Vector3D, double, double> TestGround;
        internal static double Ground(MyPlanet planet, Vector3D centre, Vector3D d, double r)
        {
            if (TestGround != null) return TestGround(d, r);
            return (planet.GetClosestSurfacePointGlobal(centre + d * r) - centre).Length();
        }

        static float DepthUnder(MyPlanet planet, Vector3D centre, Vector3D cd, double r, Dictionary<long, float> cache, ref int looked)
        {
            float depth; long key = Key(cd);
            if (cache.TryGetValue(key, out depth)) return depth;
            if (looked >= DepthLookupsPerFrame) return DefaultDepth;
            looked++;
            double g = Ground(planet, centre, cd, r);
            depth = (float)Math.Max(0.5, r - g);
            if (cache.Count > 400000) cache.Clear();
            cache[key] = depth;
            return depth;
        }

        static double GroundAt(MyPlanet planet, Vector3D centre, Vector3D d, double r)
        {
            long key = Key(d); double g;
            if (_ground.TryGetValue(key, out g)) return g;
            int frame = TestGround != null ? _frames : MyAPIGateway.Session != null ? MyAPIGateway.Session.GameplayFrameCounter : 0;
            if (frame != _groundFrame) { _groundFrame = frame; _groundLooked = 0; }
            if (_groundLooked >= GroundLookupsPerFrame) return double.NaN;
            _groundLooked++;
            g = Ground(planet, centre, d, r);
            if (_ground.Count > 400000) _ground.Clear();
            _ground[key] = g;
            return g;
        }

        /// <summary>The phase code of a direction snapped to 1/64 of an octahedral face (about 2 km on a 60 km planet): Hydro's.</summary>
        internal static float SnappedPhase(Vector3D d)
        {
            Vector3 n = Look.PhaseUp(Look.PhaseCode((Vector3)d));
            int v = (int)Look.PhaseCode(n), a = v % 4096, b = v / 4096;
            a = (a / 64) * 64 + 32; b = (b / 64) * 64 + 32;
            return Look.PhaseCode(Look.PhaseUp(a + b * 4096f));
        }

        /// <summary>One far triangle, flat, in encoding 2 (Hydro's far Tri): no slopes, the cell in metres, the far-sea depth.</summary>
        static void Tri(Vector3D eye, Vector3 var, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 up, float depth, double cellM, byte kind)
        {
            Vector3D mid = (pa + pb + pc) / 3.0;
            Vector3 t1, t2; Look.Frame(up, out t1, out t2);
            Vector3 east = Vector3.Cross(Vector3.Up, _phaseUp); if (east.LengthSquared() < 1e-6f) east = t1; else east = Vector3.Normalize(east);
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.UV0 = Vector2.Zero; bb.UV1 = Vector2.Zero; bb.UV2 = Vector2.Zero;
            bb.Normal0 = Look.CellCode(up, cellM);
            bb.Color = new Vector4(Look.VarCode(var), Look.NoCrest, Look.MaskCode, -(depth + 1));
            bb.AlphaCutout = Look.WindCode(east, _phaseUp);
            bb.BlendType = MyBillboard.BlendTypeEnum.Standard;
            bb.Position0 = pa; bb.Position1 = pb; bb.Position2 = pc; bb.Position3 = pa;
            bb.DistanceSquared = (float)Vector3D.DistanceSquared(eye, mid);
            bb.Material = Emitter.Material(kind);
            bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1;
            bb.Reflectivity = Look.WithRain(Look.FlowCode(Vector3.Zero, up), 0);
            bb.SoftParticleDistanceScale = _phase;
            bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
            MyRenderProxy.AddBillboard(bb);
        }
    }
}
