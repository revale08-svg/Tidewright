// 0.8.0: THE SEA FROM ORBIT. Owner, 2026-10-18: "the water could technicaly spawn when im orbiting the planet at a
// much lower resolution to allow screenshots from space and then increase in detail as i approach the area.
// resolution scaling at distance should allow for the surface to render and still be visible and then we increase
// to max detail in steps as the player comes closer".
//
// A planet-wide sea layer, game-free here (checked offline in test/FarCheck.cs), drawn by HydroSession:
//   - a quadtree on each of the six cube faces (the face convention Gaian is built in); only LEAVES draw, each a
//     G x G grid of flat cells at the sea radius. That is the chunked LOD Jakaria's mod uses (technique only, read
//     2026-10-03) and every terrain engine since Ulrich's chunked LOD (2002).
//   - a node splits while its cells would be too coarse SEEN FROM THE CAMERA: the chord sag of a cell over its
//     distance above Eps (about a pixel), or a cell's angular size above Detail. Each level down is one of the
//     "steps" -- from kilometre cells in orbit to MaxLevel's ~45 m cells under the player.
//   - only what can be seen is built: nodes wholly behind the horizon are dropped, and only cells the manifest's
//     ocean mask (dilated by one cell, so a coast is never short) calls ocean are drawn; terrain above the sea hides
//     the rest of the water through the depth buffer, which is what makes the coastline.
//   - a hard budget: if the cells exceed it, Detail is relaxed and the selection is made again. The engine draws at
//     most 32,768 billboards a frame for the whole game and drops the rest without a word (measured 2026-10-03).
//   - near the player the simulated water takes over: cells for which Skip(dir) is true are not drawn.
using System;
using System.Collections.Generic;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    using Sandbox.Game.Entities;
    using Sandbox.ModAPI;
    using VRage.Game;
    using VRage.Utils;
    using VRageRender;

    /// <summary>The game side of the far sea: one per planet that ships its water, drawn every frame from cells chosen
    /// again only when the camera has moved (Jakaria rebuilds on movement, not per frame).</summary>
    internal static class FarWaterLayer
    {
        internal static bool Off;
        internal static int LastTriangles, PeakTriangles, PeakLogs;
        internal static double LastMs, PeakMs;
        static readonly System.Diagnostics.Stopwatch _sw = new System.Diagnostics.Stopwatch();
        internal static string LastDescribe = "no planet here ships its water";
        /// <summary>CHOSEN: the cells are chosen again when the camera has moved this share of its height over the sea
        /// (and at least 2 m), or every RebuildFrames frames (the simulated water may have come in).</summary>
        internal const double MoveShare = 0.004;
        internal const int RebuildFrames = 120;
        /// <summary>CHOSEN: depth the shader is told before the ground under a cell is known (open water).</summary>
        internal const float DefaultDepth = 40f;
        /// <summary>CHOSEN: cells whose depth is looked up per frame (the planet's surface query, no voxels).</summary>
        internal const int DepthLookupsPerFrame = 400;

        static long _planetId; static Manifest _m; static FarSea _sea; static double _k = 1;
        static Vector3D _built = new Vector3D(double.NaN, 0, 0); static int _frames; static bool _refusedNoted;
        static readonly Dictionary<long, float> _depth = new Dictionary<long, float>();
        static byte _kind;                                  // 2026-10-21: the liquid of the cells being drawn
        static bool _methane { get { return _kind == Liquids.MethaneKind; } }
        /// <summary>2026-10-21: far water whose place is frozen on average (its climate's mean below its freezing point) shows
        /// the cover that climate keeps (IceModel.Initial); the live freezing is the near region's (IceDriver).</summary>
        static void FarIce(Vector3D eye, bool gpu, Vector3D dir, double surfRadius, float depth, bool sea, Vector3D a, Vector3D b, Vector3D c, Vector3D d)
        {
            if (!gpu || _methane || _m == null || _m.ClimMean == null || IceDriver.Off) return;
            double mean, day;
            if (!_m.ClimateAt(dir, surfRadius - _m.R, out mean, out day)) return;
            double tf = sea && _m.SeaSalt != 0 ? IceModel.SeaFreeze : IceModel.FreshFreeze;
            // 2026-10-29 our own seasons (IceSeason: the climate's mean, the latitude, today), not Volumetrics' (owner); no date: the climate's cover
            double h = double.NaN, today = IceDriver.Today;
            if (!double.IsNaN(today)) h = IceSeason.At(mean, Math.Asin(Math.Max(-1, Math.Min(1, dir.Y))), today, tf, Math.Max(0.1, depth)).H;
            if (double.IsNaN(h)) h = IceModel.Initial(mean, tf, Math.Max(0.1, depth));
            if (h < IceModel.MinShow) return;
            var up = (Vector3)dir;
            IceDriver.Tri(eye, a, b, c, up, up, up, h, h, h, Emitter.Material(Liquids.WaterKind));
            IceDriver.Tri(eye, a, c, d, up, up, up, h, h, h, Emitter.Material(Liquids.WaterKind));
        }
        static readonly MyStringId Plain = MyStringId.GetOrCompute("Square");

        internal static void Forget() { _clipPlanet = null; _lakeCacheFor = null; _ground.Clear(); _rebuild = null; _placementProbed = false; _planetId = 0; _m = null; _sea = _seaB = null; _lakes = _lakesB = null; _lakeMask = null; _lakeMaskHydro = null; _rivers = _riversB = null; _lakeDepth.Clear(); LakeTriangles = RiverTriangles = 0; _depth.Clear(); _built = new Vector3D(double.NaN, 0, 0); LastTriangles = 0; _refusedNoted = false; }

        static long Key(Vector3D d) { return ((long)Math.Round((d.X + 1) * 4e5) * 800003L + (long)Math.Round((d.Y + 1) * 4e5)) * 800003L + (long)Math.Round((d.Z + 1) * 4e5); }

        /// <summary>PUL-126: conservative submerged far-water cull horizon (m), matching UnderwaterEnvironment.hlsl's
        /// 210-260 m total extinction bound so nearby cells (&lt; 260 m) still draw when near simulated water is absent.</summary>
        internal const double SubmergedCullDistanceM = 260.0;

        /// <summary>PUL-126: returns true only when every point of a cell/segment of radius cellRadiusM centered at
        /// cellPos lies beyond SubmergedCullDistanceM from eye (NaN-safe: returns false on NaN).</summary>
        internal static bool BeyondSubmergedHorizon(Vector3D eye, Vector3D cellPos, double cellRadiusM)
        {
            if (double.IsNaN(cellRadiusM) || double.IsInfinity(cellRadiusM)) return false;
            double r = cellRadiusM > 0.0 ? cellRadiusM : 0.0;
            double limit = SubmergedCullDistanceM + r;
            return Vector3D.DistanceSquared(eye, cellPos) >= limit * limit;
        }

        /// <summary>PUL-126: determines whether far water beyond SubmergedCullDistanceM should be culled because
        /// the camera is genuinely deeply submerged in opaque water. Pure testable helper.
        /// Returns true only when ALL conditions met: genuinely submerged with active underwater fog (not dry canyon /
        /// dry cave / dry inland lake), deep enough that Snell's window is well past (depth >= 2.5 m), not in a DryRoom
        /// with above-water windows, and underwater extinction makes far water invisible beyond 200+ m.</summary>
        internal static bool ShouldCullSubmerged(bool isSubmerged, double depthMeters, bool inDryRoom, double kd)
        {
            if (!isSubmerged) return false;       // dry canyon below sea radius, dry cave, dry inland lake
            if (!(depthMeters >= 2.5)) return false;  // NaN-safe; shallow Snell's window must still see far water
            if (inDryRoom) return false;           // DryRoom upper windows can look above water
            if (double.IsNaN(kd) || double.IsInfinity(kd) || kd <= 0.0) return false;
            // At typical kd (0.02-0.1), far water (260+ m) is completely invisible.
            // Guard for exotic ultra-clear water where kd < 0.02.
            double opacity200 = 1.0 - Math.Exp(-kd * 200.0);
            return opacity200 > 0.98;
        }
        static bool _farCulled;

        internal static void Draw(Vector3D eye, bool gpu)
        {
            _sw.Restart();
            try { DrawInner(eye, gpu); }
            finally { LastMs = _sw.Elapsed.TotalMilliseconds; if (LastMs > PeakMs) PeakMs = LastMs; }
        }

        static void DrawInner(Vector3D eye, bool gpu)
        {
            LastTriangles = 0; LakeTriangles = 0; RiverTriangles = 0;
            if (Off) return;
            var planet = MyGamePruningStructure.GetClosestPlanet(eye);
            if (planet == null) { LastDescribe = "no planet"; return; }
            var m = HydrationDriver.For(planet);
            if (m == null) { LastDescribe = "this planet ships no water"; return; }
            Vector3D centre = planet.PositionComp.GetPosition();
            if (planet.EntityId != _planetId || !ReferenceEquals(m, _m))
            {
                _planetId = planet.EntityId; _m = m; _depth.Clear(); _lakeDepth.Clear(); _ground.Clear(); _lakeCacheFor = null;
                _k = m.MinRadius > 0 && planet.MinimumRadius > 0 ? planet.MinimumRadius / m.MinRadius : 1.0;
                _rebuild = null;
                if (double.IsNaN(m.SeaRadius)) { _sea = _seaB = null; }
                else { var om = new OceanMask(m); _sea = new FarSea(m.SeaRadius * _k, om) { WarmStart = true }; _seaB = new FarSea(m.SeaRadius * _k, om) { WarmStart = true }; }
                _refR = _sea != null ? _sea.SeaR : m.MinRadius * _k;
                _built = new Vector3D(double.NaN, 0, 0);
                if (_sea != null) Log.Line("far sea: " + m.Planet + ", sea radius " + _sea.SeaR.ToString("0.0") + " m -- the ocean is drawn from orbit down, finer in steps as the camera comes near");
                // 0.9.2: the lakes (manifest v2) and the rivers
                _lakeMask = null; _lakes = _lakesB = null; _rivers = _riversB = null;
                if (m.LakeIds != null)
                {
                    _lakeMask = new LakeMask(m);
                    // stage 3 step 3: Hydro's lakes alone, for when Hopeless Water draws its own from orbit down (Partner.Far)
                    var owners = m.LakeOwner; _lakeMaskHydro = owners != null ? new LakeMask(m, L => L >= owners.Length || owners[L] != 1) : null;
                    double lo = double.MaxValue, hi = double.MinValue;
                    for (int L = 0; L < m.Lakes.Length; L++) if (m.Lakes[L].Area > 0) { lo = Math.Min(lo, m.Lakes[L].Level * _k); hi = Math.Max(hi, m.Lakes[L].Level * _k); }
                    if (hi >= lo)
                    {
                        var mask = _lakeMask; var maskH = _lakeMaskHydro;
                        double kk = _k, rr = _refR, lo2 = lo, hi2 = hi;
                        Func<FarSea> make = () => new FarSea(rr, (a, b, c, d) => (_hydroLakesOnly && maskH != null ? maskH : mask).Pick(a, b, c, d)) { Budget = LakeBudget, RMin = lo2, RMax = hi2, HorizonExtra = hi2 > rr ? Math.Acos(rr / hi2) : 0, RelaxEps = true, WarmStart = true, TagRadius = tag => mask.Level(tag) * kk };
                        _lakes = make(); _lakesB = make();
                        Log.Line("far lakes: " + m.Planet + ", " + _lakeMask.Named + " lake cells on the manifest's mask, levels " + (lo - _refR).ToString("0") + " to " + (hi - _refR).ToString("0") + " m against the " + (_sea != null ? "sea" : "lowest ground") + " -- each drawn at its own level from orbit down");
                    }
                }
                else Log.Line("far lakes: " + m.Planet + "'s manifest is version " + m.Version + " (no lake outlines; version 2 has them) -- lakes are drawn only in the simulated region");
                if (m.Nodes.Length > 0)
                {
                    _rivers = new FarRivers(m, _k) { Budget = RiverBudget }; _riversB = new FarRivers(m, _k) { Budget = RiverBudget };
                    Log.Line("far rivers: " + m.Planet + ", " + _rivers.Segments + " river segments, drawn as ribbons at their own width (one pixel at least) where they can be seen");
                }
            }
            if (!_placementProbed) { _placementProbed = true; try { PlacementProbe(planet, centre, m); } catch (Exception ex) { Log.Line("far water placement probe threw: " + ex.Message); } }
            bool seaRefused = _sea != null && HydrationDriver.OceanRefusedFor(m);
            if (seaRefused && !_refusedNoted) { _refusedNoted = true; Log.Line("far sea: not drawn -- the placement check refused this planet's ocean (the manifest does not describe its ground)"); }
            Vector3D cam = eye - centre;
            // stage 3 step 3: Hopeless Water draws its own bodies from orbit down (Water 0.9.0 and later): none of them here
            string farSub = planet.Generator != null ? planet.Generator.Id.SubtypeName : null;
            _waterFar = m.LakeOwner != null && farSub != null && Partner.Far(farSub);   // Hydro's lakes alone are chosen then
            _waterAll = farSub != null && Partner.FarAll(farSub);   // 0.18.0: Water's GPU water draws all of it: none here
            double above = Math.Max(2.0, cam.Length() - _refR);
            // PUL-126: determine whether far water beyond SubmergedCullDistanceM should be culled (camera genuinely submerged
            // in opaque water with active underwater fog). Uses lock-protected, exact-64-bit-planet-, camera-position-,
            // and staleness-checked UnderwaterState with real DryRoom flag and least-attenuated channel extinction.
            {
                double usDepth, minSigma;
                bool inRoom, activeFog;
                if (UnderwaterState.TryReadLocalSubmerged(planet.EntityId, eye, out usDepth, out inRoom, out minSigma, out activeFog))
                    _farCulled = ShouldCullSubmerged(activeFog && usDepth > 0.1, usDepth, inRoom, minSigma);
                else
                    _farCulled = false;
            }
            _frames++;
            // 0.9.2: the cells are chosen OFF the game thread, into a second set, and swapped in when ready (the
            // biggest lake took 17 ms a rebuild warm, every 2 m moved; the near water's step already runs this way).
            if (_rebuild != null && _rebuild.IsCompleted)
            {
                var job = _rebuild; _rebuild = null;
                if (job.IsFaulted) throw new InvalidOperationException("the far water's selection failed", job.Exception != null ? job.Exception.GetBaseException() : null);
                var prevLakes = _lakes;
                Swap(ref _sea, ref _seaB); Swap(ref _lakes, ref _lakesB); Swap(ref _rivers, ref _riversB);
                // PUL-126: preserve _lakeQuadBuf / _lakeCellDone when a stationary timer rebuild chose identical lake cells.
                if (ReferenceEquals(_lakeCacheFor, prevLakes) && SameCells(prevLakes, _lakes))
                    _lakeCacheFor = _lakes;
                else
                    _lakeCacheFor = null;
                if (_sea != null) LastDescribe = seaRefused ? "refused by the placement check" : _sea.Describe(); else LastDescribe = "this planet ships no sea";
                if (_lakes != null) LakeDescribe = _lakes.Describe() + "; " + LakesDropped + " cell parts left out where the water would hang over lower ground (0.11.1)";
                if (_rivers != null) RiverDescribe = _rivers.Describe() + "; " + RiversNoChannel + " segment draws left out where the ground has no channel (0.11.1), " + RiversInRegion + " inside Hydro's region (its streams draw there)";
                LastSelectMs = _selectMs; if (_selectMs > PeakSelectMs) PeakSelectMs = _selectMs;
                Rebuilds++;
            }
            // PUL-126: when deeply submerged, skip timer-only rebuilds while stationary and only rebuild after >= 50 m displacement.
            double rebuildMove = _farCulled ? 50.0 : Math.Max(2.0, MoveShare * above);
            bool needRebuild = double.IsNaN(_built.X) || (cam - _built).Length() > rebuildMove || (!_farCulled && _frames >= RebuildFrames);
            if (_rebuild == null && needRebuild)
            {
                _frames = 0; _built = cam;
                var S = HydrationDriver.SeaIn;
                var R = HydroSession.Region;
                bool here = R != null && ReferenceEquals(R.Planet, planet);
                // 0.9.0: one phase frame for every far cell (Revale's shared frame): the simulated region's own when
                // there is one, so the far sea's waves continue the near water's across the hand-over; else the
                // camera's foot snapped to about 2 km, so the frame moves in rare, far-off steps.
                _phase = here ? Look.PhaseCode((Vector3)R.Up) : SnappedPhase(Vector3D.Normalize(cam));
                _phaseUp = Look.PhaseUp(_phase);
                _hydroLakesOnly = _waterFar;                     // read by the selection below, off this thread
                var sea = _sea != null && !seaRefused && !WaterTakesFar(_m, farSub, -1) ? _seaB : null;
                if (sea != null)
                {
                    sea.Relaxed = _sea.Relaxed;                   // the warm start carries over between the two sets
                    if (S != null && ReferenceEquals(S.Planet, planet)) sea.Skip = d => Inside(S, d);
                    else sea.Skip = null;
                }
                var H = HydrationDriver.HydratedRegion;
                bool hydHere = H != null && ReferenceEquals(H.Planet, planet);
                var lakes = _lakesB;
                if (lakes != null)
                {
                    lakes.Relaxed = _lakes.Relaxed;
                    if (hydHere) { var inLakes = HydrationDriver.LakesInSnapshot(); lakes.SkipTag = (d, tag) => inLakes(tag - 1) && Inside(H, d); }
                    else lakes.SkipTag = null;
                }
                var rivers = _riversB;
                if (rivers != null)
                {
                    // a river steps aside where the simulated water has reached it (its own column wet), not merely
                    // where the region is: before its water has come down the channel the ribbon still shows it
                    if (here) rivers.Skip = d => WetIn(R, d);
                    else rivers.Skip = null;
                }
                Vector3D at = cam;
                _rebuild = System.Threading.Tasks.Task.Run(() =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    if (sea != null) sea.Build(at);
                    if (lakes != null)
                    {
                        // the lakes and the sea share a pool: over a big lake the sea is mostly round the horizon
                        lakes.Budget = Math.Max(LakeBudget, WaterPool - (sea != null ? sea.Triangles : 0));
                        lakes.Build(at);
                    }
                    if (rivers != null) rivers.Build(at);
                    _selectMs = sw.Elapsed.TotalMilliseconds;
                });
            }
            Vector3 var = Look.VarSamples(HydroWeather.Off ? Look.LandWind : HydroWeather.U10);   // 0.9.2: the weather's wind
            int looked = 0;
            if (_sea != null && !seaRefused && !_waterAll)
            {
                // Depths: the planet's own ground under the cells, a few hundred a frame, kept.
                int n = WaterTakesFar(_m, farSub, -1) ? 0 : _sea.Cells;   // stage 3 step 3: Water's sea, all of it Water's
                _kind = _m != null ? _m.SeaKind : Liquids.WaterKind;                   // 2026-10-21: the sea's liquid
                // 2026-10-21: the sea is Hopeless Water's to draw when Water is there and says so (the manifest's owner)
                // stage 3: only where Water's tile is and its moving surface reaches (Partner.Near, the cell's whole reach): elsewhere
                // the far sea is still drawn here, Water's or not, so the sea does not end where Water's surface does
                string sub = planet.Generator != null ? planet.Generator.Id.SubtypeName : null;
                bool seaToWater = _m != null && _m.LakeOwner != null && _m.SeaOwner == 1 && sub != null && Partner.Draws(sub);
                for (int i = 0; i < n; i++)
                {
                    Vector3D cd = _sea.Centre(i);
                    double cellM = _sea.CellAngle[i] * _sea.SeaR;
                    if (_farCulled && BeyondSubmergedHorizon(eye, centre + cd * _sea.SeaR, 0.75 * cellM)) continue;
                    if (seaToWater && LeftToWater(_m, sub, -1, cd, 0.75 * cellM)) { LeftToWaterCells++; continue; }
                    float depth = DepthUnder(planet, centre, cd, _sea.SeaR, _depth, ref looked);
                    Vector3D a = centre + _sea.Corners[4 * i] * _sea.SeaR, b = centre + _sea.Corners[4 * i + 1] * _sea.SeaR,
                             c = centre + _sea.Corners[4 * i + 2] * _sea.SeaR, d = centre + _sea.Corners[4 * i + 3] * _sea.SeaR;
                    Tri(eye, gpu, var, a, b, c, (Vector3)cd, depth, cellM, Vector3.Zero);
                    Tri(eye, gpu, var, a, c, d, (Vector3)cd, depth, cellM, Vector3.Zero);
                    LastTriangles += 2;
                    FarIce(eye, gpu, cd, _sea.SeaR / Math.Max(1e-9, _k), depth, true, a, b, c, d);
                }
            }
            if (_lakes != null && !_waterAll)
            {
                int n = _lakes.Cells;
                bool lakeCacheReady = false;
                for (int i = 0; i < n; i++)
                {
                    // Water already draws this lake from orbit. Ask before the ground lookup: that lookup, done for
                    // every cell, was the game-thread cost once the handshake was set and this loop still ran.
                    int tagI = _lakes.CellTag[i];
                    if (WaterTakesFar(_m, farSub, tagI - 1)) { LeftToWaterCells++; continue; }
                    double r = _lakeMask.Level(tagI) * _k;
                    if (double.IsNaN(r)) continue;
                    Vector3D cd = _lakes.Centre(i);
                    double cellM = _lakes.CellAngle[i] * r;
                    if (_farCulled && BeyondSubmergedHorizon(eye, centre + cd * r, 0.75 * cellM)) continue;
                    if (!lakeCacheReady)
                    {
                        if (!ReferenceEquals(_lakeCacheFor, _lakes) || _lakeCellDone == null || _lakeCellDone.Length < n) ResetLakeQuads(_lakes, n);
                        lakeCacheReady = true;
                    }
                    float depth = DepthUnder(planet, centre, cd, r, _lakeDepth, ref looked);
                    // 0.10.1: a lake's surface wind from its own fetch (the square root of its area) and depth
                    Vector3 lv = var;
                    if (!HydroWeather.Off && _m != null && _m.Lakes != null) { if (tagI >= 1 && tagI <= _m.Lakes.Length) lv = HydroSession.SurfaceVar(WeatherModel.EquivalentWind(HydroWeather.U10, Math.Sqrt(Math.Max(0, _m.Lakes[tagI - 1].Area)) * _k, depth, 9.81)); }
                    _kind = _m != null && _m.LakeKind != null && tagI >= 1 && tagI <= _m.LakeKind.Length ? _m.LakeKind[tagI - 1] : Liquids.WaterKind;
                    if (planet.Generator != null && LeftToWater(_m, planet.Generator.Id.SubtypeName, tagI - 1, cd, 0.75 * cellM)) { LeftToWaterCells++; continue; }   // stage 3: where Water draws its lake
                    // 0.11.1: only the parts of the cell whose water the ground holds (LakeClip). Once a cell has been judged with every
                    // ground lookup answered, its parts are kept for as long as this set of cells stands: no clip, ground or outline call.
                    List<Vector3D> src; int qs, qn;
                    if (_lakeCellDone[i]) { src = _lakeQuadBuf; qs = _lakeQuadOff[i]; qn = _lakeQuadLen[i]; }
                    else
                    {
                        _quads.Clear();
                        _clipPlanet = planet; _clipCentre = centre; _clipR = r; _clipCapHit = false;
                        int dropped = LakeClip.Emit(_lakes.Corners[4 * i], _lakes.Corners[4 * i + 1], _lakes.Corners[4 * i + 2], _lakes.Corners[4 * i + 3], r, tagI,
                            _clipGroundFn, _clipOwnFn, _quads);
                        src = _quads; qs = 0; qn = _quads.Count;
                        if (!_clipCapHit)
                        {
                            LakesDropped += dropped;
                            _lakeQuadOff[i] = _lakeQuadBuf.Count; _lakeQuadLen[i] = qn; _lakeQuadBuf.AddRange(_quads); _lakeCellDone[i] = true;
                            src = _lakeQuadBuf; qs = _lakeQuadOff[i];
                        }
                    }
                    for (int q = qs; q + 3 < qs + qn; q += 4)
                    {
                        Vector3D a = centre + src[q] * r, b = centre + src[q + 1] * r, c = centre + src[q + 2] * r, d = centre + src[q + 3] * r;
                        double partM = qn > 4 ? cellM * 0.5 : cellM;
                        Tri(eye, gpu, lv, a, b, c, (Vector3)cd, depth, partM, Vector3.Zero);
                        Tri(eye, gpu, lv, a, c, d, (Vector3)cd, depth, partM, Vector3.Zero);
                        LakeTriangles += 2;
                        if (!_methane) FarIce(eye, gpu, cd, r / Math.Max(1e-9, _k), depth, false, a, b, c, d);
                    }
                }
                _clipPlanet = null;
            }
            _kind = Liquids.WaterKind;
            if (_rivers != null && (!_waterAll || HydrationPlan.RiversOnly))
            {
                for (int q = 0; q < _rivers.Chosen.Count; q++)
                {
                    int sg = _rivers.Chosen[q];
                    Vector3D pa = _rivers.From(sg), pb = _rivers.To(sg);
                    double cellM = _rivers.Length(sg);
                    if (_farCulled && BeyondSubmergedHorizon(eye, centre + 0.5 * (pa + pb), 0.5 * cellM + Math.Max(_rivers.HalfA[q], _rivers.HalfB[q]))) continue;
                    // 0.11.1: a river is drawn only where the ground has a channel for it -- both banks beside its
                    // middle stand at its surface or above. The owner's video: dark lines drawn across open snow
                    // where nothing has carved a channel yet (GaianProphesy's river section will).
                    // 2026-11-11 (the Overlord's video: a straight sheet of water up a hillside beside the real stream): inside Hydro's own region
                    // its simulated rivers and streams are the water (Stream1D follows the channel's real, meandering line); the far ribbon is a
                    // straight line between the plan's nodes and stood beside them. It is drawn only where Hydro's region does not reach.
                    if (InRegion(centre, pa) || InRegion(centre, pb) || InRegion(centre, 0.5 * (pa + pb))) { RiversInRegion++; continue; }
                    if (!HasChannel(planet, centre, pa, pb, _rivers.Width(sg))) { RiversNoChannel++; continue; }
                    Vector3D sa = _rivers.SideFrom(sg) * _rivers.HalfA[q], sb = _rivers.SideTo(sg) * _rivers.HalfB[q];
                    Vector3D a0 = centre + pa - sa, a1 = centre + pa + sa, b0 = centre + pb - sb, b1 = centre + pb + sb;
                    Vector3 up = (Vector3)_rivers.Up(sg);
                    Vector3 flow = (Vector3)(Vector3D.Normalize(pb - pa) * _rivers.Speed(sg));
                    float depth = (float)Math.Max(0.2, _rivers.Depth(sg));
                    // 0.10.1: a river's surface wind: fetch its width, its own depth
                    Vector3 rv = HydroWeather.Off ? var : HydroSession.SurfaceVar(WeatherModel.EquivalentWind(HydroWeather.U10, Math.Max(1.0, _rivers.HalfA[q] + _rivers.HalfB[q]), depth, 9.81));
                    Tri(eye, gpu, rv, a0, a1, b1, up, depth, cellM, flow);
                    Tri(eye, gpu, rv, a0, b1, b0, up, depth, cellM, flow);
                    RiverTriangles += 2;
                }
            }
            LastTriangles += LakeTriangles + RiverTriangles;
            if (LastTriangles > PeakTriangles)
            {
                PeakTriangles = LastTriangles;
                if (PeakLogs < 8) { PeakLogs++; Log.Line("far water: peak " + PeakTriangles + " triangles/frame (sea " + (PeakTriangles - LakeTriangles - RiverTriangles) + ", lakes " + LakeTriangles + ", rivers " + RiverTriangles + "), " + _sw.Elapsed.TotalMilliseconds.ToString("0.00") + " ms to choose and send them (near water " + HydroSession.LastTriangles + " + ripples " + HydroSession.LastPatchTriangles + "; the engine draws at most 32768 billboards a frame for everything) -- sea: " + LastDescribe + "; lakes: " + LakeDescribe + "; rivers: " + RiverDescribe); }
            }
        }

        /// <summary>0.9.2: triangles the far lakes and rivers may submit a frame (CHOSEN; of Hydro's 26,000).</summary>
        internal const int LakeBudget = 3000, RiverBudget = FarRivers.BudgetDefault;
        /// <summary>CHOSEN (0.9.2): the sea and the lakes together; the lakes take what the sea leaves, at least LakeBudget.</summary>
        internal const int WaterPool = 9000;
        internal static long LeftToWaterCells;   // stage 3: far cells left to Hopeless Water (where it draws)
        /// <summary>Stage 3 step 3: body 'body' (-1 the sea, else the manifest's lake) is Hopeless Water's from orbit down: the
        /// manifest gives it to Water, and Water says it draws that planet's bodies far too (Partner.Far, Water 0.9.0 on).</summary>
        internal static bool WaterTakesFar(Manifest m, string sub, int body)
        {
            if (m == null || m.LakeOwner == null || sub == null) return false;
            if (body == -1 ? m.SeaOwner != 1 || double.IsNaN(m.SeaRadius) : body < 0 || body >= m.LakeOwner.Length || m.LakeOwner[body] != 1) return false;
            return Partner.Far(sub);
        }
        /// <summary>Stage 3: a far cell of body 'body' (-1 the sea, else the manifest's lake) whose reach round 'dir' Hopeless
        /// Water draws: the body is Water's (the manifest's owner), Water draws the planet, and its tile and moving surface hold
        /// the whole cell (Partner.Near). Everywhere else the far layer draws Water's bodies too.</summary>
        internal static bool LeftToWater(Manifest m, string sub, int body, Vector3D dir, double reach)
        {
            if (m == null || m.LakeOwner == null || sub == null) return false;
            if (body == -1 ? m.SeaOwner != 1 : body < 0 || body >= m.LakeOwner.Length || m.LakeOwner[body] != 1) return false;
            return Partner.Draws(sub) && Partner.Near(sub, body, dir, reach);
        }
        internal static int LakeTriangles, RiverTriangles;
        internal static string LakeDescribe = "none", RiverDescribe = "none";
        static FarSea _lakes; static LakeMask _lakeMask; static FarRivers _rivers; static double _refR;
        static LakeMask _lakeMaskHydro; static volatile bool _hydroLakesOnly; static bool _waterFar;   // stage 3 step 3
        static bool _waterAll;                                             // 0.18.0: Water's GPU water draws every far body
        static FarSea _seaB, _lakesB; static FarRivers _riversB;           // the set being chosen while the other is drawn
        static System.Threading.Tasks.Task _rebuild; static double _selectMs;
        static bool _placementProbed;
        /// <summary>CHOSEN: lakes and river nodes the placement probe samples.</summary>
        internal const int ProbeSamples = 200;

        /// <summary>0.9.2 PROBE, once a planet: are the far lakes and rivers where the planet's own ground says water
        /// is? Lakes: the ground at each lake's deepest point must be under its level (PRESENT) -- CONTROL: under the
        /// level less 100 m most must not be. Rivers: the ground at each node must be within 5 m under its water
        /// surface -- CONTROL: the same nodes 300 m to one side must mostly not be.</summary>
        static void PlacementProbe(MyPlanet planet, Vector3D centre, Manifest m)
        {
            Func<Vector3D, double> ground = d => (planet.GetClosestSurfacePointGlobal(centre + d * planet.MinimumRadius) - centre).Length();
            int lakes = 0, under = 0, underCtl = 0;
            var order = new List<int>(); for (int L = 0; L < m.Lakes.Length; L++) if (m.Lakes[L].Area > 0) order.Add(L);
            order.Sort((a, b) => m.Lakes[b].Area.CompareTo(m.Lakes[a].Area));
            foreach (int L in order)
            {
                if (lakes >= ProbeSamples) break;
                double gr = ground(m.Lakes[L].Dir), lv = m.Lakes[L].Level * _k;
                lakes++; if (gr < lv + 1) under++; if (gr < lv - 100) underCtl++;
            }
            int nodes = 0, near = 0, nearCtl = 0;
            var ns = new List<int>(); for (int i = 0; i < m.Nodes.Length; i++) ns.Add(i);
            ns.Sort((a, b) => m.Nodes[b].Q.CompareTo(m.Nodes[a].Q));
            foreach (int i in ns)
            {
                if (nodes >= ProbeSamples) break;
                var d = m.Nodes[i].Dir; double sr = m.Nodes[i].Surface * _k;
                double gr = ground(d);
                Vector3D side = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(d));
                double gc = ground(Vector3D.Normalize(d + side * (300.0 / sr)));
                nodes++; if (gr <= sr + 1 && gr >= sr - 5) near++; if (gc <= sr + 1 && gc >= sr - 5) nearCtl++;
            }
            Log.Line("far water PLACEMENT PROBE (" + m.Planet + "): lakes " + under + " of " + lakes + " biggest have the ground at their deepest point under their level (CONTROL, under the level less 100 m: " + underCtl + ") -- " + (lakes == 0 ? "NO LAKES" : under >= 0.9 * lakes && underCtl < 0.5 * lakes ? "PRESENT" : "WRONG")
                     + "; rivers " + near + " of " + nodes + " largest nodes have the ground within 5 m under their surface (CONTROL, 300 m to the side: " + nearCtl + ") -- " + (nodes == 0 ? "NO RIVERS" : near >= 0.8 * nodes && nearCtl < 0.5 * nodes ? "PRESENT" : "WRONG"));
        }
        internal static double LastSelectMs, PeakSelectMs; internal static int Rebuilds;
        static void Swap<T>(ref T a, ref T b) { T t = a; a = b; b = t; }
        /// <summary>Exact structural check for two FarSea cell lists so stationary timer rebuilds reuse LakeClip quads.</summary>
        internal static bool SameCells(FarSea a, FarSea b)
        {
            if (a == null || b == null) return false;
            int n = a.Cells;
            if (n != b.Cells || a.CellTag.Count < n || b.CellTag.Count < n || a.CellAngle.Count < n || b.CellAngle.Count < n || a.Corners.Count < 4 * n || b.Corners.Count < 4 * n)
                return false;
            for (int i = 0; i < n; i++)
            {
                if (a.CellTag[i] != b.CellTag[i] || a.CellAngle[i] != b.CellAngle[i]) return false;
                int c = 4 * i;
                for (int q = 0; q < 4; q++)
                {
                    if (a.Corners[c + q] != b.Corners[c + q]) return false;
                }
            }
            return true;
        }
        static readonly Dictionary<long, float> _lakeDepth = new Dictionary<long, float>();

        static bool Inside(Region R, Vector3D d)
        {
            double x, y, h;
            if (!R.ToGrid(R.Centre + d * R.R0, out x, out y, out h)) return false;
            return x >= 0 && y >= 0 && x < R.N && y < R.N;
        }

        internal static bool WetIn(Region R, Vector3D d)
        {
            double x, y, h;
            if (!R.ToGrid(R.Centre + d * R.R0, out x, out y, out h)) return false;
            if (!(x >= 0 && y >= 0 && x < R.N && y < R.N)) return false;
            int c = (int)x + R.N * (int)y;
            var b = R.Basin;
            return b.Known[c] && b.D[c] > Basin.DryTicks;
        }

        /// <summary>The ground's depth under a far cell at radius r: the planet's own surface, a few hundred lookups a
        /// frame, kept.</summary>
        static readonly List<Vector3D> _quads = new List<Vector3D>(64);
        static MyPlanet _clipPlanet; static Vector3D _clipCentre; static double _clipR; static bool _clipCapHit;
        // the clipped parts of each far-lake cell of _lakeCacheFor (unit directions, 4 a part), judged once all their ground lookups answered
        static FarSea _lakeCacheFor; static readonly List<Vector3D> _lakeQuadBuf = new List<Vector3D>(16384);
        static int[] _lakeQuadOff, _lakeQuadLen; static bool[] _lakeCellDone;
        static void ResetLakeQuads(FarSea set, int n)
        {
            _lakeCacheFor = set; _lakeQuadBuf.Clear();
            if (_lakeCellDone == null || _lakeCellDone.Length < n) { _lakeCellDone = new bool[n]; _lakeQuadOff = new int[n]; _lakeQuadLen = new int[n]; }
            else Array.Clear(_lakeCellDone, 0, _lakeCellDone.Length);
        }
        static readonly Func<Vector3D, double> _clipGroundFn = ClipGround;
        static readonly Func<Vector3D, int> _clipOwnFn = ClipOwn;
        static double ClipGround(Vector3D dd) { double g = GroundAt(_clipPlanet, _clipCentre, dd, _clipR); if (double.IsNaN(g)) _clipCapHit = true; return g; }
        static int ClipOwn(Vector3D dd) { return _lakeMask.OwnAt(dd); }
        static readonly Dictionary<long, double> _ground = new Dictionary<long, double>();
        static int _groundLooked, _groundFrame;
        internal static long LakesDropped;
        internal const int GroundLookupsPerFrame = 300;   // CHOSEN: the planet's ground read for the lakes' edges, a frame

        /// <summary>0.11.1: the ground's radius (m from the planet's centre) under direction d near radius r; cached by
        /// direction; NaN once this frame's lookups are used up (the part is then drawn, and judged a later frame).</summary>
        static double GroundAt(MyPlanet planet, Vector3D centre, Vector3D d, double r)
        {
            long key = Key(d); double g;
            if (_ground.TryGetValue(key, out g)) return g;
            int frame = MyAPIGateway.Session != null ? MyAPIGateway.Session.GameplayFrameCounter : 0;
            if (frame != _groundFrame) { _groundFrame = frame; _groundLooked = 0; }
            if (_groundLooked >= GroundLookupsPerFrame) return double.NaN;
            _groundLooked++;
            g = (planet.GetClosestSurfacePointGlobal(centre + d * r) - centre).Length();
            if (_ground.Count > 50000) _ground.Clear();
            _ground[key] = g;
            return g;
        }

        internal static long RiversNoChannel, RiversInRegion;
        /// <summary>A planet-local point (from the centre) inside Hydro's current region (2 columns of margin).</summary>
        static bool InRegion(Vector3D centre, Vector3D p)
        {
            var R = HydroSession.Region; if (R == null || R.Basin == null) return false;
            double x, y, h; if (!R.ToGrid(centre + p, out x, out y, out h)) return false;
            return x >= -2 && y >= -2 && x <= R.N + 2 && y <= R.N + 2;
        }
        internal const double BankM = 0.2;   // CHOSEN: a bank this far under the river's surface lets it out

        /// <summary>0.11.1: whether the ground holds a river from pa to pb (planet-local, at its surface radius) of width
        /// w: both banks, w/2 + 2 m to each side of its middle, stand no more than BankM under its surface. Unknown
        /// ground (this frame's reads used up): not yet.</summary>
        static bool HasChannel(MyPlanet planet, Vector3D centre, Vector3D pa, Vector3D pb, double w)
        {
            Vector3D mid = 0.5 * (pa + pb); double r = mid.Length(); if (r < 1) return false;
            Vector3D up = mid / r, along = pb - pa; along -= up * Vector3D.Dot(along, up);
            if (along.LengthSquared() < 1e-6) return false;
            Vector3D side = Vector3D.Normalize(Vector3D.Cross(up, along));
            double off = 0.5 * w + 2;
            for (int k = -1; k <= 1; k += 2)
            {
                Vector3D d = Vector3D.Normalize(mid + side * (k * off));
                double g = GroundAt(planet, centre, d, r);
                if (double.IsNaN(g) || g < r - BankM) return false;
            }
            return true;
        }

        static float DepthUnder(MyPlanet planet, Vector3D centre, Vector3D cd, double r, Dictionary<long, float> cache, ref int looked)
        {
            float depth;
            long key = Key(cd);
            if (cache.TryGetValue(key, out depth)) return depth;
            if (looked >= DepthLookupsPerFrame) return DefaultDepth;
            looked++;
            double g = (planet.GetClosestSurfacePointGlobal(centre + cd * r) - centre).Length();
            depth = (float)Math.Max(0.5, r - g);
            cache[key] = depth;
            return depth;
        }

        static float _phase; static Vector3 _phaseUp = Vector3.Up;
        /// <summary>The phase code of a direction snapped to 1/64 of an octahedral face (about 2 km on Gaian).</summary>
        internal static float SnappedPhase(Vector3D d)
        {
            Vector3 n = Look.PhaseUp(Look.PhaseCode((Vector3)d));
            int v = (int)Look.PhaseCode(n), a = v % 4096, b = v / 4096;
            a = (a / 64) * 64 + 32; b = (b / 64) * 64 + 32;
            return Look.PhaseCode(Look.PhaseUp(a + b * 4096f));
        }

        /// <summary>2026-11-10 a ringworld's water (RingFarLayer): one far-water triangle with the ring's own phase frame, as water. The
        /// far sea's own frame and liquid are put back after it, so the planets' far water is drawn as before.</summary>
        internal static void RingTri(Vector3D eye, bool gpu, Vector3 var, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 up, float depth, double cellM, float phase, Vector3 phaseUp, Vector3 flow)
        {
            byte k = _kind; float ph = _phase; Vector3 pu = _phaseUp;
            _kind = Liquids.WaterKind; _phase = phase; _phaseUp = phaseUp;
            try { Tri(eye, gpu, var, pa, pb, pc, up, depth, cellM, flow); }
            finally { _kind = k; _phase = ph; _phaseUp = pu; }
        }
        static void Tri(Vector3D eye, bool gpu, Vector3 var, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 up, float depth, double cellM, Vector3 flow)
        {
            Vector3D mid = (pa + pb + pc) / 3.0;
            if (!gpu)
            {
                MyTransparentGeometry.AddTriangleBillboard(pa, pb, pc, up, up, up, Vector2.Zero, Vector2.UnitX, Vector2.One, Plain, 0, pa, HydroSession.Colour(depth, 0), MyBillboard.BlendTypeEnum.Standard);
                return;
            }
            Vector3 t1, t2; Look.Frame(up, out t1, out t2);
            Vector3 east = Vector3.Cross(Vector3.Up, _phaseUp); if (east.LengthSquared() < 1e-6f) east = t1; else east = Vector3.Normalize(east);
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.UV0 = Vector2.Zero; bb.UV1 = Vector2.Zero; bb.UV2 = Vector2.Zero;     // flat: no slope
            double range = Math.Max(0.5, Vector3D.Distance(eye, mid));
            bb.Normal0 = Look.CellCode(up, cellM);                // 0.9.1: metres, the same for every cell of a level
            bb.Color = new Vector4(Look.VarCode(var), Look.NoCrest, Look.MaskCode, -(depth + 1));    // encoding 2; negative a: "far sea" -- the shader takes this depth, not the depth buffer's (0.8.1)
            bb.AlphaCutout = Look.WindCode(HydroWeather.Off ? east : HydroWeather.Wind(_phaseUp), _phaseUp);   // 0.9.2: the weather's heading
            bb.BlendType = MyBillboard.BlendTypeEnum.Standard;
            bb.Position0 = pa; bb.Position1 = pb; bb.Position2 = pc; bb.Position3 = pa;
            bb.DistanceSquared = (float)Vector3D.DistanceSquared(eye, mid);
            bb.Material = Emitter.Material(Emitter.Drawable(_kind));   // 2026-10-21
            bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1;
            bb.Reflectivity = Look.WithRain(Look.FlowCode(flow, up), HydroWeather.Off ? 0 : HydroWeather.RainLvl);   // 0.9.2: a far river carries its current; all of it the rain
            bb.SoftParticleDistanceScale = _phase;               // the shared phase frame (0.9.0)
            bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
            MyRenderProxy.AddBillboard(bb);
        }
    }
}
