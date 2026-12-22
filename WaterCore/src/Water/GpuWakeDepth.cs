// 2026-10-25 WHERE THE SHORE DAMPS THE INTERACTION FIELD (GpuWake.W_Post). Owner: "yes" to fix 1 of the No Man's Sky study: NMS damps
// its dynamic waves by the water's depth and stops them on land; ours ran through the land into the next lake.
//
// Per window of the field, a mask of M x M texels over the window and a quarter more (it is built round the camera and the window
// follows it), each the water's depth there: the field's still level less the planet's ground under it; under 0 on land.
//
// 2026-10-25 (b) NO LOOKUPS. Owner: "we should not need to do an expensive lookup to get water depth because we know the heightmaps of
// the planets. we should just be able to pre compute that". The ground is now read straight from the planet's heightmap
// (PlanetSurface.Height: MyPlanetShapeProvider.GetValueForPositionCachelessAndDetails, the same read SheetLakes builds its tiles and
// the manifest with, off the game thread), and the water is the field's own level (the field lies on one plane at one level), so a
// texel is one heightmap read and a subtraction: no voxel query (GetClosestSurfacePointGlobal) and no walk of the lakes (HydroLink.At).
// The masks are built on a worker, a window only when the camera has moved a sixteenth of its mask, and published on the game
// thread when done. The heightmap is the planet as generated: ground a player dug away is not in it (the field damps a little early
// there), which is the same ground the sea tiles are built on.
using System;
using System.Threading;
using VRageMath;

namespace HopelessWater
{
    internal static class GpuWakeDepth
    {
        internal const int M = 32;                         // texels a side (CHOSEN: 2.5 m, 20 m and 160 m texels for the three windows)
        internal const double Margin = 1.25;               // the mask covers the window and a quarter more
        internal const double Move = 1.0 / 16;             // a window's mask is built again when the camera has moved this share of it

        internal sealed class Mask { internal float[] D; internal float[] Meta; internal int Serial; internal object Key; }

        sealed class Job { internal float[] D = new float[GpuWake.Levels * M * M]; internal float[] Meta = new float[4 * GpuWake.Levels]; internal bool[] Did = new bool[GpuWake.Levels]; internal object Key; internal volatile bool Done; internal string Error; internal double Ms; internal int Samples; internal bool NoGround; }

        static volatile Mask _pub;
        static float[] _d = new float[GpuWake.Levels * M * M];
        static float[] _meta = new float[4 * GpuWake.Levels];
        static readonly double[] _bx = new double[GpuWake.Levels], _by = new double[GpuWake.Levels];
        static object _key; static int _serial; static Job _job;
        static int _terrainVersion;
        internal static int Samples, Rebuilds; internal static double LastMs; internal static string Note = "not built yet";

        /// <summary>Tests: build on the calling thread.</summary>
        internal static bool Inline;

        /// <summary>The last complete set (render thread reads it): depths, and per window {corner x, corner y, texel, 1 if built}.</summary>
        internal static Mask Published { get { return _pub; } }

        /// <summary>Still-water depth in metres at a field point, or zero if no wet sample is available.</summary>
        internal static double At(object key, Vector2D plane)
        {
            var mask = _pub;
            if (mask == null || !ReferenceEquals(key, mask.Key)) return 0;
            for (int l = 0; l < GpuWake.Levels; l++)
            {
                int o = 4 * l;
                if (mask.Meta[o + 3] < 0.5) continue;
                double step = mask.Meta[o + 2];
                double x = (plane.X - mask.Meta[o]) / step - 0.5;
                double y = (plane.Y - mask.Meta[o + 1]) / step - 0.5;
                if (x < 0 || y < 0 || x > M - 1 || y > M - 1) continue;
                int i = Math.Min(M - 2, (int)x), j = Math.Min(M - 2, (int)y);
                double tx = x - i, ty = y - j;
                int b = (l * M + j) * M + i;
                double low = mask.D[b] * (1 - tx) + mask.D[b + 1] * tx;
                double high = mask.D[b + M] * (1 - tx) + mask.D[b + M + 1] * tx;
                return Math.Max(0, low * (1 - ty) + high * ty);
            }
            return 0;
        }

        /// <summary>The ground's radius (m from the planet's centre) in direction dir from centre; NaN when no heightmap is known there.
        /// Must be safe off the game thread (the heightmap read is).</summary>
        internal static Func<Vector3D, Vector3D, double> Ground = HeightmapGround;

        internal static bool UsesHeightmap { get { return ReferenceEquals(Ground, (Func<Vector3D, Vector3D, double>)HeightmapGround); } }

        internal static double SampleHeightmap(PlanetSurface s, Vector3D centre, Vector3D dir)
        {
            if (s == null || Vector3D.DistanceSquared(s.Centre, centre) > 1) return double.NaN;
            return s.Height(dir);
        }

        static double HeightmapGround(Vector3D centre, Vector3D dir)
        {
            return SampleHeightmap(SheetLakes.Surf, centre, dir);
        }

        /// <summary>Forget everything (a new session).</summary>
        internal static void Reset() { _pub = null; _key = null; _job = null; _terrainVersion = 0; Array.Clear(_meta, 0, _meta.Length); BedReadDrive.RequestRelease(); }

        /// <summary>The game thread, each frame: keep the masks for the field's plane (lake, key) at its still level (m from the planet's
        /// centre) round the camera at plane point (cx, cy). budgetMs is no longer used (the build is off the thread).</summary>
        internal static void Tick(WaterLake lake, object key, double level, double cx, double cy, double budgetMs = 0)
        {
            if (lake == null || lake.Sheet == null || double.IsNaN(level) || level <= 0) return;
            if (!ReferenceEquals(key, _key)) { _key = key; Array.Clear(_meta, 0, _meta.Length); _pub = null; }
            int terrain = lake.Sheet.TerrainVersion;
            if (terrain != _terrainVersion) { _terrainVersion = terrain; Array.Clear(_meta, 0, _meta.Length); _pub = null; }
            var j = _job;
            if (j != null)
            {
                if (!j.Done) return;
                _job = null;
                if (ReferenceEquals(j.Key, _key) && j.Error == null && !j.NoGround)
                {
                    for (int l = 0; l < GpuWake.Levels; l++)
                    {
                        if (!j.Did[l]) continue;
                        Array.Copy(j.D, l * M * M, _d, l * M * M, M * M); Array.Copy(j.Meta, 4 * l, _meta, 4 * l, 4); Rebuilds++;
                    }
                    _pub = new Mask { D = (float[])_d.Clone(), Meta = (float[])_meta.Clone(), Serial = ++_serial, Key = _key };
                    Note = "built on a worker in " + j.Ms.ToString("0.0") + " ms (" + j.Samples + " heightmap reads)";
                }
                else if (j.Error != null) Note = j.Error;
                else if (j.NoGround) Note = "no heightmap for this water (no planet under it)";
                LastMs = j.Ms;
            }
            var need = new bool[GpuWake.Levels]; bool any = false;
            for (int l = 0; l < GpuWake.Levels; l++)
            {
                double span = GpuWake.N * GpuWake.Dx[l] * Margin;
                if (_meta[4 * l + 3] < 0.5 || Math.Abs(cx - _bx[l]) > span * Move || Math.Abs(cy - _by[l]) > span * Move) { need[l] = true; any = true; }
            }
            if (!any) return;
            bool useMap = UsesHeightmap;
            PlanetSurface surf = useMap ? SheetLakes.Surf : null;
            if (useMap && surf == null) return;
            var nj = new Job { Key = _key };
            var g = lake.Sheet.Grid; var centre = lake.Centre;
            for (int l = 0; l < GpuWake.Levels; l++)
            {
                if (!need[l]) continue;
                double span = GpuWake.N * GpuWake.Dx[l] * Margin;
                nj.Did[l] = true; _bx[l] = cx; _by[l] = cy;
                nj.Meta[4 * l] = (float)(cx - span / 2); nj.Meta[4 * l + 1] = (float)(cy - span / 2); nj.Meta[4 * l + 2] = (float)(span / M); nj.Meta[4 * l + 3] = 1;
            }
            var sheet = lake.Sheet;
            Func<Vector3D, Vector3D, double> ground = useMap ? (Func<Vector3D, Vector3D, double>)((c, d) =>
            {
                var uv = sheet.Grid.UV(d);
                int x = (int)Math.Floor(uv.X), y = (int)Math.Floor(uv.Y), n = sheet.Grid.N;
                return x >= 0 && y >= 0 && x < n && y < n
                    ? sheet.Grid.R0 + sheet.Ground[x + n * y] : SampleHeightmap(surf, c, d);
            }) : Ground;
            Action build = () =>
            {
                try { Build(nj, g, centre, level, ground); }
                catch (Exception ex) { nj.Error = "the build failed: " + ex.Message; }
                nj.Done = true;
            };
            if (Inline) build();
            else if (!BedReadDrive.Post(build, useMap ? surf : null)) return;
            _job = nj;
            if (Inline) Tick(lake, key, level, cx, cy);
        }

        static void Build(Job j, TangentGrid g, Vector3D centre, double level, Func<Vector3D, Vector3D, double> ground)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int l = 0; l < GpuWake.Levels && !j.NoGround; l++)
            {
                if (!j.Did[l]) continue;
                double x0 = j.Meta[4 * l], y0 = j.Meta[4 * l + 1], tex = j.Meta[4 * l + 2];
                for (int k = 0; k < M * M; k++)
                {
                    int i = k % M, jj = k / M;
                    double x = x0 + (i + 0.5) * tex, y = y0 + (jj + 0.5) * tex;
                    double gr = ground(centre, g.Dir(x / g.Cell, y / g.Cell));
                    if (double.IsNaN(gr)) { j.NoGround = true; break; }
                    j.D[l * M * M + k] = (float)Math.Max(-1, level - gr); j.Samples++;
                }
            }
            j.Ms = sw.Elapsed.TotalMilliseconds;
            System.Threading.Interlocked.Add(ref Samples, j.Samples);
        }
    }
}
