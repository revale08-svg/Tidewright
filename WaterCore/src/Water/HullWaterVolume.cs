using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace HopelessWater
{
    // Cells reachable from the sea are flooded at the lowest opening along a path.
    // An open deck excludes water until a crest reaches the gunwale or a lower breach.
    internal sealed class HullWaterVolume
    {
        const long MaxScan = 262144;
        readonly HashSet<Vector3I> _next = new HashSet<Vector3I>();
        HashSet<Vector3I> _solid = new HashSet<Vector3I>();
        Vector3I _up;
        Layout _layout = Layout.Empty;
        readonly HashSet<Vector3I> _dryScratch = new HashSet<Vector3I>();
        readonly Dictionary<Vector3I, bool> _visitedScratch = new Dictionary<Vector3I, bool>();
        // The block-list walk is the cost. It is redone when the block count changes, and otherwise at this low cadence (a weld or a
        // grind that swaps one block for another, a door, a damaged block's integrity all change a barrier without changing the count).
        internal const double TopologyRefreshSeconds = 0.5;
        IMyCubeGrid _topoGrid; int _topoCount = -1; long _topoAt; bool _topoValid;
        internal int Scans;       // block-list walks done (tests, telemetry)

        internal sealed class Layout
        {
            public static readonly Layout Empty = new Layout();
            public Vector3I Origin, Span, Up;
            public int[] Spill, Outlet;
            public readonly List<Vector3I> Air = new List<Vector3I>();
            public readonly List<Vector3I> Deck = new List<Vector3I>();

            internal bool TryOpening(Vector3I p, out Vector3I gate, out bool closed)
            {
                gate = p; closed = false;
                var q = ToLayers(p, Up) - Origin;
                if (Spill == null || q.X < 0 || q.Y < 0 || q.Z < 0 ||
                    q.X >= Span.X || q.Y >= Span.Y || q.Z >= Span.Z) return false;
                int i = (q.Y * Span.Z + q.Z) * Span.X + q.X;
                if (Spill[i] < 0) return false;
                closed = Spill[i] == Span.Y;
                if (!closed)
                {
                    int k = Outlet[i];
                    gate = FromLayers(new Vector3I(k % Span.X, k / (Span.X * Span.Z),
                        (k / Span.X) % Span.Z) + Origin, Up);
                }
                return true;
            }
        }
        readonly List<IMySlimBlock> _blocks = new List<IMySlimBlock>();

        internal IReadOnlyList<IMySlimBlock> Blocks { get { return _blocks; } }

        internal Layout Topology(IMyCubeGrid grid, Vector3D up, int limit)
        {
            var axis = LocalUp(grid.WorldMatrix, up);
            long stamp = System.Diagnostics.Stopwatch.GetTimestamp();
            var mg = grid as Sandbox.Game.Entities.MyCubeGrid;
            int count = mg != null ? mg.BlocksCount : -1;      // -1: no count to go by, so the walk is never skipped
            if (_topoValid && count >= 0 && ReferenceEquals(_topoGrid, grid) && count == _topoCount &&
                (stamp - _topoAt) * 1.0 / System.Diagnostics.Stopwatch.Frequency < TopologyRefreshSeconds)
            {
                if (_up != axis) { _layout = Analyse(_solid, axis, limit); _up = axis; }     // only the grid's turn: same cells, new up
                return _layout;
            }
            _next.Clear();
            _blocks.Clear();
            grid.GetBlocks(_blocks);
            Scans++;
            foreach (var block in _blocks)
            {
                if (!IsBarrier(block)) continue;
                for (int x = block.Min.X; x <= block.Max.X; x++)
                    for (int y = block.Min.Y; y <= block.Max.Y; y++)
                        for (int z = block.Min.Z; z <= block.Max.Z; z++)
                            _next.Add(new Vector3I(x, y, z));
            }
            if (_up != axis || !_solid.SetEquals(_next))
            {
                _layout = Analyse(_next, axis, limit);
                _solid.Clear();
                _solid.UnionWith(_next);
                _up = axis;
            }
            _topoGrid = grid; _topoCount = count; _topoAt = stamp; _topoValid = true;
            return _layout;
        }

        static bool IsBarrier(IMySlimBlock block)
        {
            var def = block.BlockDefinition as MyCubeBlockDefinition;
            var door = block.FatBlock as IMyDoor;
            return def != null && def.HasPhysics && block.BuildLevelRatio >= def.CriticalIntegrityRatio &&
                (door != null ? door.OpenRatio <= 0.05f : def.IsAirTight != false);
        }

        // Keep the inboard side of floors and deckhouse walls dark. A solid cell
        // with an exposed neighbour along the waterline still uses model depth.
        internal Vector3I[] VisualCells(IMyCubeGrid grid, WaterSample water, int limit)
        {
            var layout = Topology(grid, water.Up, limit);
            var world = grid.WorldMatrix;
            double size = grid.GridSize;
            var dry = _dryScratch; dry.Clear();
            var gates = _visitedScratch; gates.Clear();
            foreach (var p in layout.Air)
                if (DryAtOpening(layout, p, water, world, size, gates)) dry.Add(p);
            foreach (var p in layout.Deck)
                if (dry.Contains(p - layout.Up)) dry.Add(p);

            Vector3I side1 = layout.Up.X != 0 ? Vector3I.UnitY : Vector3I.UnitX;
            Vector3I side2 = layout.Up.Z != 0 ? Vector3I.UnitY : Vector3I.UnitZ;
            foreach (var p in _solid)
            {
                bool touchesDry = dry.Contains(p + side1) || dry.Contains(p - side1) ||
                    dry.Contains(p + side2) || dry.Contains(p - side2) ||
                    dry.Contains(p + layout.Up) || dry.Contains(p - layout.Up);
                if (!touchesDry || !Inboard(p + side1, dry) || !Inboard(p - side1, dry) ||
                    !Inboard(p + side2, dry) || !Inboard(p - side2, dry) ||
                    !Inboard(p + layout.Up, dry) || !Inboard(p - layout.Up, dry)) continue;
                dry.Add(p);
            }
            if (dry.Count > limit) return Array.Empty<Vector3I>();
            var result = new Vector3I[dry.Count];
            dry.CopyTo(result);
            return result;
        }

        bool Inboard(Vector3I p, HashSet<Vector3I> dry) { return _solid.Contains(p) || dry.Contains(p); }

        static bool DryAtOpening(Layout layout, Vector3I p, WaterSample water, MatrixD world,
            double size, Dictionary<Vector3I, bool> gates)
        {
            Vector3I gate; bool closed;
            if (!layout.TryOpening(p, out gate, out closed)) return false;
            if (closed) return true;
            bool dry;
            if (!gates.TryGetValue(gate, out dry))
            {
                // A crest inside the rail can be taller than the sea at its way
                // in. Use the still level at the sill to decide if it is flooded.
                var sill = ((Vector3D)gate - (Vector3D)layout.Up * 0.5) * size;
                double head = water.DepthOf(Vector3D.Transform(sill, world)) - water.Wave;
                gates.Add(gate, dry = head <= 0);
            }
            return dry;
        }

        internal static Vector3I LocalUp(MatrixD world, Vector3D up)
        {
            double x = Vector3D.Dot(world.Right, up);
            double y = Vector3D.Dot(world.Up, up);
            double z = Vector3D.Dot(world.Backward, up);
            if (Math.Abs(y) >= Math.Max(Math.Abs(x), Math.Abs(z))) return new Vector3I(0, y >= 0 ? 1 : -1, 0);
            return Math.Abs(x) > Math.Abs(z)
                ? new Vector3I(x >= 0 ? 1 : -1, 0, 0)
                : new Vector3I(0, 0, z >= 0 ? 1 : -1);
        }

        static Vector3I ToLayers(Vector3I p, Vector3I up)
        {
            if (up.X != 0) return new Vector3I(p.Y, p.X * up.X, p.Z);
            if (up.Z != 0) return new Vector3I(p.X, p.Z * up.Z, p.Y);
            return new Vector3I(p.X, p.Y * up.Y, p.Z);
        }

        static Vector3I FromLayers(Vector3I p, Vector3I up)
        {
            if (up.X != 0) return new Vector3I(p.Y * up.X, p.X, p.Z);
            if (up.Z != 0) return new Vector3I(p.X, p.Z, p.Y * up.Z);
            return new Vector3I(p.X, p.Y * up.Y, p.Z);
        }

        internal static Vector3I[] Build(HashSet<Vector3I> solids, Vector3I up, int limit)
        {
            return Analyse(solids, up, limit).Air.ToArray();
        }

        internal static Layout Analyse(HashSet<Vector3I> solids, Vector3I up, int limit)
        {
            if (solids.Count == 0 || solids.Count > limit) return Layout.Empty;
            var min = new Vector3I(int.MaxValue);
            var max = new Vector3I(int.MinValue);
            foreach (var p in solids)
            {
                var q = ToLayers(p, up);
                min = Vector3I.Min(min, q);
                max = Vector3I.Max(max, q);
            }
            min -= Vector3I.One;
            max += Vector3I.One;
            var span = max - min + Vector3I.One;
            long count = (long)span.X * span.Y * span.Z;
            if (count > MaxScan || span.Y > 256) return Layout.Empty;

            int width = span.X, rows = span.Y, length = span.Z, area = width * length;
            var spill = new int[(int)count];
            var outlet = new int[spill.Length];
            var result = new Layout { Origin = min, Span = span, Up = up, Spill = spill, Outlet = outlet };
            for (int i = 0; i < spill.Length; i++) spill[i] = rows;
            foreach (var p in solids)
            {
                var q = ToLayers(p, up) - min;
                spill[(q.Y * length + q.Z) * width + q.X] = -1;
            }
            var queue = new Queue<int>[rows];
            for (int y = 0; y < rows; y++) queue[y] = new Queue<int>();
            // The padded boundary is all sea. Seed sides and the bottom at their own height.
            for (int y = 0; y < rows; y++)
                for (int z = 0; z < length; z++)
                    for (int x = 0; x < width; x++)
                        if (y == 0 || z == 0 || z == length - 1 || x == 0 || x == width - 1)
                        {
                            int i = (y * length + z) * width + x;
                            Enter(i, y, i, result, queue);
                        }

            for (int y = 0; y < rows; y++)
            {
                while (queue[y].Count != 0)
                {
                    int i = queue[y].Dequeue();
                    if (spill[i] != y) continue;
                    int layer = i / area, z = (i / width) % length, x = i % width;
                    int gate = outlet[i];
                    if (x > 0) Enter(i - 1, y, gate, result, queue);
                    if (x + 1 < width) Enter(i + 1, y, gate, result, queue);
                    if (z > 0) Enter(i - width, y, gate, result, queue);
                    if (z + 1 < length) Enter(i + width, y, gate, result, queue);
                    if (layer > 0) Enter(i - area, y, gate, result, queue);
                    if (layer + 1 < rows)
                        Enter(i + area, Math.Max(y, layer + 1), layer + 1 > y ? i + area : gate, result, queue);
                }
            }
            for (int y = 1; y + 1 < rows; y++)
                for (int z = 1; z + 1 < length; z++)
                    for (int x = 1; x + 1 < width; x++)
                    {
                        int i = (y * length + z) * width + x;
                        if (spill[i] > y)
                        {
                            if (result.Air.Count >= limit) return Layout.Empty;
                            result.Air.Add(FromLayers(new Vector3I(x, y, z) + min, up));
                        }
                        else if (y > 1 && spill[i] >= 0 && spill[i - area] > y - 1 &&
                            (BetweenSides(spill, i, 1, x, width) || BetweenSides(spill, i, width, z, length)))
                        {
                            // An open deck may have a lower route around the end
                            // of a rail. Protect the cell still between the sides.
                            result.Deck.Add(FromLayers(new Vector3I(x, y, z) + min, up));
                        }
                    }
            return result;
        }

        static bool BetweenSides(int[] spill, int i, int stride, int axis, int length)
        {
            bool low = false;
            for (int k = 1; k <= axis; k++)
                if (spill[i - k * stride] < 0) { low = true; break; }
            if (!low) return false;
            for (int k = 1; k < length - axis; k++)
                if (spill[i + k * stride] < 0) return true;
            return false;
        }

        static void Enter(int i, int level, int gate, Layout layout, Queue<int>[] queue)
        {
            if (layout.Spill[i] <= level) return;
            layout.Spill[i] = level;
            layout.Outlet[i] = gate;
            queue[level].Enqueue(i);
        }
    }
}
