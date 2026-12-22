using System;
using VRageMath;

namespace Revale.Tidewright
{
    // One tile builder owns this query. No storage calls at all after the tile-wide negative test.
    // IsRangeModified tests content leaves, not individual voxels, so positive ranges still need sampling.
    internal sealed class SavedVoxelTerrain
    {
        internal delegate bool RangeModified(ref BoundingBoxI bounds);
        internal delegate ContainmentType RangeContainment(ref BoundingBox bounds);
        readonly RangeModified _modified;
        readonly RangeContainment _containment;
        readonly Func<Vector3I, byte> _content;
        readonly Func<bool> _current;
        readonly Vector3D _centre;
        readonly Vector3I _max;
        readonly double _inner, _outer;

        internal SavedVoxelTerrain(Vector3D centreInStorage, Vector3I size, double inner,
            RangeModified modified, Func<Vector3I, byte> content, Func<bool> current,
            RangeContainment containment = null, double outer = double.NaN)
        {
            _centre = centreInStorage;
            _max = size - Vector3I.One;
            _inner = Math.Max(0, inner - 4);
            double storageOuter = Vector3D.Max(centreInStorage, (Vector3D)_max - centreInStorage).Length() + 2;
            _outer = double.IsNaN(outer) ? storageOuter : Math.Min(storageOuter, Math.Max(_inner + 128, outer));
            _modified = modified;
            _containment = containment;
            _content = content;
            _current = current;
        }

        // Conservative bounds for a gnomonic rectangle: the unnormalized components are affine,
        // and the denominator is bounded by the shortest and longest tangent vectors in the rectangle.
        internal bool Affects(HopelessWater.TangentGrid grid, int x, int y, int w, int h)
        {
            return AffectsBand(grid, x, y, w, h, _inner, _outer);
        }

        // Sea tiles only inspect voxels within +/-80 m of the sea level, avoiding 227 km storage-cube frustum
        // widening and preventing inland mountain bases/installations far above sea level from tripping sea blocks.
        internal bool AffectsForMode(HopelessWater.TangentGrid grid, int x, int y, int w, int h, double levelRadius, bool basin)
        {
            if (basin) return AffectsBand(grid, x, y, w, h, _inner, _outer);
            double lo = Math.Max(0, levelRadius - 80), hi = Math.Min(_outer, levelRadius + 80);
            return AffectsBand(grid, x, y, w, h, lo, hi);
        }

        bool AffectsBand(HopelessWater.TangentGrid grid, int x, int y, int w, int h, double nearR, double farR)
        {
            double mid = grid.N * 0.5, u0 = (x - mid) * grid.Cell, u1 = (x + w - mid) * grid.Cell;
            double v0 = (y - mid) * grid.Cell, v1 = (y + h - mid) * grid.Cell;
            Vector3D a = grid.Up * grid.R0 + grid.E1 * u0 + grid.E2 * v0;
            Vector3D du = grid.E1 * (u1 - u0), dv = grid.E2 * (v1 - v0);
            Vector3D lo = Vector3D.Min(Vector3D.Min(a, a + du), Vector3D.Min(a + dv, a + du + dv));
            Vector3D hi = Vector3D.Max(Vector3D.Max(a, a + du), Vector3D.Max(a + dv, a + du + dv));
            double un = Math.Max(0, Math.Max(u0, -u1)), vn = Math.Max(0, Math.Max(v0, -v1));
            double uf = Math.Max(Math.Abs(u0), Math.Abs(u1)), vf = Math.Max(Math.Abs(v0), Math.Abs(v1));
            double near = nearR / Math.Sqrt(grid.R0 * grid.R0 + uf * uf + vf * vf);
            double far = farR / Math.Sqrt(grid.R0 * grid.R0 + un * un + vn * vn);
            return Modified(_centre + Vector3D.Min(lo * near, lo * far), _centre + Vector3D.Max(hi * near, hi * far));
        }

        static readonly double[] ProbeOffsets = { 0.5, 0.05, 0.95 };

        // Also detects uniform carved-empty (Disjoint) or filled-solid (Intersects) octree cells that Keen
        // collapsed into parent MyOctreeNode data, where MyOctreeStorage.IsRangeModified returns false.
        // Probes a 3x3 grid (14.4 m spacing < 16 m octree leaf, 1.6 m edge margin < 2 m fine texel), center first.
        internal bool AffectsCell(HopelessWater.TangentGrid grid, int x, int y, Func<Vector3D, double> procedural, double levelRadius, bool basin)
        {
            return AffectsForMode(grid, x, y, 1, 1, levelRadius, basin)
                || HasCollapsedCell(grid, x, y, procedural, levelRadius, basin, false);
        }

        internal bool HasCollapsedRegion(HopelessWater.TangentGrid grid, int x, int y, int w, int h,
            Func<Vector3D, double> procedural, double levelRadius, bool basin)
        {
            if (_containment == null || w <= 0 || h <= 0) return false;
            int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
            int x1 = Math.Min(grid.N - 1, x + w - 1), y1 = Math.Min(grid.N - 1, y + h - 1);
            int xm = (x0 + x1) / 2, ym = (y0 + y1) / 2;
            // Single-point strict probes (center + 4 corners) keep 500x500 full ocean tiles fast while
            // catching large collapsed excavations whose transition walls sit outside the block window.
            return HasCollapsedPoint(grid, xm + 0.5, ym + 0.5, procedural, levelRadius, basin, true)
                || HasCollapsedPoint(grid, x0 + 0.5, y0 + 0.5, procedural, levelRadius, basin, true)
                || HasCollapsedPoint(grid, x1 + 0.5, y0 + 0.5, procedural, levelRadius, basin, true)
                || HasCollapsedPoint(grid, x0 + 0.5, y1 + 0.5, procedural, levelRadius, basin, true)
                || HasCollapsedPoint(grid, x1 + 0.5, y1 + 0.5, procedural, levelRadius, basin, true);
        }

        internal bool HasCollapsedCell(HopelessWater.TangentGrid grid, int x, int y, Func<Vector3D, double> procedural, double levelRadius, bool basin, bool strictBlockGate)
        {
            if (_containment == null) return false;
            for (int oy = 0; oy < ProbeOffsets.Length; oy++)
            {
                for (int ox = 0; ox < ProbeOffsets.Length; ox++)
                {
                    // Only verify shallow Intersects fills with a voxel Read at the cell center (0.5, 0.5),
                    // avoiding 9x ReadRange calls on untouched shallow ocean cells inside edited 8x8 blocks.
                    bool center = ox == 0 && oy == 0;
                    if (HasCollapsedPoint(grid, x + ProbeOffsets[ox], y + ProbeOffsets[oy], procedural, levelRadius, basin, strictBlockGate, verifyShallowFill: center, allowShallowFill: center))
                        return true;
                }
            }
            return false;
        }

        bool HasCollapsedPoint(HopelessWater.TangentGrid grid, double u, double v, Func<Vector3D, double> procedural, double levelRadius, bool basin, bool strictBlockGate, bool verifyShallowFill = false, bool allowShallowFill = true)
        {
            Vector3D dir = grid.Dir(u, v);
            double h = procedural(dir);
            double step = RadialStep(dir);
            Vector3D delta = dir * step;
            int end = (int)Math.Ceiling(_outer / step);
            if (!basin)
            {
                int levelIdx = (int)Math.Floor(levelRadius / step);
                return CollapsedEditAt(delta, levelIdx, h, levelRadius, strictBlockGate, verifyShallowFill, allowShallowFill);
            }
            int nominal = (int)Math.Floor(h / step);
            return CollapsedEditAt(delta, Math.Max(0, nominal - 4), h, h - 4, strictBlockGate, verifyShallowFill, allowShallowFill)
                || CollapsedEditAt(delta, Math.Min(end, nominal + 3), h, h + 3, strictBlockGate, verifyShallowFill, allowShallowFill);
        }

        internal double HeightAtLevel(Vector3D dir, double procedural, double levelRadius)
        {
            if (!_current()) throw new OperationCanceledException();
            double step = RadialStep(dir);
            Vector3D delta = dir * step;
            int levelIdx = (int)Math.Floor(levelRadius / step);
            int end = (int)Math.Ceiling(_outer / step);
            int lo = Math.Max(0, levelIdx - 4), hi = Math.Min(end, levelIdx + 4);
            bool mod = ModifiedSegment(delta, lo, hi);
            if (!mod && !CollapsedEditAt(delta, levelIdx, procedural, levelRadius, false, verifyShallowFill: true))
                return procedural;

            byte atLevel = Read(delta, levelIdx);
            if (atLevel > 127)
            {
                // The crossing can be below the fractional part of levelIdx, but the level voxel owns the classification.
                return Math.Max(levelRadius, HeightAboveSolid(delta, levelIdx, step, atLevel, 36));
            }
            // If procedural was already wet and no modified leaves exist near sea level, confirming air at
            // levelIdx means no collapsed solid fill exists -- keep procedural depth without scanning down.
            if (!mod && procedural < levelRadius)
                return procedural;

            byte above = atLevel;
            for (int distance = 1; distance <= 64; distance++)
            {
                if ((distance & 31) == 0 && !_current()) throw new OperationCanceledException();
                int i = levelIdx - distance;
                byte below = Read(delta, i);
                if (below > 127) return Cross(i, step, below, above);
                above = below;
            }
            return (levelIdx - 64) * step;
        }

        static double RadialStep(Vector3D dir) =>
            1 / Math.Max(Math.Abs(dir.X), Math.Max(Math.Abs(dir.Y), Math.Abs(dir.Z)));

        double HeightAboveSolid(Vector3D delta, int start, double step, byte below, int limit)
        {
            for (int distance = 1; distance <= limit; distance++)
            {
                if ((distance & 31) == 0 && !_current()) throw new OperationCanceledException();
                int i = start + distance;
                byte above = Read(delta, i);
                if (above <= 127) return Cross(i - 1, step, below, above);
                below = above;
            }
            return (start + limit) * step; // last known solid radius, not an interpolated boundary
        }

        internal double Height(Vector3D dir, double procedural)
        {
            if (!_current()) throw new OperationCanceledException();
            double step = RadialStep(dir);
            Vector3D delta = dir * step;
            int nominal = (int)Math.Floor(procedural / step);
            int surfaceTop = nominal + 3;
            int end = (int)Math.Ceiling(_outer / step);
            int added = HighestAdded(delta, surfaceTop + 1, end);
            if (added >= 0)
            {
                byte outside = Read(delta, added + 1);
                return outside <= 127 ? Cross(added, step, Read(delta, added), outside)
                    : HeightAboveSolid(delta, added + 1, step, outside, 16);
            }

            // An unedited shell still has the exact procedural radius. If it was cut through,
            // keep descending in LOD-0 batches, not in a fixed band about the water level.
            int lo = Math.Max(0, nominal - 3);
            if (!ModifiedSegment(delta, lo, surfaceTop)
                && !CollapsedEditAt(delta, Math.Max(0, nominal - 3), procedural, procedural - 3, false)
                && !CollapsedEditAt(delta, Math.Min(end, nominal + 3), procedural, procedural + 3, false, verifyShallowFill: true))
                return procedural;
            byte above = Read(delta, surfaceTop + 1);
            if (above > 127) return HeightAboveSolid(delta, surfaceTop + 1, step, above, 16);
            for (int i = surfaceTop; i >= 0; i--)
            {
                if ((i & 31) == 0 && !_current()) throw new OperationCanceledException();
                byte below = Read(delta, i);
                if (below > 127) return Cross(i, step, below, above);
                above = below;
            }
            return 0;
        }

        int HighestAdded(Vector3D delta, int lo, int hi)
        {
            if (hi < lo || !ModifiedSegment(delta, lo, hi)) return -1;
            if (!_current()) throw new OperationCanceledException();
            if (hi - lo < 8)
            {
                for (int i = hi; i >= lo; i--) if (Read(delta, i) > 127) return i;
                return -1;
            }
            int mid = lo + (hi - lo) / 2;
            int found = HighestAdded(delta, mid + 1, hi);
            return found >= 0 ? found : HighestAdded(delta, lo, mid);
        }

        static double Cross(int i, double step, byte below, byte above) =>
            (i + (below - 127.5) / (below - above)) * step;

        byte Read(Vector3D delta, int i)
        {
            Vector3I p = Vector3I.Round(_centre + delta * i);
            return p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X <= _max.X && p.Y <= _max.Y && p.Z <= _max.Z
                ? _content(p) : (byte)0;
        }

        bool ModifiedSegment(Vector3D delta, int lo, int hi)
        {
            if (hi < lo) return false;
            Vector3D a = _centre + delta * lo, b = _centre + delta * hi;
            return Modified(Vector3D.Min(a, b), Vector3D.Max(a, b));
        }

        // SE 1.211 MyOctreeStorage.Intersect treats box.Max as inclusive (IsInsideInclusiveEnd after Vector3.Ceiling),
        // returns Disjoint for collapsed uniform-0 (carved empty) nodes, and returns Intersects (not Contains) for
        // collapsed uniform-255 (filled solid) nodes. A 0-size box [p, p] queries strictly voxel p without spilling
        // across 16^3 octree boundaries or down into shallow carved seabeds.
        // SE 1.211 MyPlanetShapeProvider.IntersectBoundingBoxInternal (line 835) subtracts m_detailScale (up to ~40-60 m)
        // from query.Min.Z, so untouched shallow ocean (< ~96 m deep) returns Intersects instead of Disjoint!
        // Therefore:
        //  - strictMargin (tile/block gates, only when IsRangeModified is false across the 384 m padded block):
        //    require +3 m margin on Disjoint carves (guards heightmap-vs-voxel rounding on untouched beaches) and
        //    -96 m margin on Intersects fills (clears m_detailScale on untouched shallow ocean across a 16 km tile).
        //  - verifyShallowFill (AffectsCell inside an already-edited 8x8 block): confirm Intersects fills within 96 m
        //    with a single cached Read(delta, idx) > 127 so untouched shallow ocean cells don't trigger 256 fine reads.
        bool CollapsedEditAt(Vector3D delta, int idx, double procedural, double referenceLevel, bool strictMargin, bool verifyShallowFill = false, bool allowShallowFill = true)
        {
            if (_containment == null) return false;
            if (procedural >= referenceLevel)
            {
                if (strictMargin && procedural <= referenceLevel + 3.0) return false;
                Vector3I p = Vector3I.Round(_centre + delta * idx);
                if (p.X < 0 || p.Y < 0 || p.Z < 0 || p.X > _max.X || p.Y > _max.Y || p.Z > _max.Z) return false;
                var v = new Vector3(p.X, p.Y, p.Z);
                var box = new BoundingBox(v, v);
                return _containment(ref box) == ContainmentType.Disjoint;
            }
            if ((strictMargin || !allowShallowFill) && procedural >= referenceLevel - 96.0) return false;
            {
                Vector3I p = Vector3I.Round(_centre + delta * idx);
                if (p.X < 0 || p.Y < 0 || p.Z < 0 || p.X > _max.X || p.Y > _max.Y || p.Z > _max.Z) return false;
                var v = new Vector3(p.X, p.Y, p.Z);
                var box = new BoundingBox(v, v);
                ContainmentType ct = _containment(ref box);
                if (ct == ContainmentType.Disjoint) return false;
                if (ct == ContainmentType.Contains) return true;
                if (verifyShallowFill && procedural >= referenceLevel - 96.0)
                    return Read(delta, idx) > 127;
                return true;
            }
        }

        bool Modified(Vector3D lo, Vector3D hi)
        {
            var min = Vector3I.Max(Vector3I.Round(lo), Vector3I.Zero);
            var max = Vector3I.Min(Vector3I.Round(hi), _max);
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) return false;
            var bounds = new BoundingBoxI(min, max);
            return _modified(ref bounds);
        }
    }
}
