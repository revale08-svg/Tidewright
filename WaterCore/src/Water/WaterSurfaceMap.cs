// v0.2.7: Shared 2-cascade planet-center-relative WaterSurfaceMap publisher ("Tidewright/WaterSurfaceMap").
// Publishes a 256x128 R32_Float Dynamic Texture2D atlas (left 128x128 Near +-256 m at 4 m/texel;
// right 128x128 Far +-2048 m at 32 m/texel) on RevRenderBus so RevaleWeather can clamp fog/rain-sheet
// depth on multi-elevation manifest/inland/Hydro lakes and suppress underwater terrain coatings without
// touching dry valleys below perched lakes.
//
// Deferred-context safe: uses ResourceUsage.Dynamic + ArraySize=1 + MapSubresource(WriteDiscard), never
// UpdateSubresource (GpuWater.cs:34), and never disposes ctx.Device.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using VRageMath;
using HopelessWorlds;
#if !TIDEWRIGHT_HEADLESS
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using RevRenderBus;
using DxDevice = SharpDX.Direct3D11.Device;
#endif

namespace HopelessWater
{
    internal static class WaterSurfaceMap
    {
        internal const string BusKey = "Tidewright/WaterSurfaceMap";
        internal const int GridSize = 128;
        internal const int AtlasWidth = 256;
        internal const int AtlasHeight = 128;
        internal const int MetaLength = 24;
        internal const float DrySentinel = -1e9f;
        internal const float WetThreshold = -1e8f;
        internal const float NearHalfSpan = 256f;
        internal const float FarHalfSpan = 2048f;
        internal const float NearTexelSize = 4f;
        internal const float FarTexelSize = 32f;

        const double RebakeMoveM = 16.0;
        const double BasisRebaseM = 2500.0;
        const int HydroPeriodicMs = 500;

        static readonly object _sync = new object();
        static readonly object _busLock = new object();
        static readonly object _jobLock = new object();
        static float[] _workAtlas = new float[AtlasWidth * AtlasHeight];
        static readonly float[] _scratchCascade = new float[GridSize * GridSize];
        static float[] _workMeta = new float[MetaLength];
        static float[] _uploadAtlas = new float[AtlasWidth * AtlasHeight];
        static float[] _uploadMeta = new float[MetaLength];
        static readonly List<WaterLake> _directLakes = new List<WaterLake>(16);
        static readonly List<WaterLake> _workerLakes = new List<WaterLake>(16);

        sealed class WorkerState
        {
            internal volatile bool Stop;
        }

        struct BakeJob
        {
            internal int SessionGen;
            internal long PlanetId;
            internal Vector3D PlanetCentre;
            internal double RefRadiusM;
            internal Vector3D UpRef, E1, E2;
            internal double NearU0, NearV0, FarU0, FarV0;
            internal WaterLake[] Lakes;
            internal WaterLake[] DryTiles;
            internal Manifest Man;
            internal double ManK;
            internal double DatumShift;
            internal Dictionary<long, double> BasinLevels;
            internal HopelessHydro.Region Hydro;
            internal Func<Vector3D, bool, double> CustomManifestFallback;
        }

        static Thread _workerThread;
        static WorkerState _workerState;
        static BakeJob _pendingJob;
        static bool _hasPendingJob;
        static bool _workerBusy;
        static int _sessionGen;
        internal static int CompletedAsyncBakes;
        internal static int CoalescedAsyncJobs;
        internal static int DroppedStaleBakes;
        internal static double LastAsyncBakeMs;
        internal static string LastAsyncWorkerName;

        static double QueryManifestSnapshot(
            Manifest man, double manK, double datumShift,
            long planetId, Dictionary<long, double> basinLevels,
            Vector3D dir, double refRadiusM, bool allowSea)
        {
            if (man == null) return double.NegativeInfinity;
            bool customSea = SheetLakes.HasCustomSeaLevel(man, datumShift);
            double activeSea = SheetLakes.ActiveSeaLevel(man, manK, datumShift);
            bool seaHere = allowSea && !double.IsNaN(man.SeaRadius)
                && (man.SeaOwner == 1 || customSea)
                && (man.Ocean(dir) || (customSea && refRadiusM < man.SeaRadius * manK + datumShift));
            if (seaHere)
            {
                return man.SeaRadius * manK + datumShift;
            }
            else if (man.Lakes != null)
            {
                int lakeIdx = man.LakeAt(dir);
                if (lakeIdx >= 0 && lakeIdx < man.Lakes.Length)
                {
                    if (man.LakeOwner != null && (lakeIdx >= man.LakeOwner.Length || man.LakeOwner[lakeIdx] != 1))
                        return double.NegativeInfinity;
                    double level = man.Lakes[lakeIdx].Level * manK + datumShift;
                    if (basinLevels != null && planetId != 0L)
                    {
                        double bv;
                        if (basinLevels.TryGetValue((planetId << 16) ^ lakeIdx, out bv))
                        {
                            if (double.IsNaN(bv)) return double.NegativeInfinity;
                            level = Math.Min(level, bv);
                        }
                    }
                    if (SheetLakes.IsLakeSubmergedUnderSea(level, activeSea))
                        return double.NegativeInfinity;
                    return level;
                }
            }
            return double.NegativeInfinity;
        }

        // Basis and bake state (game thread only)
        static bool _hasBasis;
        static long _basisPlanetId;
        static Vector3D _basisCentre;
        static Vector3D _basisAnchor;
        static Vector3D _basisUp, _basisE1, _basisE2;
        static double _lastNearU0, _lastNearV0;
        static WaterLake[] _lastLakesRef;
        static long _lastTerrainStamp;
        static Manifest _lastManRef;
        static HopelessHydro.Region _lastHydroRef;
        static long _lastHydroSteps = -1;
        static int _lastHydroTick;
        static double _lastDatumShift = double.NaN;
        static bool _hasBaked;

        // Shared handoff (under _sync)
        static int _readyVersion;
        static bool _readyHasWet;

        internal static bool Published { get; private set; }

        /// <summary>Encodes 64-bit SE PlanetEntityId across 3 exact 22/22/20-bit float chunks (matches RevaleWeather WaterSurfaceMapContract).</summary>
        internal static void EncodePlanetId(long planetId, float[] meta, int offset)
        {
            if (meta == null || offset < 0 || offset + 2 >= meta.Length) return;
            ulong u = unchecked((ulong)planetId);
            meta[offset + 0] = (float)(uint)(u & 0x3FFFFFUL);
            meta[offset + 1] = (float)(uint)((u >> 22) & 0x3FFFFFUL);
            meta[offset + 2] = (float)(uint)((u >> 44) & 0xFFFFFUL);
        }

        internal static bool TryDecodePlanetId(float[] meta, int offset, out long planetId)
        {
            planetId = 0L;
            if (meta == null || offset < 0 || offset + 2 >= meta.Length) return false;
            float lo = meta[offset + 0], mid = meta[offset + 1], hi = meta[offset + 2];
            if (!IsChunk(lo, 4194304f) || !IsChunk(mid, 4194304f) || !IsChunk(hi, 1048576f)) return false;
            ulong u = ((ulong)(uint)lo & 0x3FFFFFUL)
                | (((ulong)(uint)mid & 0x3FFFFFUL) << 22)
                | (((ulong)(uint)hi & 0xFFFFFUL) << 44);
            planetId = unchecked((long)u);
            return true;
        }

        static bool IsChunk(float v, float limit)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v) && v >= 0f && v < limit && v == (float)Math.Floor(v);
        }

        internal static void BuildTangentBasis(Vector3D upDir, out Vector3D up, out Vector3D e1, out Vector3D e2)
        {
            up = Vector3D.Normalize(upDir);
            Vector3D t = Vector3D.Cross(up, Vector3D.Up);
            if (t.LengthSquared() < 1e-8) t = Vector3D.Cross(up, Vector3D.Right);
            e1 = Vector3D.Normalize(t);
            e2 = Vector3D.Cross(up, e1);
        }

        /// <summary>
        /// Pure, game-free CPU rasterizer for both cascades (Near +-256 m @ 4 m, Far +-2048 m @ 32 m)
        /// into a 256x128 R32_Float atlas with 1-texel shoreline dilation onto dry border cells.
        /// Returns true if at least one wet texel was found.
        /// </summary>
        internal static bool BakeInto(
            float[] dstAtlas,
            float[] scratchCascade,
            float[] outMeta,
            long planetId,
            Vector3D planetCentre,
            double refRadiusM,
            Vector3D upRef, Vector3D e1, Vector3D e2,
            double nearU0, double nearV0,
            double farU0, double farV0,
            WaterLake[] lakes,
            Func<Vector3D, bool, double> manifestFallback,
            HopelessHydro.Region hydroRegion)
        {
            return BakeIntoCore(
                dstAtlas, scratchCascade, outMeta, _directLakes,
                planetId, planetCentre, refRadiusM,
                upRef, e1, e2, nearU0, nearV0, farU0, farV0,
                lakes, manifestFallback,
                null, 1.0, 0.0, null, hydroRegion, null);
        }

        static bool BakeIntoCore(
            float[] dstAtlas,
            float[] scratchCascade,
            float[] outMeta,
            List<WaterLake> planetLakes,
            long planetId,
            Vector3D planetCentre,
            double refRadiusM,
            Vector3D upRef, Vector3D e1, Vector3D e2,
            double nearU0, double nearV0,
            double farU0, double farV0,
            WaterLake[] lakes,
            Func<Vector3D, bool, double> manifestFallback,
            Manifest snapManifest,
            double snapManK,
            double snapDatumShift,
            Dictionary<long, double> snapBasinLevels,
            HopelessHydro.Region hydroRegion, WaterLake[] dryTiles = null)
        {
            if (dstAtlas == null || dstAtlas.Length < AtlasWidth * AtlasHeight) return false;
            if (scratchCascade == null || scratchCascade.Length < GridSize * GridSize) return false;
            if (outMeta == null || outMeta.Length < MetaLength) return false;
            if (refRadiusM <= 100.0 || double.IsNaN(refRadiusM) || double.IsInfinity(refRadiusM)) return false;

            // Pre-filter active lakes belonging to this planet (skip ringwater and other planets)
            planetLakes.Clear();
            if (lakes != null)
            {
                for (int i = 0; i < lakes.Length; i++)
                {
                    WaterLake wl = lakes[i];
                    if (wl == null) continue;
                    if (wl.PlanetId != 0 && planetId != 0 && wl.PlanetId != planetId) continue;
                    if (wl.Sheet != null)
                    {
                        if (wl.Sheet.Grid == null || wl.Sheet.Wet == null) continue;
                        if ((wl.Centre - planetCentre).LengthSquared() > 100.0) continue;
                        planetLakes.Add(wl);
                    }
                    else if (wl.Pocket != null && wl.Pocket.Block != null && wl.Pocket.Water != null)
                    {
                        if ((wl.Pocket.Centre - planetCentre).LengthSquared() > 100.0) continue;
                        planetLakes.Add(wl);
                    }
                }
            }

            HopelessHydro.Region hydro = (hydroRegion != null && !hydroRegion.Ring && hydroRegion.Basin != null
                && (hydroRegion.Centre - planetCentre).LengthSquared() <= 100.0
                && (hydroRegion.PlanetId == 0 || planetId == 0 || hydroRegion.PlanetId == planetId))
                ? hydroRegion
                : null;

            double rSq = refRadiusM * refRadiusM;
            bool anyWet = false;

            for (int cascade = 0; cascade < 2; cascade++)
            {
                int xOff = cascade == 0 ? 0 : GridSize;
                double halfSpan = cascade == 0 ? NearHalfSpan : FarHalfSpan;
                double step = cascade == 0 ? NearTexelSize : FarTexelSize;
                double u0 = cascade == 0 ? nearU0 : farU0;
                double v0 = cascade == 0 ? nearV0 : farV0;

                for (int iy = 0; iy < GridSize; iy++)
                {
                    double v = v0 - halfSpan + (iy + 0.5) * step;
                    double vSq = v * v;
                    int row = iy * GridSize;
                    for (int ix = 0; ix < GridSize; ix++)
                    {
                        double u = u0 - halfSpan + (ix + 0.5) * step;
                        double rem = rSq - u * u - vSq;
                        if (rem <= 1.0)
                        {
                            scratchCascade[row + ix] = DrySentinel;
                            continue;
                        }
                        double w = Math.Sqrt(rem);
                        Vector3D pRel = upRef * w + e1 * u + e2 * v;
                        double pLen = pRel.Length();
                        if (pLen < 1.0)
                        {
                            scratchCascade[row + ix] = DrySentinel;
                            continue;
                        }
                        Vector3D dir = pRel / pLen;

                        double bestR = double.NegativeInfinity;
                        bool inLakeTile = false;
                        bool inSeaTile = false;

                        for (int li = 0; li < planetLakes.Count; li++)
                        {
                            WaterLake wl = planetLakes[li];
                            if (wl.Sheet != null)
                            {
                                var sh = wl.Sheet;
                                var g = sh.Grid;
                                if (Vector3D.Dot(dir, g.Up) < 0.5) continue;
                                var luv = g.UV(dir);
                                if (luv.X < 0 || luv.Y < 0 || luv.X >= g.N || luv.Y >= g.N) continue;
                                if (wl.Body >= 0) inLakeTile = true;
                                else if (wl.Body == -1) inSeaTile = true;
                                if (WaterBody.Covered(sh, luv.X, luv.Y))
                                {
                                    double surfR = g.R0 + sh.Level;
                                    if (surfR > bestR) bestR = surfR;
                                }
                            }
                            else if (wl.Pocket != null)
                            {
                                var pk = wl.Pocket;
                                Vector3D q = planetCentre + dir * (pk.LevelRadius - 0.5);
                                Vector3D pv = q - pk.BlockOrigin;
                                int px = (int)Math.Round(pv.X), py = (int)Math.Round(pv.Y), pz = (int)Math.Round(pv.Z);
                                var b = pk.Block;
                                if (px >= 0 && py >= 0 && pz >= 0 && px < b.NX && py < b.NY && pz < b.NZ
                                    && pk.Water[b.Index(px, py, pz)])
                                {
                                    if (pk.LevelRadius > bestR) bestR = pk.LevelRadius;
                                }
                            }
                        }
                        if (dryTiles != null && !(inLakeTile && inSeaTile))
                            foreach (var tile in dryTiles)
                            {
                                if (tile.PlanetId != planetId || !WaterBody.InTile(tile, pRel)) continue;
                                if (tile.Body >= 0) inLakeTile = true;
                                else inSeaTile = true;
                            }

                        // Built lake tiles own their basins; built sea tiles own the sea. Outside them, ask the manifest fallback.
                        if (!inLakeTile)
                        {
                            if (manifestFallback != null)
                            {
                                double mfR = manifestFallback(dir, !inSeaTile);
                                if (mfR > bestR) bestR = mfR;
                            }
                            else if (snapManifest != null)
                            {
                                double mfR = QueryManifestSnapshot(
                                    snapManifest, snapManK, snapDatumShift,
                                    planetId, snapBasinLevels, dir, refRadiusM, !inSeaTile);
                                if (mfR > bestR) bestR = mfR;
                            }
                        }

                        // HopelessHydro live shallow-water columns / streams
                        if (hydro != null)
                        {
                            double cosH = Vector3D.Dot(dir, hydro.Up);
                            if (cosH >= 0.5)
                            {
                                Vector3D hp = hydro.Centre + dir * (hydro.R0 / cosH) - hydro.Origin;
                                int hi = (int)Math.Floor(Vector3D.Dot(hp, hydro.E1) / hydro.Dx + hydro.N * 0.5);
                                int hj = (int)Math.Floor(Vector3D.Dot(hp, hydro.E2) / hydro.Dx + hydro.N * 0.5);
                                if (hi >= 0 && hj >= 0 && hi < hydro.N && hj < hydro.N)
                                {
                                    var bas = hydro.Basin;
                                    int cIdx = bas.Index(hi, hj);
                                    if (bas.Known[cIdx] && bas.D[cIdx] >= HopelessHydro.Basin.DryTicks)
                                    {
                                        double surfR = hydro.R0 + bas.Surface(cIdx);
                                        if (surfR > bestR) bestR = surfR;
                                    }
                                    else if (bas.DrawLevel != null && cIdx < bas.DrawLevel.Length)
                                    {
                                        float dl = bas.DrawLevel[cIdx];
                                        if (!float.IsNaN(dl) && !float.IsInfinity(dl))
                                        {
                                            double surfR = hydro.R0 + dl;
                                            if (surfR > bestR) bestR = surfR;
                                        }
                                    }
                                }
                            }
                        }

                        if (bestR > 100.0)
                        {
                            scratchCascade[row + ix] = (float)(bestR - refRadiusM);
                            anyWet = true;
                        }
                        else
                        {
                            scratchCascade[row + ix] = DrySentinel;
                        }
                    }
                }

                // 1-texel shoreline dilation ONLY onto dry border texels: preserves exact interior elevations of
                // adjacent multi-elevation lakes while eliminating shoreline stairstepping against GPU depth tests.
                for (int iy = 0; iy < GridSize; iy++)
                {
                    int srcRow = iy * GridSize;
                    int dstRow = iy * AtlasWidth + xOff;
                    for (int ix = 0; ix < GridSize; ix++)
                    {
                        float centerH = scratchCascade[srcRow + ix];
                        if (centerH > WetThreshold)
                        {
                            dstAtlas[dstRow + ix] = centerH;
                            continue;
                        }

                        float maxN = DrySentinel;
                        int y0 = iy > 0 ? iy - 1 : 0;
                        int y1 = iy < GridSize - 1 ? iy + 1 : GridSize - 1;
                        int x0 = ix > 0 ? ix - 1 : 0;
                        int x1 = ix < GridSize - 1 ? ix + 1 : GridSize - 1;
                        for (int ny = y0; ny <= y1; ny++)
                        {
                            int nRow = ny * GridSize;
                            for (int nx = x0; nx <= x1; nx++)
                            {
                                float nh = scratchCascade[nRow + nx];
                                if (nh > maxN) maxN = nh;
                            }
                        }
                        dstAtlas[dstRow + ix] = maxN > WetThreshold ? maxN : DrySentinel;
                    }
                }
            }

            // Pack exact 24-float metadata bag matching RevaleWeather WaterSurfaceMapContract
            outMeta[0] = (float)nearU0;
            outMeta[1] = (float)nearV0;
            outMeta[2] = 1f / (2f * NearHalfSpan);
            outMeta[3] = NearHalfSpan;

            outMeta[4] = (float)farU0;
            outMeta[5] = (float)farV0;
            outMeta[6] = 1f / (2f * FarHalfSpan);
            outMeta[7] = FarHalfSpan;

            outMeta[8] = (float)e1.X;
            outMeta[9] = (float)e1.Y;
            outMeta[10] = (float)e1.Z;
            outMeta[11] = (float)refRadiusM;

            outMeta[12] = (float)e2.X;
            outMeta[13] = (float)e2.Y;
            outMeta[14] = (float)e2.Z;
            outMeta[15] = anyWet ? 1f : 0f;

            outMeta[16] = (float)upRef.X;
            outMeta[17] = (float)upRef.Y;
            outMeta[18] = (float)upRef.Z;
            outMeta[19] = NearTexelSize;

            EncodePlanetId(planetId, outMeta, 20);
            outMeta[23] = FarTexelSize;
            return anyWet;
        }

        /// <summary>Game thread: updates the CPU WaterSurfaceMap when camera, lakes, manifest, or Hydro water changes.</summary>
        internal static void Prepare(GpuFrame frame, Vector3D camPos)
        {
#if TIDEWRIGHT_HEADLESS
            return;
#else
            if (frame == null || frame.Centre == Vector3D.Zero)
            {
                Clear();
                return;
            }

            Vector3D camRel = camPos - frame.Centre;
            double camR = camRel.Length();
            if (double.IsNaN(camR) || double.IsInfinity(camR) || camR <= 100.0)
            {
                Clear();
                return;
            }

            long planetId = frame.PlanetId;
            if (planetId == 0 && SheetLakes.Surf != null) planetId = SheetLakes.Surf.PlanetId;

            bool needRebase = !_hasBasis
                || planetId != _basisPlanetId
                || (frame.Centre - _basisCentre).LengthSquared() > 100.0
                || (camRel - _basisAnchor).LengthSquared() > BasisRebaseM * BasisRebaseM;

            if (needRebase)
            {
                BuildTangentBasis(camRel / camR, out _basisUp, out _basisE1, out _basisE2);
                _basisPlanetId = planetId;
                _basisCentre = frame.Centre;
                _basisAnchor = camRel;
                _hasBasis = true;
                _hasBaked = false;
            }

            double refRadiusM = Math.Round(camR);
            double camProjScale = refRadiusM / camR;
            double camU = Vector3D.Dot(camRel, _basisE1) * camProjScale;
            double camV = Vector3D.Dot(camRel, _basisE2) * camProjScale;
            double nearU0 = Math.Round(camU / NearTexelSize) * NearTexelSize;
            double nearV0 = Math.Round(camV / NearTexelSize) * NearTexelSize;
            double farU0 = Math.Round(camU / FarTexelSize) * FarTexelSize;
            double farV0 = Math.Round(camV / FarTexelSize) * FarTexelSize;

            WaterLake[] lakes = WaterBody.All;
            Manifest man = frame.Man;
            HopelessHydro.Region hydro = HopelessHydro.HydroSession.Region;
            long hydroSteps = hydro != null && hydro.Basin != null ? hydro.Basin.Steps : -1;
            double datumShift = man != null ? SheetLakes.DatumShift() : 0.0;
            int nowTick = Environment.TickCount;
            long terrainStamp = 0;
            var sites = SheetLakes.Sites();
            while (sites.MoveNext())
            {
                var site = sites.Current;
                if ((site.State == "built" || site.State == "dry") && site.Lake != null)
                    terrainStamp = unchecked(terrainStamp * 31 + ((long)site.Id << 32) + site.Lake.TerrainVersion);
            }

            bool moved = !_hasBaked
                || Math.Abs(nearU0 - _lastNearU0) >= RebakeMoveM
                || Math.Abs(nearV0 - _lastNearV0) >= RebakeMoveM;
            bool sourcesChanged = !ReferenceEquals(lakes, _lastLakesRef)
                || !ReferenceEquals(man, _lastManRef)
                || !ReferenceEquals(hydro, _lastHydroRef)
                || terrainStamp != _lastTerrainStamp
                || double.IsNaN(_lastDatumShift)
                || Math.Abs(datumShift - _lastDatumShift) > 1e-4;
            bool hydroTicked = hydro != null && hydroSteps != _lastHydroSteps
                && unchecked(nowTick - _lastHydroTick) >= HydroPeriodicMs;

            if (!moved && !sourcesChanged && !hydroTicked)
                return;

            var job = new BakeJob
            {
                SessionGen = Volatile.Read(ref _sessionGen),
                PlanetId = planetId,
                PlanetCentre = frame.Centre,
                RefRadiusM = refRadiusM,
                UpRef = _basisUp,
                E1 = _basisE1,
                E2 = _basisE2,
                NearU0 = nearU0,
                NearV0 = nearV0,
                FarU0 = farU0,
                FarV0 = farV0,
                Lakes = lakes,
                DryTiles = SheetLakes.DryManifestTiles,
                Man = man,
                ManK = man != null ? SheetLakes.ManK : 1.0,
                DatumShift = datumShift,
                BasinLevels = man != null ? SheetLakes.BasinLevelSnapshot : null,
                Hydro = hydro,
                CustomManifestFallback = null
            };
            EnqueueBakeJob(ref job);

            _lastNearU0 = nearU0;
            _lastNearV0 = nearV0;
            _lastLakesRef = lakes;
            _lastManRef = man;
            _lastHydroRef = hydro;
            _lastHydroSteps = hydroSteps;
            _lastHydroTick = nowTick;
            _lastDatumShift = datumShift;
            _lastTerrainStamp = terrainStamp;
            _hasBaked = true;
#endif
        }

        static void EnqueueBakeJob(ref BakeJob job)
        {
            lock (_jobLock)
            {
                ReapWorkerLocked();
                if (_workerState != null && _workerState.Stop)
                {
                    // After Stop(), clear stopped marker only once old thread has exited so a new session can run.
                    if (_workerThread != null && _workerThread.IsAlive) return;
                    _workerThread = null;
                    _workerState = null;
                }
                if (_hasPendingJob)
                    Interlocked.Increment(ref CoalescedAsyncJobs);
                _pendingJob = job;
                _hasPendingJob = true;
                EnsureWorkerLocked();
                Monitor.Pulse(_jobLock);
            }
        }

        static void ReapWorkerLocked()
        {
            if (_workerThread != null && !_workerThread.IsAlive)
            {
                _workerThread = null;
                _workerState = null;
            }
        }

        static void EnsureWorkerLocked()
        {
            ReapWorkerLocked();
            if (_workerThread != null && _workerThread.IsAlive) return;
            var state = new WorkerState();
            _workerState = state;
            var t = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "RevaleTidewright.WaterSurfaceMap"
            };
            _workerThread = t;
            t.Start(state);
        }

        static void WorkerLoop(object boxed)
        {
            var state = (WorkerState)boxed;
            var sw = new System.Diagnostics.Stopwatch();
            while (state != null && !state.Stop)
            {
                BakeJob job;
                lock (_jobLock)
                {
                    while (!_hasPendingJob && !state.Stop)
                        Monitor.Wait(_jobLock);
                    if (state.Stop || !_hasPendingJob) break;
                    job = _pendingJob;
                    _pendingJob = default(BakeJob);
                    _hasPendingJob = false;
                    _workerBusy = true;
                }

                try
                {
                    if (job.SessionGen != Volatile.Read(ref _sessionGen))
                    {
                        Interlocked.Increment(ref DroppedStaleBakes);
                        continue;
                    }

                    sw.Restart();
                    bool anyWet = BakeIntoCore(
                        _workAtlas, _scratchCascade, _workMeta, _workerLakes,
                        job.PlanetId, job.PlanetCentre, job.RefRadiusM,
                        job.UpRef, job.E1, job.E2,
                        job.NearU0, job.NearV0, job.FarU0, job.FarV0,
                        job.Lakes, job.CustomManifestFallback,
                        job.Man, job.ManK, job.DatumShift, job.BasinLevels,
                        job.Hydro, job.DryTiles);
                    sw.Stop();
                    LastAsyncBakeMs = sw.Elapsed.TotalMilliseconds;
                    LastAsyncWorkerName = Thread.CurrentThread.Name;

                    if (job.SessionGen != Volatile.Read(ref _sessionGen))
                    {
                        Interlocked.Increment(ref DroppedStaleBakes);
                        continue;
                    }

                    // Double-buffered reference swap under _sync (< 1 us, 0 B alloc, zero copy under lock).
                    lock (_sync)
                    {
                        if (job.SessionGen != Volatile.Read(ref _sessionGen))
                        {
                            Interlocked.Increment(ref DroppedStaleBakes);
                            continue;
                        }
                        float[] tmpAtlas = _uploadAtlas;
                        _uploadAtlas = _workAtlas;
                        _workAtlas = tmpAtlas;

                        float[] tmpMeta = _uploadMeta;
                        _uploadMeta = _workMeta;
                        _workMeta = tmpMeta;

                        _readyHasWet = anyWet;
                        _readyVersion++;
                    }
                    Interlocked.Increment(ref CompletedAsyncBakes);
                }
                catch (Exception ex)
                {
                    Log.Line("water surface map: worker bake failed -- " + ex.Message);
                }
                finally
                {
                    lock (_jobLock)
                    {
                        _workerBusy = false;
                        Monitor.PulseAll(_jobLock);
                    }
                }
            }
        }

        /// <summary>Game-free test seam: schedules an off-thread bake on the WaterSurfaceMap worker.</summary>
        internal static void SubmitAsyncBakeForTest(
            long planetId, Vector3D planetCentre, double refRadiusM,
            Vector3D upRef, Vector3D e1, Vector3D e2,
            double nearU0, double nearV0, double farU0, double farV0,
            WaterLake[] lakes, Func<Vector3D, bool, double> manifestFallback,
            HopelessHydro.Region hydroRegion)
        {
            var job = new BakeJob
            {
                SessionGen = Volatile.Read(ref _sessionGen),
                PlanetId = planetId,
                PlanetCentre = planetCentre,
                RefRadiusM = refRadiusM,
                UpRef = upRef,
                E1 = e1,
                E2 = e2,
                NearU0 = nearU0,
                NearV0 = nearV0,
                FarU0 = farU0,
                FarV0 = farV0,
                Lakes = lakes,
                CustomManifestFallback = manifestFallback,
                Hydro = hydroRegion
            };
            EnqueueBakeJob(ref job);
        }

        /// <summary>Game-free test seam: waits until the worker has drained pending/in-flight bakes.</summary>
        internal static bool WaitForIdleForTest(int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            lock (_jobLock)
            {
                while (_hasPendingJob || _workerBusy)
                {
                    int rem = timeoutMs - (int)sw.ElapsedMilliseconds;
                    if (rem <= 0) return false;
                    Monitor.Wait(_jobLock, rem);
                }
                return true;
            }
        }

        /// <summary>Game-free test seam: copies the currently published double-buffered atlas and metadata.</summary>
        internal static bool CopyReadyForTest(float[] dstAtlas, float[] dstMeta, out int version)
        {
            lock (_sync)
            {
                version = _readyVersion;
                if (!_readyHasWet) return false;
                if (dstAtlas != null && dstAtlas.Length >= _uploadAtlas.Length)
                    Array.Copy(_uploadAtlas, dstAtlas, _uploadAtlas.Length);
                if (dstMeta != null && dstMeta.Length >= MetaLength)
                    Array.Copy(_uploadMeta, dstMeta, MetaLength);
                return true;
            }
        }

        internal static void Clear()
        {
            Interlocked.Increment(ref _sessionGen);
            lock (_jobLock)
            {
                _hasPendingJob = false;
                _pendingJob = default(BakeJob);
            }
            _hasBaked = false;
            _hasBasis = false;
            _lastLakesRef = null;
            _lastManRef = null;
            _lastHydroRef = null;
            _lastHydroSteps = -1;
            _lastDatumShift = double.NaN;
            _lastTerrainStamp = 0;
            lock (_sync)
            {
                _readyHasWet = false;
                _readyVersion++;
            }
            Revoke();
        }

        /// <summary>Plugin Dispose: clears state and cleanly stops the background worker thread.</summary>
        internal static void Stop()
        {
            Clear();
            Thread self;
            lock (_jobLock)
            {
                self = _workerThread;
                if (_workerState != null) _workerState.Stop = true;
                _hasPendingJob = false;
                _pendingJob = default(BakeJob);
                Monitor.PulseAll(_jobLock);
            }
            bool joined = self == null || self == Thread.CurrentThread || !self.IsAlive || self.Join(2000);
            lock (_jobLock)
            {
                if (joined && ReferenceEquals(_workerThread, self))
                {
                    _workerThread = null;
                    _workerState = null;
                }
            }
        }

#if !TIDEWRIGHT_HEADLESS
        static DxDevice _gpuDevice;
        static IntPtr _gpuDevicePtr;
        static Texture2D _tex;
        static ShaderResourceView _srv;
        static int _uploadedVersion = -1;
        // Double-buffered publish metadata (zero-alloc ping-pong) so a live published bag is never mutated in place.
        static readonly float[] _pubMetaA = new float[MetaLength];
        static readonly float[] _pubMetaB = new float[MetaLength];
        static float[] _activePubMeta = _pubMetaA;
        static int _pubMetaFlip;
        static readonly object[] _bag = SharedResourceBag.Create(
            WaterRenderBus.Owner, SharedResourceKind.Texture2D,
            IntPtr.Zero, IntPtr.Zero, null, AtlasWidth, AtlasHeight, 1, 1,
            (int)Format.R32_Float, 0, 0, 0, _pubMetaA);

        /// <summary>Render thread (deferred-context safe): uploads modified CPU map via WriteDiscard and publishes on RevRenderBus.</summary>
        internal static void UploadAndPublish(DeviceContext ctx, DxDevice dev)
        {
            if (ctx == null || dev == null || dev.NativePointer == IntPtr.Zero || !RenderBus.SupportsSharedResources)
                return;

            int ver;
            bool hasWet;
            lock (_sync)
            {
                ver = _readyVersion;
                hasWet = _readyHasWet;
            }
            if (ver == 0 || !hasWet)
            {
                Revoke();
                return;
            }

            if (_tex == null || _tex.IsDisposed || _srv == null || _srv.IsDisposed || _gpuDevicePtr != dev.NativePointer)
            {
                DisposeGpuResources();
                try
                {
                    _tex = new Texture2D(dev, new Texture2DDescription
                    {
                        Width = AtlasWidth,
                        Height = AtlasHeight,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.R32_Float,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Dynamic,
                        BindFlags = BindFlags.ShaderResource,
                        CpuAccessFlags = CpuAccessFlags.Write,
                    });
                    _srv = new ShaderResourceView(dev, _tex);
                    _gpuDevice = dev;
                    _gpuDevicePtr = dev.NativePointer;
                    _uploadedVersion = -1;
                }
                catch
                {
                    DisposeGpuResources();
                    Revoke();
                    return;
                }
            }

            if (_uploadedVersion != ver)
            {
                bool uploadOk = false;
                bool mapFault = false;
                float[] nextMeta = (_pubMetaFlip & 1) == 0 ? _pubMetaB : _pubMetaA;
                lock (_sync)
                {
                    ver = _readyVersion;
                    hasWet = _readyHasWet;
                    if (hasWet)
                    {
                        try
                        {
                            DataBox box = ctx.MapSubresource(_tex, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                            try
                            {
                                for (int y = 0; y < AtlasHeight; y++)
                                {
                                    IntPtr rowPtr = IntPtr.Add(box.DataPointer, y * box.RowPitch);
                                    Marshal.Copy(_uploadAtlas, y * AtlasWidth, rowPtr, AtlasWidth);
                                }
                            }
                            finally
                            {
                                ctx.UnmapSubresource(_tex, 0);
                            }
                            Array.Copy(_uploadMeta, nextMeta, MetaLength);
                            uploadOk = true;
                        }
                        catch
                        {
                            mapFault = true;
                        }
                    }
                }
                if (mapFault)
                {
                    DisposeGpuResources();
                    Revoke();
                    return;
                }
                if (!uploadOk)
                {
                    Revoke();
                    return;
                }
                _pubMetaFlip++;
                _activePubMeta = nextMeta;
                _uploadedVersion = ver;
            }

            float[] pubMeta = _activePubMeta;
            for (int i = 0; i < MetaLength; i++)
            {
                if (float.IsNaN(pubMeta[i]) || float.IsInfinity(pubMeta[i]))
                {
                    Revoke();
                    return;
                }
            }

            // Lock order strictly _busLock -> _sync (never inverted): prevents stale Publish from resurrecting a concurrent Clear().
            lock (_busLock)
            {
                bool stillValid;
                lock (_sync)
                {
                    stillValid = _readyHasWet && _readyVersion == ver;
                }
                if (!stillValid || _srv == null || _srv.IsDisposed)
                {
                    RevokeLocked();
                    return;
                }
                System.Threading.Thread.MemoryBarrier();
                SharedResourceBag.UpdateInPlace(
                    _bag, WaterRenderBus.Owner, SharedResourceKind.Texture2D,
                    _gpuDevicePtr, _srv.NativePointer, _srv,
                    AtlasWidth, AtlasHeight, 1, 1, (int)Format.R32_Float, 0, 0, 0, pubMeta);
                Published = RenderBus.PublishSharedResource(WaterRenderBus.Owner, BusKey, _bag);
                if (!Published) RevokeLocked();
            }
        }

        static void DisposeGpuResources()
        {
            if (_srv != null) { try { _srv.Dispose(); } catch { } _srv = null; }
            if (_tex != null) { try { _tex.Dispose(); } catch { } _tex = null; }
            _gpuDevice = null;
            _gpuDevicePtr = IntPtr.Zero;
            _uploadedVersion = -1;
        }

        static void RevokeLocked()
        {
            try
            {
                if (Published && RenderBus.SupportsSharedResources)
                    RenderBus.RevokeSharedResource(WaterRenderBus.Owner, BusKey);
            }
            catch (Exception) { }
            Published = false;
        }

        internal static void Revoke()
        {
            lock (_busLock)
            {
                RevokeLocked();
            }
        }

        internal static void DropDeviceGpu()
        {
            Revoke();
            DisposeGpuResources();
        }
#else
        internal static void UploadAndPublish(object ctx, object dev) { Published = false; }
        internal static void Revoke() { Published = false; }
        internal static void DropDeviceGpu() { Published = false; }
#endif
    }
}
