using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWater
{
    // Pure shoreline geometry. Storage reads and publication belong to SheetLakes.
    internal static class VoxelShorePatch
    {
        internal sealed class PatchResult
        {
            internal SheetLake Source;
            internal HashSet<long> FineWet, FineRing, FineTuck;
            internal int[] FineBlock;
            internal ushort[] FineAtlas;
            internal bool[] Wet, Ring, Band, Cross;
            internal float[] Ground;
            internal int FineBlocks, WetCells, ChangedCount;
            internal ShoreWaveField PrebuiltShore;
            internal byte[] GpuGroundBytes, GpuWetBytes, GpuFineIdxBytes, GpuFineAtlasBytes, GpuShoreBytes;
            internal int GpuFineW, GpuFineRows, GpuGroundIceVersion;
        }

        static double ContentAt(Vector3D world, Vector3D corner, Vector3I min, Vector3I size, byte[] content)
        {
            Vector3D p = world - corner - (Vector3D)min;
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y), z = (int)Math.Round(p.Z);
            if (x < 0 || y < 0 || z < 0 || x >= size.X || y >= size.Y || z >= size.Z) return double.NaN;
            return content[x + size.X * (y + size.Y * z)];
        }

        internal static bool SampleColumnNearLevel(Vector3I min, Vector3I size, Vector3D corner, byte[] content,
            Vector3D planetCentre, Vector3D dir, double levelRadius, out double groundRadius)
        {
            groundRadius = double.NaN;
            if (content == null || (long)size.X * size.Y * size.Z > content.Length || size.X <= 0 || size.Y <= 0 || size.Z <= 0) return false;
            double at = ContentAt(planetCentre + dir * levelRadius, corner, min, size, content);
            if (double.IsNaN(at)) return false;
            bool solid = at > 127;
            double end = solid ? 6.0 : -12.0;
            double prevR = levelRadius, prev = at;
            for (double step = solid ? 0.5 : -0.5; solid ? step <= end : step >= end; step += solid ? 0.5 : -0.5)
            {
                double r = levelRadius + step;
                double next = ContentAt(planetCentre + dir * r, corner, min, size, content);
                if (double.IsNaN(next)) return false;
                if ((next > 127) != solid)
                {
                    double denom = next - prev;
                    groundRadius = Math.Abs(denom) < 1e-6 ? r : prevR + (r - prevR) * ((127.5 - prev) / denom);
                    return true;
                }
                prevR = r; prev = next;
            }
            groundRadius = levelRadius + end;
            return true;
        }

        internal static bool ApplyVoxelHeights(SheetLake L, int cellMinX, int cellMaxX, int cellMinY, int cellMaxY,
            Func<int, int, float> sampleFineGroundRelLevel, out PatchResult result)
        {
            result = null;
            if (L == null || L.Grid == null || L.Wet == null || L.Ground == null || sampleFineGroundRelLevel == null) return false;
            int n = L.Grid.N, sub = Math.Max(1, L.Sub), fn = n * sub;
            int x0 = Math.Max(0, cellMinX), x1 = Math.Min(n - 1, cellMaxX);
            int y0 = Math.Max(0, cellMinY), y1 = Math.Min(n - 1, cellMaxY);
            if (x0 > x1 || y0 > y1 || (long)(x1 - x0 + 1) * (y1 - y0 + 1) * sub * sub > 262144) return false;
            var edits = new Dictionary<long, float>();
            var nextWet = L.FineWet == null ? new HashSet<long>() : new HashSet<long>(L.FineWet);
            // Open-water cells (Wet && !Band) don't pre-populate FineWet; seed their sub-samples before applying local rock edits
            // so placing a single rock/pier into deep water never dries out the entire unedited 32 m cell.
            for (int cy = y0; cy <= y1; cy++)
                for (int cx = x0; cx <= x1; cx++)
                {
                    int c = cx + n * cy;
                    if (L.Wet[c] && (L.Band == null || !L.Band[c]))
                        for (int fy = 0; fy < sub; fy++)
                            for (int fx = 0; fx < sub; fx++)
                                nextWet.Add(cx * sub + fx + (long)fn * (cy * sub + fy));
                }
            for (int y = y0 * sub; y < (y1 + 1) * sub; y++)
                for (int x = x0 * sub; x < (x1 + 1) * sub; x++)
                {
                    float h = sampleFineGroundRelLevel(x, y);
                    if (float.IsNaN(h)) continue;
                    long fk = x + (long)fn * y;
                    edits[fk] = h;
                    if (h >= 0) nextWet.Remove(fk);
                }
            if (edits.Count == 0) return false;
            var queue = new Queue<long>();
            foreach (var e in edits)
            {
                if (e.Value >= 0) continue;
                int x = (int)(e.Key % fn), y = (int)(e.Key / fn);
                bool seed = nextWet.Contains(e.Key);
                for (int dy = -1; dy <= 1 && !seed; dy++) for (int dx = -1; dx <= 1 && !seed; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= fn || ny >= fn) continue;
                    long nk = nx + (long)fn * ny;
                    if (nextWet.Contains(nk)) seed = true;
                    else if (!edits.ContainsKey(nk) && L.Wet[nx / sub + n * (ny / sub)]) seed = true;
                }
                if (seed && nextWet.Add(e.Key)) queue.Enqueue(e.Key);
            }
            while (queue.Count > 0)
            {
                long fk = queue.Dequeue(); int x = (int)(fk % fn), y = (int)(fk / fn);
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= fn || ny >= fn) continue;
                    long nk = nx + (long)fn * ny; float h;
                    if (edits.TryGetValue(nk, out h) && h < 0 && nextWet.Add(nk)) queue.Enqueue(nk);
                }
            }
            var nextTuck = L.FineTuck == null ? new HashSet<long>() : new HashSet<long>(L.FineTuck);
            Func<int, int, bool> fineNearWet = (fx, fy) =>
            {
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = fx + dx, ny = fy + dy;
                    if (nx < 0 || ny < 0 || nx >= fn || ny >= fn) continue;
                    long nk = nx + (long)fn * ny;
                    if (nextWet.Contains(nk) || (!edits.ContainsKey(nk) && L.Wet[nx / sub + n * (ny / sub)])) return true;
                }
                return false;
            };
            var tuckDirtyCells = new HashSet<int>();
            foreach (var e in edits)
            {
                int fx = (int)(e.Key % fn), fy = (int)(e.Key / fn);
                if (e.Value < 0f || e.Value >= 2.5f)
                {
                    if (nextTuck.Remove(e.Key)) tuckDirtyCells.Add(fx / sub + n * (fy / sub));
                    continue;
                }
                if (fineNearWet(fx, fy)) { if (nextTuck.Add(e.Key)) tuckDirtyCells.Add(fx / sub + n * (fy / sub)); }
                else if (nextTuck.Remove(e.Key)) tuckDirtyCells.Add(fx / sub + n * (fy / sub));
            }
            // Prune any existing unedited tuck points bordering the edited patch whose last adjacent wet fine sample dried out.
            int fxLo = Math.Max(0, x0 * sub - 1), fxHi = Math.Min(fn - 1, (x1 + 1) * sub);
            int fyLo = Math.Max(0, y0 * sub - 1), fyHi = Math.Min(fn - 1, (y1 + 1) * sub);
            for (int fy = fyLo; fy <= fyHi; fy++) for (int fx = fxLo; fx <= fxHi; fx++)
            {
                long fk = fx + (long)fn * fy;
                if (!nextTuck.Contains(fk) || edits.ContainsKey(fk)) continue;
                if (!fineNearWet(fx, fy)) { nextTuck.Remove(fk); tuckDirtyCells.Add(fx / sub + n * (fy / sub)); }
            }
            var r = new PatchResult {
                FineWet = nextWet, FineRing = L.FineRing == null ? new HashSet<long>() : new HashSet<long>(L.FineRing),
                FineTuck = nextTuck, Source = L,
                FineBlock = L.FineBlock == null ? new int[n * n] : (int[])L.FineBlock.Clone(),
                FineAtlas = L.FineAtlas == null ? null : (ushort[])L.FineAtlas.Clone(),
                Wet = (bool[])L.Wet.Clone(), Ring = L.Ring == null ? new bool[n * n] : (bool[])L.Ring.Clone(),
                Band = L.Band == null ? new bool[n * n] : (bool[])L.Band.Clone(),
                Cross = L.Cross == null ? new bool[n * n] : (bool[])L.Cross.Clone(),
                Ground = (float[])L.Ground.Clone(), FineBlocks = L.FineBlocks
            };
            int width = GpuData.FineRow * sub;
            // Pre-allocate any new FineBlocks in a single resize and pre-fill each new block with the cell's coarse ground height
            // so unedited sub-texels of a newly entered dry border cell keep their real positive height instead of defaulting to 0.
            var newCells = new List<int>();
            foreach (var e in edits)
            {
                bool wet = nextWet.Contains(e.Key);
                if (e.Value < 0 && !wet) continue;
                int x = (int)(e.Key % fn), y = (int)(e.Key / fn), c = x / sub + n * (y / sub);
                if (r.FineBlock[c] == 0)
                {
                    if (r.FineBlocks >= GpuData.MaxFineBlocks) continue;
                    r.FineBlock[c] = ++r.FineBlocks;
                    newCells.Add(c);
                }
            }
            if (newCells.Count > 0)
            {
                int need = (((r.FineBlocks - 1) / GpuData.FineRow) + 1) * sub * width;
                if (r.FineAtlas == null) r.FineAtlas = new ushort[need];
                else if (r.FineAtlas.Length < need) Array.Resize(ref r.FineAtlas, need);
                for (int i = 0; i < newCells.Count; i++)
                {
                    int c = newCells[i], block = r.FineBlock[c] - 1;
                    int bx = (block % GpuData.FineRow) * sub, by = (block / GpuData.FineRow) * sub;
                    ushort fill = FftSea.ToHalf(Math.Max(-64f, Math.Min(64f, r.Ground[c] - L.Level)));
                    for (int fy = 0; fy < sub; fy++)
                        for (int fx = 0; fx < sub; fx++)
                            r.FineAtlas[(by + fy) * width + bx + fx] = fill;
                }
            }
            foreach (var e in edits)
            {
                bool wet = nextWet.Contains(e.Key);
                if (e.Value < 0 && !wet) continue; // disconnected excavation is never published as water
                int x = (int)(e.Key % fn), y = (int)(e.Key / fn), c = x / sub + n * (y / sub);
                if (r.FineBlock[c] == 0) continue;
                int block = r.FineBlock[c] - 1;
                int ix = (block % GpuData.FineRow) * sub + x % sub;
                int iy = (block / GpuData.FineRow) * sub + y % sub;
                r.FineAtlas[iy * width + ix] = FftSea.ToHalf(Math.Max(-64f, Math.Min(64f, e.Value)));
                r.Band[c] = true;
                r.ChangedCount++;
            }
            if (r.ChangedCount == 0) return false;
            int cy0 = Math.Max(0, y0 - 1), cy1 = Math.Min(n - 1, y1 + 1);
            int cx0 = Math.Max(0, x0 - 1), cx1 = Math.Min(n - 1, x1 + 1);
            for (int y = cy0; y <= cy1; y++) for (int x = cx0; x <= cx1; x++)
            {
                int c = x + n * y; bool any = false; bool anyTuck = false; bool anyEdit = false; bool anyPublished = false; float low = float.MaxValue;
                for (int fy = 0; fy < sub; fy++) for (int fx = 0; fx < sub; fx++)
                {
                    long fk = x * sub + fx + (long)fn * (y * sub + fy);
                    bool isWet = nextWet.Contains(fk);
                    if (isWet) any = true;
                    if (nextTuck.Contains(fk)) anyTuck = true;
                    float h;
                    if (edits.TryGetValue(fk, out h))
                    {
                        anyEdit = true;
                        if (h >= 0f || isWet) { anyPublished = true; if (h < low) low = h; }
                    }
                    else if (isWet)
                    {
                        float oldRel = r.Ground[c] - L.Level;
                        if (oldRel < low) low = oldRel;
                    }
                }
                if (!anyEdit)
                {
                    if (tuckDirtyCells.Contains(c) && !r.Wet[c]) r.Cross[c] = r.Band[c] && (any || anyTuck);
                    continue;
                }
                r.Wet[c] = any;
                if (anyPublished && low != float.MaxValue) r.Ground[c] = L.Level + low;
                r.Cross[c] = !any && r.Band[c] && ((anyPublished && low < 0f) || anyTuck);
            }
            for (int i = 0; i < r.Wet.Length; i++) if (r.Wet[i]) r.WetCells++;
            // H7: build ShoreWaveField and pack all GPU tile bytes on the worker thread (zero game-thread hitch).
            var stage = new SheetLake
            {
                Grid = L.Grid,
                Level = L.Level,
                Sub = L.Sub,
                ShorePad = L.ShorePad,
                Ice = L.Ice,
                IceVersion = L.IceVersion,
                Wet = r.Wet,
                Ring = r.Ring,
                Band = r.Band,
                Cross = r.Cross,
                Ground = r.Ground,
                FineWet = r.FineWet,
                FineRing = r.FineRing,
                FineTuck = r.FineTuck,
                FineBlock = r.FineBlock,
                FineAtlas = r.FineAtlas,
                FineBlocks = r.FineBlocks,
                WetCells = r.WetCells
            };
            stage.RepackGpuAll();
            r.PrebuiltShore = stage.PrebuiltShore;
            r.GpuShoreBytes = stage.GpuShoreBytes;
            r.GpuGroundBytes = stage.GpuGroundBytes;
            r.GpuWetBytes = stage.GpuWetBytes;
            r.GpuFineIdxBytes = stage.GpuFineIdxBytes;
            r.GpuFineAtlasBytes = stage.GpuFineAtlasBytes;
            r.GpuFineW = stage.GpuFineW;
            r.GpuFineRows = stage.GpuFineRows;
            r.GpuGroundIceVersion = stage.GpuGroundIceVersion;
            result = r;
            return true;
        }

        internal static void ApplyResultOnGameThread(SheetLake lake, PatchResult r)
        {
            if (lake == null || r == null || r.ChangedCount == 0) return;
            lake.FineWet = r.FineWet; lake.FineRing = r.FineRing; lake.FineTuck = r.FineTuck;
            lake.FineBlock = r.FineBlock; lake.FineAtlas = r.FineAtlas; lake.FineBlocks = r.FineBlocks;
            lake.Wet = r.Wet; lake.Ring = r.Ring; lake.Band = r.Band; lake.Cross = r.Cross;
            lake.Ground = r.Ground; lake.WetCells = r.WetCells;
            if (r.GpuGroundBytes != null && r.GpuWetBytes != null)
            {
                lake.PrebuiltShore = r.PrebuiltShore;
                lake.GpuShoreBytes = r.GpuShoreBytes;
                lake.GpuGroundBytes = r.GpuGroundBytes;
                lake.GpuWetBytes = r.GpuWetBytes;
                lake.GpuFineIdxBytes = r.GpuFineIdxBytes;
                lake.GpuFineAtlasBytes = r.GpuFineAtlasBytes;
                lake.GpuFineW = r.GpuFineW;
                lake.GpuFineRows = r.GpuFineRows;
                lake.GpuGroundIceVersion = r.GpuGroundIceVersion;
            }
            else
            {
                lake.PrebuiltShore = null;
                lake.RepackGpuAll();
            }
            lake.TerrainVersion++;
        }
    }
}
