// THE 3D WATER LAYER IN THE GAME (2026-11-13, the back port's game side; Overlord: "continue" after the Cosmos cave film).
// "/hydro cells [metres=48]" lays a box of Cells3D (1 m cells) round where you aim: rock from the planet's own voxels (LOD 0, read through
// the Region's reader, the same one the columns use), and every grid's blocks (ships, stations: a block's cell is solid -- water can fill a
// room). "/hydro cells pour [m^3/s=1]" puts a source at your aim; "/hydro cells stop" stops the sources; "/hydro cells off" removes the box.
// The simulation runs on its own worker thread at 60 steps a second of simulated time, paced to real time; the game thread only copies the
// last surface and draws it with Hydro's own GPU water program (HydroSession.DrawCells3D -> Emit). PROBE: every 10 s a log line with the
// box, the active box, the wet cells, the ledger, the step time (mean and worst), the surface's triangles and how many were drawn.
// Local only for now (single player, or the player's own view on a server: not sent to anyone).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Sandbox.Game.Entities;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using Sandbox.ModAPI;

namespace HopelessHydro
{
    internal static class Cells3DGame
    {
        internal static Cells3D W;
        internal static Region R;
        internal static Vector3D Origin, Up, E1, E2;   // world position of cell (0,0,0)'s corner; the box's axes (Up: the planet's radial at the aim)
        static readonly object _lk = new object();
        static Thread _thr; static volatile bool _run;
        static readonly List<int> _src = new List<int>(); static readonly List<double> _rate = new List<double>();
        // the surface, double-buffered: positions (world), normals, flow (world m/s) per vertex; triangles as vertex triples
        static Vector3D[] _vp = new Vector3D[0]; static Vector3[] _vn = new Vector3[0], _vf = new Vector3[0]; static int[] _ti = new int[0]; static int _nv, _nt;
        // probes
        internal static long Steps, Meshes, DrawnTris, Ms100; static double _msSum, _msMax; static int _msN; static int _lastLog;

        internal static string Cmd(string[] a, Func<Tuple<Vector3D, string>> aim)
        {
            string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "";
            if (sub == "off") { Stop(); return "3D water box removed"; }
            if (sub == "stop") { lock (_lk) { _src.Clear(); _rate.Clear(); } return "3D water sources stopped; the water stays"; }
            if (sub == "" || sub == "status") return Status();
            var ar = aim(); if (ar.Item2 != null) return ar.Item2;
            if (sub == "pour")
            {
                if (W == null) return "no 3D box -- " + Brand.Command + " cells [metres] first";
                double rate = 1; if (a.Length > 2 && !double.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rate)) return "pour rate: a number of m^3/s";
                rate = Math.Max(0.01, Math.Min(50, rate));
                int c = CellAt(ar.Item1, true); if (c < 0) return "your aim is outside the 3D box";
                lock (_lk) { _src.Add(c); _rate.Add(rate); }
                Log.Line("cells3d: source at cell " + Desc(c) + ", " + rate + " m3/s (aim " + ar.Item1 + ")");
                return "pouring " + rate.ToString("0.##") + " m^3/s into the 3D water at " + Desc(c);
            }
            double size = 48; if (sub != "" && !double.TryParse(sub, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out size)) return "usage: " + Brand.Command + " cells [metres=48] | pour [m^3/s=1] | stop | off | status";
            size = Math.Max(16, Math.Min(96, size));
            return Build(ar.Item1, (int)size);
        }

        static string Desc(int c) { int nx = W.NX, ny = W.NY; return "(" + (c % nx) + ", " + (c / nx % ny) + ", " + (c / (nx * ny)) + ")"; }

        static string Build(Vector3D at, int n)
        {
            Stop();
            double i, j; string err; var reg = Plugin.RegionAt(at, out i, out j, out err); if (reg == null) return err;
            var sw = Stopwatch.StartNew();
            Up = Vector3D.Normalize(at - reg.Centre);
            E1 = Vector3D.Normalize(Vector3D.Reject(reg.E1, Up)); E2 = Vector3D.Cross(Up, E1);
            int ny = (int)Math.Round(n * 0.8);
            Origin = at - E1 * (n / 2.0) - E2 * (n / 2.0) - Up * Math.Round(ny * 0.6);
            var w = new Cells3D(n, ny, n, 1.0);
            // the planet's voxels over the box (LOD 0 content, 0..255, iso 127 as Ground.Iso)
            var bb = BoundingBoxD.CreateInvalid();
            for (int k = 0; k < 8; k++) bb.Include(Origin + E1 * ((k & 1) * n) + E2 * (((k >> 1) & 1) * n) + Up * (((k >> 2) & 1) * ny));
            VoxelBlock vb = null; try { vb = reg.Reader != null ? reg.Reader(bb) : null; } catch (Exception e) { Log.Line("cells3d: the voxel read threw: " + e.Message); }
            int rock = 0, block = 0;
            if (vb != null)
                for (int z = 0; z < n; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < n; x++)
                    if (vb.Sample(CellCentre(x, y, z)) >= Ground.Iso) { w.Solid[w.Index(x, y, z)] = true; rock++; }
            // grids: a cell whose centre is in a block is solid
            var ents = new List<VRage.Game.Entity.MyEntity>(); var obb = bb; MyGamePruningStructure.GetTopMostEntitiesInBox(ref obb, ents);
            foreach (var e in ents)
            {
                var g = e as MyCubeGrid; if (g == null) continue;
                for (int z = 0; z < n; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < n; x++)
                {
                    int c = w.Index(x, y, z); if (w.Solid[c]) continue;
                    var p = CellCentre(x, y, z); if (!g.PositionComp.WorldAABB.Contains(p).Equals(ContainmentType.Contains)) continue;
                    if (g.GetCubeBlock(g.WorldToGridInteger(p)) != null) { w.Solid[c] = true; block++; }
                }
            }
            lock (_lk) { W = w; R = reg; _src.Clear(); _rate.Clear(); _nv = _nt = 0; }
            Steps = Meshes = 0; _msSum = _msMax = 0; _msN = 0;
            _run = true; _thr = new Thread(Loop) { IsBackground = true, Name = "Hydro.Cells3D" }; _thr.Start();
            string note = "3D water box " + n + " x " + ny + " x " + n + " m at your aim: " + rock + " rock cells from the voxels" + (vb == null ? " (THE VOXEL READ FAILED: no rock)" : "") + ", " + block + " block cells from " + ents.Count + " entities; built in " + sw.ElapsedMilliseconds + " ms. Now " + Brand.Command + " cells pour [m^3/s]";
            Log.Line("cells3d: " + note + "; origin " + Origin + ", up " + Up);
            return note;
        }

        internal static Vector3D CellCentre(int x, int y, int z) { return Origin + E1 * (x + 0.5) + E2 * (z + 0.5) + Up * (y + 0.5); }

        /// <summary>The cell at a world point; open: the first open cell at or above it.</summary>
        static int CellAt(Vector3D p, bool open)
        {
            var w = W; if (w == null) return -1; var d = p - Origin;
            int x = (int)Math.Floor(Vector3D.Dot(d, E1)), z = (int)Math.Floor(Vector3D.Dot(d, E2)), y = (int)Math.Floor(Vector3D.Dot(d, Up));
            if (x < 0 || z < 0 || x >= w.NX || z >= w.NZ || y < 0 || y >= w.NY) return -1;
            while (open && y < w.NY && w.Solid[w.Index(x, y, z)]) y++;
            return y < w.NY ? w.Index(x, y, z) : -1;
        }

        internal static void Stop() { _run = false; var t = _thr; if (t != null) t.Join(500); _thr = null; lock (_lk) { W = null; _nv = _nt = 0; } }

        static void Loop()
        {
            var clock = Stopwatch.StartNew(); double simT = 0; const double dt = 1.0 / 60;
            try
            {
                while (_run)
                {
                    if (clock.Elapsed.TotalSeconds < simT) { Thread.Sleep(2); continue; }
                    var w = W; if (w == null) break;
                    var sw = Stopwatch.StartNew();
                    lock (_lk) for (int k = 0; k < _src.Count; k++) w.Pour(_src[k], (long)(_rate[k] * dt / w.CellVolume * Cells3D.Full));
                    w.Step(dt); Steps++; simT += dt;
                    if (Steps % 2 == 0) MeshOf(w);
                    double ms = sw.Elapsed.TotalMilliseconds; _msSum += ms; _msN++; if (ms > _msMax) _msMax = ms;
                    if (clock.Elapsed.TotalSeconds - simT > 1) simT = clock.Elapsed.TotalSeconds;   // behind by more than a second: drop it, do not race
                    int now = Environment.TickCount;
                    if (unchecked(now - _lastLog) > 10000) { _lastLog = now; Log.Line("cells3d probe: " + Status()); _msSum = 0; _msN = 0; _msMax = 0; }
                }
            }
            catch (Exception e) { Log.Line("cells3d: the worker threw (the box stops): " + e); _run = false; }
        }

        internal static string Status()
        {
            var w = W; if (w == null) return "no 3D water box (" + Brand.Command + " cells [metres] to make one)";
            int wet = 0; for (int c = 0; c < w.N; c++) if (w.W[c] > 0) wet++;
            return "3D water " + w.NX + "x" + w.NY + "x" + w.NZ + ": active box " + w.BoxCells + " cells, wet " + wet + ", held " + (w.Held * w.CellVolume / Cells3D.Full).ToString("0.0") + " m3, ledger " + w.LedgerError + " ticks, " + _src.Count + " source(s); step " + (_msN > 0 ? _msSum / _msN : 0).ToString("0.00") + " ms mean, " + _msMax.ToString("0.00") + " ms worst, substeps " + w.Substeps + ", fastest " + w.MaxSpeed.ToString("0.0") + " m/s; " + Steps + " steps; surface " + _nt + " triangles, " + DrawnTris + " drawn last frame";
        }

        // ---------------------------------------------------------------- the surface (worker thread): surface nets at half a cell
        static float[] _f; static byte[] _fall; static Vector3D[] _vpW = new Vector3D[0]; static Vector3[] _vnW = new Vector3[0], _vfW = new Vector3[0]; static int[] _tiW = new int[0]; static int[] _vid;

        static void MeshOf(Cells3D w)
        {
            int nx = w.NX * 2, ny = w.NY * 2, nz = w.NZ * 2, n = nx * ny * nz;
            if (_f == null || _f.Length != n) { _f = new float[n]; _vid = new int[n]; }
            Array.Clear(_f, 0, n);
            // the water content at half a cell: resting water fills its cell from the floor; water with air under it (a falling stream) a blob
            for (int z = 0; z < w.NZ; z++) for (int y = 0; y < w.NY; y++) for (int x = 0; x < w.NX; x++)
            {
                int c = w.Index(x, y, z); if (w.W[c] == 0) continue;
                double f = w.Fill(c);
                bool rests = y == 0 || w.Solid[c - w.NX] || w.W[c - w.NX] >= Cells3D.Full;
                for (int j = 0; j < 2; j++)
                {
                    float v = rests ? (float)Math.Max(0, Math.Min(1, f * 2 - j)) : (float)(Math.Min(1, f * 8) * 0.75);
                    for (int dz = 0; dz < 2; dz++) for (int dx = 0; dx < 2; dx++) _f[(2 * x + dx) + nx * ((2 * y + j) + ny * (2 * z + dz))] = v;
                }
            }
            // surface nets: a vertex in each sample cube the 0.5 level crosses (the mean of its crossings), a quad for each crossed edge
            int nv = 0, nt = 0;
            for (int z = 0; z < nz - 1; z++) for (int y = 0; y < ny - 1; y++) for (int x = 0; x < nx - 1; x++)
            {
                int id = x + nx * (y + ny * z); _vid[id] = -1;
                int inside = 0; double sx = 0, sy = 0, sz = 0; int k = 0;
                for (int b = 0; b < 8; b++) if (_f[(x + (b & 1)) + nx * ((y + ((b >> 1) & 1)) + ny * (z + (b >> 2)))] >= 0.5f) inside |= 1 << b;
                if (inside == 0 || inside == 255) continue;
                for (int e = 0; e < 12; e++)
                {
                    int ax = e / 4, o = e % 4, b0, b1;
                    if (ax == 0) { b0 = (o & 1) << 1 | (o >> 1) << 2; b1 = b0 | 1; } else if (ax == 1) { b0 = (o & 1) | (o >> 1) << 2; b1 = b0 | 2; } else { b0 = (o & 1) | (o >> 1) << 1; b1 = b0 | 4; }
                    bool i0 = (inside >> b0 & 1) != 0, i1 = (inside >> b1 & 1) != 0; if (i0 == i1) continue;
                    float f0 = _f[(x + (b0 & 1)) + nx * ((y + (b0 >> 1 & 1)) + ny * (z + (b0 >> 2)))], f1 = _f[(x + (b1 & 1)) + nx * ((y + (b1 >> 1 & 1)) + ny * (z + (b1 >> 2)))];
                    double t = (0.5 - f0) / (f1 - f0 + 1e-9);
                    sx += (b0 & 1) + (((b1 & 1) - (b0 & 1)) * t); sy += (b0 >> 1 & 1) + (((b1 >> 1 & 1) - (b0 >> 1 & 1)) * t); sz += (b0 >> 2) + (((b1 >> 2) - (b0 >> 2)) * t); k++;
                }
                if (nv >= _vpW.Length) { Array.Resize(ref _vpW, nv * 2 + 1024); Array.Resize(ref _vnW, nv * 2 + 1024); Array.Resize(ref _vfW, nv * 2 + 1024); }
                double px = (x + sx / k + 0.5) * 0.5, py = (y + sy / k + 0.5) * 0.5, pz = (z + sz / k + 0.5) * 0.5;   // cell units
                _vpW[nv] = Origin + E1 * px + E2 * pz + Up * py;
                // normal: minus the content's gradient (the water's outward side)
                double gx = G(x + 1, y, z, nx, ny, nz) - G(x - 1, y, z, nx, ny, nz), gy = G(x, y + 1, z, nx, ny, nz) - G(x, y - 1, z, nx, ny, nz), gz = G(x, y, z + 1, nx, ny, nz) - G(x, y, z - 1, nx, ny, nz);
                var nrm = -(E1 * gx + Up * gy + E2 * gz); if (nrm.LengthSquared() < 1e-12) nrm = Up; _vnW[nv] = (Vector3)Vector3D.Normalize(nrm);
                double fx, fy, fz; int cx = Math.Min(w.NX - 1, (int)px), cy = Math.Min(w.NY - 1, (int)py), cz = Math.Min(w.NZ - 1, (int)pz); w.Flow(cx, cy, cz, out fx, out fy, out fz);
                _vfW[nv] = (Vector3)(E1 * fx + Up * fy + E2 * fz);
                _vid[id] = nv++;
            }
            for (int z = 1; z < nz - 1; z++) for (int y = 1; y < ny - 1; y++) for (int x = 1; x < nx - 1; x++)
            {
                bool a0 = _f[x + nx * (y + ny * z)] >= 0.5f;
                for (int ax = 0; ax < 3; ax++)
                {
                    int x1 = x + (ax == 0 ? 1 : 0), y1 = y + (ax == 1 ? 1 : 0), z1 = z + (ax == 2 ? 1 : 0);
                    if (x1 >= nx || y1 >= ny || z1 >= nz) continue;
                    bool a1 = _f[x1 + nx * (y1 + ny * z1)] >= 0.5f; if (a0 == a1) continue;
                    // the four sample cubes round this edge
                    int c0, c1, c2, c3;
                    if (ax == 0) { c0 = Id(x, y - 1, z - 1, nx, ny); c1 = Id(x, y, z - 1, nx, ny); c2 = Id(x, y, z, nx, ny); c3 = Id(x, y - 1, z, nx, ny); }
                    else if (ax == 1) { c0 = Id(x - 1, y, z - 1, nx, ny); c1 = Id(x - 1, y, z, nx, ny); c2 = Id(x, y, z, nx, ny); c3 = Id(x, y, z - 1, nx, ny); }
                    else { c0 = Id(x - 1, y - 1, z, nx, ny); c1 = Id(x, y - 1, z, nx, ny); c2 = Id(x, y, z, nx, ny); c3 = Id(x - 1, y, z, nx, ny); }
                    int v0 = _vid[c0], v1 = _vid[c1], v2 = _vid[c2], v3 = _vid[c3]; if (v0 < 0 || v1 < 0 || v2 < 0 || v3 < 0) continue;
                    if (nt * 3 + 6 > _tiW.Length) Array.Resize(ref _tiW, _tiW.Length * 2 + 6144);
                    if (a0) { _tiW[3 * nt] = v0; _tiW[3 * nt + 1] = v1; _tiW[3 * nt + 2] = v2; _tiW[3 * nt + 3] = v0; _tiW[3 * nt + 4] = v2; _tiW[3 * nt + 5] = v3; }
                    else { _tiW[3 * nt] = v0; _tiW[3 * nt + 1] = v2; _tiW[3 * nt + 2] = v1; _tiW[3 * nt + 3] = v0; _tiW[3 * nt + 4] = v3; _tiW[3 * nt + 5] = v2; }
                    nt += 2;
                }
            }
            lock (_lk)
            {
                var a = _vp; _vp = _vpW; _vpW = a; var b = _vn; _vn = _vnW; _vnW = b; var c = _vf; _vf = _vfW; _vfW = c; var d = _ti; _ti = _tiW; _tiW = d;
                _nv = nv; _nt = nt;
                if (_vpW.Length < _vp.Length) { _vpW = new Vector3D[_vp.Length]; _vnW = new Vector3[_vp.Length]; _vfW = new Vector3[_vp.Length]; }
                if (_tiW.Length < _ti.Length) _tiW = new int[_ti.Length];
            }
            Meshes++;
        }
        static int Id(int x, int y, int z, int nx, int ny) { return x + nx * (y + ny * z); }
        static double G(int x, int y, int z, int nx, int ny, int nz)
        {
            if (x < 0 || y < 0 || z < 0 || x >= nx || y >= ny || z >= nz) return 0;
            return _f[x + nx * (y + ny * z)];
        }

        /// <summary>Game thread: hand each surface triangle to the drawer (HydroSession's Emit). Returns the triangles drawn.</summary>
        internal static int Draw(Action<Vector3D, Vector3D, Vector3D, Vector3, Vector3, Vector3, Vector3, Vector3, Vector3> tri, int budget)
        {
            int drawn = 0;
            lock (_lk)
            {
                if (W == null) { DrawnTris = 0; return 0; }
                for (int t = 0; t < _nt && drawn < budget; t++)
                {
                    int a = _ti[3 * t], b = _ti[3 * t + 1], c = _ti[3 * t + 2];
                    tri(_vp[a], _vp[b], _vp[c], _vn[a], _vn[b], _vn[c], _vf[a], _vf[b], _vf[c]); drawn++;
                }
            }
            DrawnTris = drawn; return drawn;
        }
    }
}
