using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using SharpDX.Direct3D11;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;
using DxBuffer = SharpDX.Direct3D11.Buffer;
using static HopelessWater.RoomWallCells;

namespace HopelessWater
{
    // The room topology is built on the game thread. The renderer gets immutable cell
    // lists and the latest transform, so pitched and rolled grids use the same mask.
    internal static class GridWaterMask
    {
        internal const int Slot = 56;
        const int MaxGrids = 16, MaxCells = 65536, HeaderSize = 7;
        const double Reach = 220, RefreshSeconds = 0.25;
        static readonly List<MyCubeGrid> Nearby = new List<MyCubeGrid>();
        static readonly List<MyEntity> NearbyEntities = new List<MyEntity>();
        static readonly List<IMyOxygenRoom> Rooms = new List<IMyOxygenRoom>();
        static readonly Dictionary<long, Vector3I[]> Topology = new Dictionary<long, Vector3I[]>();
        static readonly Dictionary<long, Vector3I[]> AirRooms = new Dictionary<long, Vector3I[]>();
        static readonly Dictionary<long, HullWaterVolume> Hulls = new Dictionary<long, HullWaterVolume>();
        static readonly HashSet<long> Present = new HashSet<long>();
        static readonly List<long> Expired = new List<long>();
        static readonly HashSet<Vector3I> Cells = new HashSet<Vector3I>();
        static readonly HashSet<Vector3I> Walls = new HashSet<Vector3I>();
        static readonly List<Vector3I> AddedRoom = new List<Vector3I>();
        static readonly Vector4[] Upload = new Vector4[1 + (MaxGrids + 1) * HeaderSize + 2 * MaxCells];
        static double _refresh = double.NegativeInfinity;
        static object _session;
        static volatile Frame _frame;
        static DxBuffer _buffer;
        static ShaderResourceView _view;
        static Frame _uploadedFrame;
        static Vector3D _uploadCamera;
        static IntPtr _uploadDevice;

        // Render-thread borrow only. A stale camera or topology must use the room box instead.
        internal static ShaderResourceView BorrowRoomView(Vector3D camera, IntPtr device)
        {
            var frame = _uploadedFrame;
            var view = _view;
            return frame != null && frame.EyeGrid >= 0 && ReferenceEquals(frame, _frame)
                && _uploadCamera == camera && _uploadDevice == device
                && view != null && !view.IsDisposed && view.NativePointer != IntPtr.Zero ? view : null;
        }
        static bool _scanLogged, _uploadLogged;

        internal static void DropDeviceGpu()
        {
            _uploadedFrame = null;
            GpuWater.Drop(ref _view);
            GpuWater.Drop(ref _buffer);
        }

        sealed class Frame
        {
            public readonly List<Grid> Grids = new List<Grid>();
            public int EyeGrid = -1;
        }

        struct Grid
        {
            public MatrixD World;
            public double Size;
            public Vector3I[] Cells, Rooms;
            public Vector3I Min, Max;
        }

        internal static void Update(Vector3D eye, double time)
        {
            try
            {
                var session = MyAPIGateway.Session;
                if (!ReferenceEquals(session, _session) || time < _refresh - RefreshSeconds)
                {
                    _session = session;
                    _refresh = double.NegativeInfinity;
                    Nearby.Clear();
                    Topology.Clear();
                    AirRooms.Clear();
                    Hulls.Clear();
                }
                if (session == null || MyAPIGateway.Entities == null) { _frame = null; return; }
                if (time >= _refresh)
                {
                    _refresh = time + RefreshSeconds;
                    Refresh(eye);
                }

                var frame = new Frame();
                int used = 0;
                foreach (var grid in Nearby)
                {
                    Vector3I[] cells;
                    if (!grid.InScene || grid.Closed || grid.MarkedForClose || !Topology.TryGetValue(grid.EntityId, out cells) ||
                        cells.Length == 0 || cells.Length > MaxCells - used) continue;
                    var world = grid.WorldMatrix;
                    var rooms = AirRooms[grid.EntityId];
                    var cell = grid.WorldToGridInteger(eye);
                    if (frame.EyeGrid < 0 && Array.BinarySearch(rooms, cell, CellOrder.Instance) >= 0)
                        frame.EyeGrid = frame.Grids.Count;
                    var info = new Grid { World = world, Size = grid.GridSize, Cells = cells, Rooms = rooms };
                    // Values are sorted by X, then Y and Z. The Y/Z bounds come from grid topology.
                    info.Min = new Vector3I(cells[0].X, grid.Min.Y, grid.Min.Z);
                    info.Max = new Vector3I(cells[cells.Length - 1].X, grid.Max.Y, grid.Max.Z);
                    frame.Grids.Add(info);
                    used += cells.Length;
                    if (frame.Grids.Count == MaxGrids) break;
                }
                _frame = frame.Grids.Count == 0 ? null : frame;
            }
            catch (Exception ex)
            {
                _frame = null;
                if (!_scanLogged) { _scanLogged = true; Log.Line("grid water mask: room scan failed: " + ex.Message); }
            }
        }

        static void Refresh(Vector3D eye)
        {
            Nearby.Clear();
            Present.Clear();
            var sphere = new BoundingSphereD(eye, Reach);
            NearbyEntities.Clear();
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, NearbyEntities);
            foreach (var e in NearbyEntities)
            {
                var grid = e as MyCubeGrid;
                if (grid != null && grid.InScene && !grid.Closed && !grid.MarkedForClose)
                    Nearby.Add(grid);
            }
            NearbyEntities.Clear();
            Nearby.Sort((a, b) => ((IMyCubeGrid)a).WorldAABB.DistanceSquared(eye).CompareTo(((IMyCubeGrid)b).WorldAABB.DistanceSquared(eye)));
            if (Nearby.Count > MaxGrids) Nearby.RemoveRange(MaxGrids, Nearby.Count - MaxGrids);
            foreach (var grid in Nearby)
            {
                Present.Add(grid.EntityId);
                var api = (IMyCubeGrid)grid;
                var gas = api.GasSystem;
                if (gas != null && gas.IsProcessingData) continue;
                Cells.Clear();
                Rooms.Clear();
                if (gas != null && gas.GetRooms(Rooms))
                {
                    foreach (var room in Rooms)
                    {
                        if (!room.IsAirtight || room.OxygenLevel(grid.GridSize) < HopelessWorlds.DryRoom.Pressure ||
                            !room.Blocks.IsValid) continue;
                        AddRoom(room.Blocks);
                    }
                }
                ExpandRoomWallCells(Cells, Walls, MaxCells - Cells.Count, new GridOccupancy { Grid = api });
                foreach (var seat in api.GetFatBlocks<IMyCockpit>())
                {
                    var block = seat as MyCubeBlock;
                    var definition = block?.BlockDefinition as MyCockpitDefinition;
                    if (definition == null || !definition.IsPressurized || !seat.IsWorking) continue;
                    var slim = seat.SlimBlock;
                    // The block occupies these cells. The exterior cockpit model still depth-tests.
                    for (int x = slim.Min.X; x <= slim.Max.X; x++)
                        for (int y = slim.Min.Y; y <= slim.Max.Y; y++)
                            for (int z = slim.Min.Z; z <= slim.Max.Z; z++)
                                if (Cells.Count < MaxCells) Cells.Add(new Vector3I(x, y, z));
                }
                var air = SortedCells();
                AirRooms[grid.EntityId] = air;

                // Ship hull exclusion is independent of cabin oxygen and takes priority
                // over the extra wall cells if they compete for the mask budget.
                Vector3D centre = api.WorldAABB.Center;
                var water = api.IsStatic || api.Physics == null ? default(WaterSample) : HydroLink.At(centre);
                if (water.Hit && Math.Abs(water.Depth) <= api.WorldAABB.HalfExtents.Length() + 3 &&
                    water.Up.LengthSquared() > 0.5)
                {
                    HullWaterVolume hull;
                    if (!Hulls.TryGetValue(grid.EntityId, out hull))
                        Hulls.Add(grid.EntityId, hull = new HullWaterVolume());
                    var hullCells = hull.VisualCells(api, water, MaxCells);
                    if (hullCells.Length <= MaxCells - Cells.Count)
                        Cells.UnionWith(hullCells);
                }
                else
                {
                    Hulls.Remove(grid.EntityId);
                }
                foreach (var wall in Walls)
                {
                    if (Cells.Count == MaxCells) break;
                    Cells.Add(wall);
                }
                Topology[grid.EntityId] = Cells.Count == air.Length ? air : SortedCells();
            }
            Expired.Clear();
            foreach (var pair in Topology)
                if (!Present.Contains(pair.Key)) Expired.Add(pair.Key);
            foreach (long id in Expired)
            {
                Topology.Remove(id);
                AirRooms.Remove(id);
                Hulls.Remove(id);
            }
        }

        static Vector3I[] SortedCells()
        {
            var cells = new Vector3I[Cells.Count];
            Cells.CopyTo(cells);
            Array.Sort(cells, CellOrder.Instance);
            return cells;
        }

        static void AddRoom(IEnumerable<Vector3I> room)
        {
            // A partially copied room would create a false opening. Omit a room if it
            // exceeds the budget. A subsequent smaller room can still fit.
            AddedRoom.Clear();
            foreach (var cell in room)
            {
                if (Cells.Add(cell)) AddedRoom.Add(cell);
                if (Cells.Count <= MaxCells) continue;
                foreach (var extra in AddedRoom) Cells.Remove(extra);
                break;
            }
        }

        struct GridOccupancy : IWallOccupancy
        {
            internal IMyCubeGrid Grid;
            public BlockSeal At(Vector3I cell)
            {
                var block = Grid.GetCubeBlock(cell);
                if (block == null) return BlockSeal.Empty;
                var definition = block.BlockDefinition as MyCubeBlockDefinition;
                return definition?.IsAirTight == true ? BlockSeal.FullSeal : BlockSeal.Occupied;
            }
        }

        internal sealed class CellOrder : IComparer<Vector3I>
        {
            public static readonly CellOrder Instance = new CellOrder();
            public int Compare(Vector3I a, Vector3I b)
            {
                int cmp = a.X.CompareTo(b.X);
                if (cmp != 0) return cmp;
                cmp = a.Y.CompareTo(b.Y);
                return cmp != 0 ? cmp : a.Z.CompareTo(b.Z);
            }
        }

        internal static bool Contains(Vector3D point)
        {
            var frame = _frame;
            if (frame == null) return false;
            foreach (var grid in frame.Grids)
            {
                var delta = point - grid.World.Translation;
                var local = new Vector3D(Vector3D.Dot(delta, grid.World.Right),
                    Vector3D.Dot(delta, grid.World.Up), Vector3D.Dot(delta, grid.World.Backward)) / grid.Size;
                var cell = Vector3I.Floor(local + 0.5);
                if (cell.X < grid.Min.X || cell.X > grid.Max.X || cell.Y < grid.Min.Y ||
                    cell.Y > grid.Max.Y || cell.Z < grid.Min.Z || cell.Z > grid.Max.Z) continue;
                if (Array.BinarySearch(grid.Cells, cell, CellOrder.Instance) >= 0) return true;
            }
            return false;
        }

        // A player supported by a deck can have their feet exactly on a cell boundary.
        // Sample the body as well as the point where the disturbance would be drawn.
        internal static bool ExcludesCharacter(Vector3D feet, Vector3D up, double depth)
        {
            return Contains(feet + up * 0.5) || Contains(feet + up * depth);
        }

        internal static bool IntersectsFoamPatch(Vector3D a, Vector3D b, Vector3D c, Vector3D d)
        {
            return Contains(a) || Contains(b) || Contains(c) || Contains(d) || Contains((a + c) * 0.5);
        }

        internal static void Bind(DeviceContext context, Device device, Vector3D camera)
        {
            _uploadedFrame = null;
            var frame = _frame;
            if (frame == null || device == null)
            {
                context.PixelShader.SetShaderResource(Slot, null);
                return;
            }
            try
            {
                if (_view != null && (_view.IsDisposed || (_uploadDevice != IntPtr.Zero && _uploadDevice != device.NativePointer)))
                    DropDeviceGpu();
                if (_view == null)
                {
                    _buffer = new DxBuffer(device, new BufferDescription {
                        SizeInBytes = Upload.Length * 16, StructureByteStride = 16, Usage = ResourceUsage.Dynamic,
                        BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write,
                        OptionFlags = ResourceOptionFlags.BufferStructured
                    });
                    _view = new ShaderResourceView(device, _buffer);
                }
                int count = frame.Grids.Count;
                int headers = count + (frame.EyeGrid >= 0 ? 1 : 0);
                int index = 1 + headers * HeaderSize;
                Upload[0] = new Vector4(count, frame.EyeGrid >= 0 ? count : -1, 0, 0);
                for (int i = 0; i < headers; i++)
                {
                    bool room = i == count;
                    var grid = frame.Grids[room ? frame.EyeGrid : i];
                    int header = 1 + i * HeaderSize;
                    var world = grid.World;
                    Upload[header] = new Vector4((Vector3)(world.Translation - camera), (float)(1 / grid.Size));
                    Upload[header + 1] = new Vector4((Vector3)world.Right, 0);
                    Upload[header + 2] = new Vector4((Vector3)world.Up, 0);
                    Upload[header + 3] = new Vector4((Vector3)world.Backward, 0);
                    Upload[header + 4] = new Vector4(grid.Min.X, grid.Min.Y, grid.Min.Z, 0);
                    Upload[header + 5] = new Vector4(grid.Max.X, grid.Max.Y, grid.Max.Z, 0);
                    var cells = room ? grid.Rooms : grid.Cells;
                    Upload[header + 6] = new Vector4(index, cells.Length, 0, 0);
                    foreach (var cell in cells) Upload[index++] = new Vector4(cell.X, cell.Y, cell.Z, 0);
                }
                context.PixelShader.SetShaderResource(Slot, null);
                var mapped = context.MapSubresource(_buffer, 0, MapMode.WriteDiscard, MapFlags.None);
                try { SharpDX.Utilities.Write(mapped.DataPointer, Upload, 0, index); }
                finally { context.UnmapSubresource(_buffer, 0); }
                context.PixelShader.SetShaderResource(Slot, _view);
                _uploadCamera = camera;
                _uploadDevice = device.NativePointer;
                _uploadedFrame = frame;
            }
            catch (Exception ex)
            {
                context.PixelShader.SetShaderResource(Slot, null);
                if (_view == null && _buffer != null) { _buffer.Dispose(); _buffer = null; }
                if (!_uploadLogged) { _uploadLogged = true; Log.Line("grid water mask: upload failed: " + ex.Message); }
            }
        }
    }

    internal static class RoomWallCells
    {
        static readonly Vector3I[] Faces = {
            new Vector3I(-1, 0, 0), new Vector3I(1, 0, 0), new Vector3I(0, -1, 0),
            new Vector3I(0, 1, 0), new Vector3I(0, 0, -1), new Vector3I(0, 0, 1)
        };
        internal enum BlockSeal { Empty, Occupied, FullSeal }

        internal interface IWallOccupancy
        {
            BlockSeal At(Vector3I cell);
        }

        internal static void ExpandRoomWallCells<T>(HashSet<Vector3I> air, HashSet<Vector3I> walls,
            int budget, T occupancy) where T : struct, IWallOccupancy
        {
            walls.Clear();
            if (budget <= 0) return;
            foreach (var cell in air)
                foreach (var face in Faces)
                {
                    var wall = cell + face;
                    if (air.Contains(wall) || walls.Contains(wall)) continue;
                    var seal = occupancy.At(wall);
                    if (seal == BlockSeal.Empty) continue;
                    if (seal != BlockSeal.FullSeal)
                    {
                        bool interior = true;
                        foreach (var side in Faces)
                        {
                            var neighbour = wall + side;
                            if (air.Contains(neighbour) || occupancy.At(neighbour) != BlockSeal.Empty) continue;
                            interior = false;
                            break;
                        }
                        if (!interior) continue;
                    }
                    // Only this room-facing cell, even for a multi-cell block: its outer
                    // half can have an exterior bevel that should still meet the water.
                    walls.Add(wall);
                    if (walls.Count == budget) return;
                }
        }
    }
}
