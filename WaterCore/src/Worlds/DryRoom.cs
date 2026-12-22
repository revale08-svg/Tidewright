// HOPELESS WORLDS SHARED SOURCE (Hydro's src/worlds is the master; sync-worlds.sh pushes it to Water).
// 2026-10-31 A PRESSURISED ROOM UNDER THE SEA. The underwater fog, wash, motes and shafts key off the
// camera being below the surface. A sealed grid room with air in it is not the sea, even when the
// room sits under the waterline (the first step toward an underwater base or a submarine).
// The game's own test: the cube at the point belongs to an airtight oxygen room, and that room's
// oxygen is at least a twentieth full (MyOxygenRoom.OxygenLevel). A hole, a projection, or an empty
// airtight room does not count. The same answer is reused for one fifth of a metre, so the fog, the
// wash and the breath check in one frame share one grid query.
//
// The water that leaves the room is a real sheet: one quad per interior air cell the level is passing
// through, so the outline is that layer of the grid and not a square pasted across the walls. The cell
// list is copied on the game thread (the oxygen room is game state). The quads are built on a worker.
// The game thread only submits the triangles the worker already finished. Both plugins share one box,
// so the two copies of this file do not lower the water twice.
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;

namespace HopelessWorlds
{
    internal static class DryRoom
    {
        internal const float Pressure = 0.05f;
        const double DrainSeconds = 4.0;
        const int QuadCap = 1024;
        const string BoxKey = "HopelessWorlds.DryRoom/1";

        [ThreadStatic] static System.Collections.Generic.List<MyEntity> _near;
        [ThreadStatic] static Vector3D _at;
        [ThreadStatic] static bool _have, _inside;
        [ThreadStatic] static long _key;
        [ThreadStatic] static long _gridId;
        [ThreadStatic] static Vector3I _start;
        [ThreadStatic] static MyCubeGrid _grid;
        [ThreadStatic] static IMyOxygenRoom _room;

        struct Hit
        {
            public bool Inside;
            public long Key;
            public long GridId;
            public Vector3I Start;
            public MyCubeGrid Grid;
            public IMyOxygenRoom Room;
        }

        sealed class Sheet
        {
            public Vector3D[] P;
            public int N;
            public Vector3 Up;
        }

        sealed class Box
        {
            public readonly object Gate = new object();
            public readonly Stopwatch Clock = Stopwatch.StartNew();
            public int Frame = int.MinValue;
            public int Drew = int.MinValue;
            public int Gen;
            public int Phase;                 // 0 idle, 1 lowering, 2 empty, 3 rising
            public long Key, GridId;
            public Vector3I Start;
            public Vector3D Probe, Up = Vector3D.Up;
            public MatrixD World = MatrixD.Identity;
            public float Size;
            public Vector3I[] Cells;
            public int CellN;
            public double Top, Bottom, WaterH, Rate, Copied;
            public bool HaveH;
            public bool Easing;
            public double Level;
            public bool Sealed, Glass, HaveCells;   // 2026-11-03 (0.10.2): the room is drained; the eye is in its air; its cell box is known
            public Vector3I MinC, MaxC;
            public Sheet Live;
            public Task Task;
            public string Fault;
            public readonly long[] Held = new long[8];
            public int HeldN;
            public Vector3D[] Buf0, Buf1;
            public int Use = 1;
        }

        static Box _box;
        static Box Shared()
        {
            if (_box != null) return _box;
            var found = AppDomain.CurrentDomain.GetData(BoxKey) as Box;
            if (found == null)
            {
                found = new Box();
                AppDomain.CurrentDomain.SetData(BoxKey, found);
                found = AppDomain.CurrentDomain.GetData(BoxKey) as Box ?? found;
            }
            return _box = found;
        }

        internal static bool Easing;
        internal static double Level;
        // 2026-11-03 (rebuilt from 0.10.2): Sealed -- the eye's room is drained. Glass -- the eye is in a drained room's air, so
        // the sea is seen through its windows (the billboards draw the water outside the room's box, RoomMask). SunKeep -- the
        // share of the sun the water above the room lets through, for the light at the window.
        internal static bool Sealed, Glass;
        internal static float SunKeep = 0.12f;
        // Both plugins share one frame stamp of "a room's air is drawn this frame" (the AppDomain box), so neither paints its
        // own underwater wash over a room the other is already drawing as air.
        const string AirKey = "HopelessWorlds.DryRoomAir/1";
        static bool _windowNoted;
        static int[] AirBox()
        {
            int[] a = AppDomain.CurrentDomain.GetData(AirKey) as int[];
            if (a == null || a.Length < 1)
            {
                a = new int[1];
                AppDomain.CurrentDomain.SetData(AirKey, a);
                a = AppDomain.CurrentDomain.GetData(AirKey) as int[] ?? a;
            }
            return a;
        }
        internal static bool AirNow()
        {
            var ses = MyAPIGateway.Session;
            if (ses == null) return false;
            int f = ses.GameplayFrameCounter, at = AirBox()[0];
            return at == f || at == f - 1;
        }

        internal static bool Inside(Vector3D world) { return Query(world).Inside; }

        static Hit Query(Vector3D world)
        {
            Hit hit = new Hit();
            if (_have && Vector3D.DistanceSquared(world, _at) < 0.04)
            {
                hit.Inside = _inside; hit.Key = _key; hit.GridId = _gridId; hit.Start = _start; hit.Grid = _grid; hit.Room = _room;
                return hit;
            }
            _at = world;
            _have = true;
            _inside = false;
            _key = 0;
            _grid = null;
            _room = null;
            if (_near == null) _near = new System.Collections.Generic.List<MyEntity>();
            _near.Clear();
            BoundingBoxD box = new BoundingBoxD(world - 4.0, world + 4.0);
            MyGamePruningStructure.GetTopMostEntitiesInBox(ref box, _near);
            for (int i = 0; i < _near.Count; i++)
            {
                MyCubeGrid grid = _near[i] as MyCubeGrid;
                // 2026-11-01: no Physics test. Revale's ROOM-WINDOW note: a static grid can have a null physics body
                // while its oxygen room is real. The gas system is what says the room is air.
                if (grid == null || grid.MarkedForClose) continue;
                IMyGridGasSystem gas = ((IMyCubeGrid)grid).GasSystem;
                if (gas == null) { if (_probing) Why(grid, "the grid has no gas system (oxygen off in this world?)"); continue; }
                Vector3I pos = grid.WorldToGridInteger(world);
                IMyOxygenRoom room = gas.GetOxygenRoomForCubeGridPosition(ref pos);
                if (room == null) { if (_probing) Why(grid, "cell " + pos + " is in no oxygen room (inside a block, or outside the hull)"); continue; }
                if (!room.IsAirtight) { if (_probing) Why(grid, "cell " + pos + ": the room is NOT airtight (a gap, an open door, or a block that does not seal)"); continue; }
                float lvl = room.OxygenLevel(grid.GridSize);
                if (lvl < Pressure) { if (_probing) Why(grid, "cell " + pos + ": airtight, oxygen " + (lvl * 100f).ToString("0.0") + " % (needs " + (Pressure * 100f).ToString("0") + " %; a vent fills it only from a tank or an O2 generator on its conveyors -- under the water the outside gives no air)"); continue; }
                if (_probing) Why(grid, "cell " + pos + ": airtight, oxygen " + (lvl * 100f).ToString("0.0") + " % -- AIR, the room drains", true);
                _inside = true;
                _grid = grid;
                _room = room;
                _gridId = grid.EntityId;
                _start = room.StartingPosition;
                _key = KeyOf(_gridId, _start);
                break;
            }
            hit.Inside = _inside; hit.Key = _key; hit.GridId = _gridId; hit.Start = _start; hit.Grid = _grid; hit.Room = _room;
            return hit;
        }

        // ------------------------------------------------------------------ probe (2026-11-01)
        // The owner could not make a room drain and no log line said why. The probe names the grid and the
        // game's own answer at the camera: no gas system, no room, not airtight, too little oxygen, or air.
        // Logged when the answer changes, at most every 2 s, and only for the camera's query (Tick).
        [ThreadStatic] static bool _probing;
        [ThreadStatic] static string _why;
        static string _lastWhy;
        static long _whyAt;
        static void Why(MyCubeGrid grid, string s, bool air = false)
        {
            if (!_probing || (_why != null && !air)) return;
            string name = grid.DisplayName ?? grid.EntityId.ToString();
            _why = "'" + name + "' (" + (grid.IsStatic ? "static" : "moving") + (grid.Physics == null ? ", no physics body" : "") + "): " + s;
        }
        static long _probeAt;
        static void ProbeEye(Vector3D eye)
        {
            // 2026-11-02: twice a second, not every frame. Each probe forces a fresh query (the cache is cleared) and builds the
            // reason as text; the strings are now built only while probing (the "if (_probing)" at each Why).
            long t = Stopwatch.GetTimestamp();
            if (t - _probeAt < Stopwatch.Frequency / 2) return;
            _probeAt = t;
            _probing = true; _why = null; _have = false;
            try { Query(eye); }
            finally { _probing = false; }
            string w = _why ?? "no grid within 4 m of the camera";
            long now = Stopwatch.GetTimestamp();
            if (w == _lastWhy) return;
            if (_lastWhy != null && now - _whyAt < 2 * Stopwatch.Frequency) return;
            _lastWhy = w; _whyAt = now;
            WLog.Line("room probe: " + w);
        }

        static long KeyOf(long gridId, Vector3I s)
        {
            unchecked { return gridId ^ ((long)s.X << 42) ^ ((long)s.Y << 21) ^ (long)s.Z; }
        }

        static bool Held(Box b, long key)
        {
            int n = b.HeldN;
            if (n > 8) n = 8;
            for (int i = 0; i < n; i++) if (b.Held[i] == key) return true;
            return false;
        }

        static void Remember(Box b, long key)
        {
            if (key == 0 || Held(b, key)) return;
            if (b.HeldN < 8) { b.Held[b.HeldN++] = key; return; }
            for (int i = 1; i < 8; i++) b.Held[i - 1] = b.Held[i];
            b.Held[7] = key;
        }

        static void Forget(Box b, long key)
        {
            int n = b.HeldN;
            if (n > 8) n = 8;
            for (int i = 0; i < n; i++)
            {
                if (b.Held[i] != key) continue;
                b.Held[i] = b.Held[n - 1];
                b.Held[n - 1] = 0;
                b.HeldN = n - 1;
                return;
            }
        }

        static void Publish(Box b)
        {
            Easing = b.Easing;
            Level = b.Level;
            Sealed = b.Sealed;
            Glass = b.Glass;
            if (b.Glass) { var ses = MyAPIGateway.Session; if (ses != null) AirBox()[0] = ses.GameplayFrameCounter; }
        }

        /// <summary>One step of the room's waterline. The mesh itself is not built here.</summary>
        internal static void Tick(Vector3D eye)
        {
            Box b = Shared();
            var ses = MyAPIGateway.Session;
            if (ses == null) return;
            int frame = ses.GameplayFrameCounter;
            if (b.Frame == frame) { Publish(b); return; }
            b.Frame = frame;
            if (b.Fault != null) { WLog.Line("room water sheet threw (off this room): " + b.Fault); b.Fault = null; b.Phase = 0; b.Live = null; }
            double now = b.Clock.Elapsed.TotalSeconds;
            double dt = now - b.Copied;
            if (dt < 0 || dt > 0.05) dt = 0.05;
            if (!b.HaveH) dt = 0;
            ProbeEye(eye);
            Hit hit = Query(eye);
            bool same = hit.Inside && b.Key != 0 && hit.Key == b.Key;

            if (b.Phase == 1 || b.Phase == 2)
            {
                bool still = same || RoomStill(b);
                if (!still)
                {
                    Forget(b, b.Key);
                    b.Phase = 3;
                }
                else if (b.Phase == 1 && b.HaveH)
                {
                    if (same && hit.Grid != null) Adopt(b, hit.Grid);
                    b.WaterH -= b.Rate * dt;
                    if (b.WaterH <= b.Bottom)
                    {
                        b.WaterH = b.Bottom;
                        b.Phase = 2;
                        Remember(b, b.Key);
                        b.Gen++;
                        b.Live = null;
                    }
                }
                else if (same && hit.Grid != null) Adopt(b, hit.Grid);
            }
            if (b.Phase == 3 && b.HaveH)
            {
                b.WaterH += b.Rate * dt;
                if (b.WaterH >= b.Top)
                {
                    b.Phase = 0;
                    b.Key = 0;
                    b.Gen++;
                    b.Live = null;
                }
            }

            if (hit.Inside && !Held(b, hit.Key) && !(b.Phase == 1 && hit.Key == b.Key) && hit.Room != null && hit.Grid != null)
                Begin(b, hit);

            b.Easing = false;
            bool nearRoom = b.Phase == 3 && Vector3D.DistanceSquared(eye, b.Probe) < 1600.0;
            if (hit.Inside && Held(b, hit.Key) && !(b.Phase == 1 && hit.Key == b.Key))
            {
                b.Easing = true;
                b.Level = -4;
            }
            else if ((b.Phase == 1 && same) || (b.Phase == 3 && (same || nearRoom)))
            {
                bool have; double wh;
                lock (b.Gate) { have = b.HaveH; wh = b.WaterH; }
                b.Easing = true;
                // Before the worker has the ceiling, do not keep the sea's depth (this room was logged at ~200 m).
                b.Level = have ? wh - Vector3D.Dot(eye, b.Up) : 2.2;
            }
            else if (hit.Inside)
            {
                b.Easing = true;
                b.Level = 2.2;
            }
            b.Sealed = hit.Inside && b.Phase == 2 && b.HaveCells;
            b.Glass = hit.Inside && b.HaveCells && b.Easing && b.Level <= 0.05;
            b.Copied = now;
            Kick(b, eye);
            Publish(b);
        }

        /// <summary>2026-11-03 (rebuilt from 0.10.2): the drained room's box, seen from the eye in the water's frame, packed for the
        /// shader (RoomMask.Pack): the water drawn through a window stops at the room's walls. False when there is no room box.</summary>
        internal static bool Window(Vector3D eye, Vector3D waterUp, double seaDepth, out float p0, out float p1, out float p2, out float p3)
        {
            p0 = p1 = p2 = p3 = 0f;
            if (!Glass || waterUp.LengthSquared() < 0.25) return false;
            Box b = Shared();
            if (!b.HaveCells || b.Size < 0.01f) { NoteWindow("the room has no cell box"); return false; }
            waterUp = Vector3D.Normalize(waterUp);
            MatrixD world = b.World;
            double yaw; Vector3D right, forward;
            RoomMask.Frame(waterUp, world.Right, out yaw, out right, out forward);
            float size = b.Size;
            double x0 = (b.MinC.X - 0.5) * size, x1 = (b.MaxC.X + 0.5) * size;
            double y0 = (b.MinC.Y - 0.5) * size, y1 = (b.MaxC.Y + 0.5) * size;
            double z0 = (b.MinC.Z - 0.5) * size, z1 = (b.MaxC.Z + 0.5) * size;
            Vector3D o = world.Translation, gr = world.Right, gu = world.Up, gf = world.Backward;
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    for (int k = 0; k < 2; k++)
                    {
                        Vector3D v = o + gr * (k != 0 ? x1 : x0) + gu * (j != 0 ? y1 : y0) + gf * (i != 0 ? z1 : z0) - eye;
                        float a = (float)Vector3D.Dot(v, right), c = (float)Vector3D.Dot(v, waterUp), d = (float)Vector3D.Dot(v, forward);
                        if (a < minX) minX = a; if (c < minY) minY = c; if (d < minZ) minZ = d;
                        if (a > maxX) maxX = a; if (c > maxY) maxY = c; if (d > maxZ) maxZ = d;
                    }
            if (!WindowReachesWater(seaDepth, minY)) return false;
            bool ok = RoomMask.Pack(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ), yaw, seaDepth, out p0, out p1, out p2, out p3);
            if (!ok) NoteWindow("the glass mask did not pack");
            return ok;
        }

        // Include a small wave margin, measured from the room floor in the water's frame.
        internal static bool WindowReachesWater(double seaDepth, float minY) => seaDepth > minY - 4.0;

        static void NoteWindow(string why)
        {
            if (_windowNoted) return;
            _windowNoted = true;
            WLog.Line("room window: " + why);
        }

        static void Adopt(Box b, MyCubeGrid grid)
        {
            b.World = grid.WorldMatrix;
            b.Size = grid.GridSize;
            Vector3D u = b.World.Up;
            if (u.LengthSquared() > 0.25) b.Up = Vector3D.Normalize(u);
        }

        static bool RoomStill(Box b)
        {
            IMyEntity ent;
            if (!MyAPIGateway.Entities.TryGetEntityById(b.GridId, out ent)) return false;
            MyCubeGrid grid = ent as MyCubeGrid;
            if (grid == null || grid.MarkedForClose) return false;
            Adopt(b, grid);
            Vector3D probe = grid.GridIntegerToWorld(b.Start);
            b.Probe = probe;
            Hit h = Query(probe);
            return h.Inside && h.Key == b.Key;
        }

        static System.Collections.Generic.List<IMyOxygenRoom> _listed;
        static bool _cellsNoted, _noCellsNoted;

        // The room's Blocks list stays empty until GetRooms asks for it (MyGridGasSystem fills it then).
        // Without that list the sheet never starts, and the sea's depth is what the fog keeps.
        static Vector3I[] CellsOf(Hit hit)
        {
            var blocks = hit.Room.Blocks;
            if (!blocks.IsValid || blocks.Count == 0)
            {
                MyGridGasSystem sys = ((IMyCubeGrid)hit.Grid).GasSystem as MyGridGasSystem;
                if (sys == null) return null;
                if (_listed == null) _listed = new System.Collections.Generic.List<IMyOxygenRoom>();
                _listed.Clear();
                if (!sys.GetRooms(_listed)) return null;
                blocks = hit.Room.Blocks;
            }
            if (!blocks.IsValid || blocks.Count == 0) return null;
            return blocks.ToArray();
        }

        static void Begin(Box b, Hit hit)
        {
            Vector3I[] cells = CellsOf(hit);
            if (cells == null || cells.Length == 0) { if (!_noCellsNoted) { _noCellsNoted = true; WLog.Line("room sheet: the room is air but the game gave no cell list -- the fog stays at 2.2 m (still under)"); } return; }
            if (!_cellsNoted) { _cellsNoted = true; WLog.Line("room sheet: " + cells.Length + " interior cells"); }
            Vector3I lo = cells[0], hi = cells[0];   // 2026-11-03 (0.10.2): the room's cell box, for the window mask
            for (int i = 1; i < cells.Length; i++)
            {
                Vector3I c = cells[i];
                if (c.X < lo.X) lo.X = c.X; if (c.Y < lo.Y) lo.Y = c.Y; if (c.Z < lo.Z) lo.Z = c.Z;
                if (c.X > hi.X) hi.X = c.X; if (c.Y > hi.Y) hi.Y = c.Y; if (c.Z > hi.Z) hi.Z = c.Z;
            }
            b.MinC = lo; b.MaxC = hi; b.HaveCells = true;
            b.Gen++;
            b.Phase = 1;
            b.Key = hit.Key;
            b.GridId = hit.GridId;
            b.Start = hit.Start;
            b.Probe = hit.Grid.GridIntegerToWorld(hit.Start);
            b.Cells = cells;
            b.CellN = cells.Length;
            b.HaveH = false;
            b.Live = null;
            Adopt(b, hit.Grid);
        }

        static void Kick(Box b, Vector3D eye)
        {
            if (b.Phase != 1 && b.Phase != 3) return;
            if (b.Cells == null || b.CellN <= 0) return;
            if (b.Task != null && !b.Task.IsCompleted) return;
            int gen = b.Gen;
            Vector3I[] cells = b.Cells;
            int n = b.CellN;
            MatrixD world = b.World;
            float size = b.Size;
            double waterH = b.WaterH;
            bool seed = !b.HaveH;
            b.Task = Task.Run(delegate () { Build(b, gen, cells, n, world, size, waterH, seed, eye); });
        }

        static void Build(Box b, int gen, Vector3I[] cells, int n, MatrixD world, float size, double waterH, bool seed, Vector3D eye)
        {
            try
            {
                if (size < 0.01f || n <= 0) return;
                Vector3D axis = world.Up;
                if (axis.LengthSquared() < 0.25) return;
                axis = Vector3D.Normalize(axis);
                double half = size * 0.5;
                double max = double.NegativeInfinity, min = double.PositiveInfinity;
                for (int i = 0; i < n; i++)
                {
                    double h = Height(cells[i], size, world, axis);
                    if (h > max) max = h;
                    if (h < min) min = h;
                }
                if (double.IsNegativeInfinity(max)) return;
                // A few centimetres inside the air cells, so the sheet is not buried in the ceiling or the floor.
                double top = max + half - 0.08, bottom = min - half + 0.05;
                if (top <= bottom) { top = max + half; bottom = min - half; }
                lock (b.Gate)
                {
                    if (b.Gen != gen) return;
                    b.Top = top;
                    b.Bottom = bottom;
                    if (seed && !b.HaveH)
                    {
                        double span = top - bottom;
                        if (span < 0.5) span = 0.5;
                        b.Rate = span / DrainSeconds;
                        b.WaterH = top;
                        b.Up = axis;
                        b.HaveH = true;
                        waterH = top;
                    }
                }
                if (double.IsNaN(waterH)) return;
                int hits = 0;
                double reach = 80.0 * 80.0;
                for (int i = 0; i < n; i++)
                {
                    double h = Height(cells[i], size, world, axis);
                    if (waterH < h - half || waterH > h + half) continue;
                    if (FlatDist2(CellCenter(cells[i], size, world), eye, axis) > reach) continue;
                    hits++;
                    if (hits >= QuadCap) break;
                }
                int tris = hits * 2;
                int write;
                lock (b.Gate) { if (b.Gen != gen) return; write = b.Use == 0 ? 1 : 0; }
                Vector3D[] buf = write == 0 ? b.Buf0 : b.Buf1;
                int need = tris * 3;
                if (need < 6) need = 6;
                if (buf == null || buf.Length < need) buf = new Vector3D[need];
                Vector3D right = Vector3D.TransformNormal(new Vector3D(half, 0, 0), world);
                Vector3D fwd = Vector3D.TransformNormal(new Vector3D(0, 0, half), world);
                int w = 0;
                int made = 0;
                for (int i = 0; i < n && made < hits; i++)
                {
                    Vector3D center = CellCenter(cells[i], size, world);
                    double h = Vector3D.Dot(center, axis);
                    if (waterH < h - half || waterH > h + half) continue;
                    if (FlatDist2(center, eye, axis) > reach) continue;
                    Vector3D p = center + axis * (waterH - h);
                    Vector3D a = p - right - fwd, c = p + right - fwd, d = p + right + fwd, e = p - right + fwd;
                    buf[w++] = a; buf[w++] = c; buf[w++] = d;
                    buf[w++] = a; buf[w++] = d; buf[w++] = e;
                    made++;
                }
                var sheet = new Sheet();
                sheet.P = buf;
                sheet.N = made * 2;
                sheet.Up = (Vector3)axis;
                lock (b.Gate)
                {
                    if (b.Gen != gen) return;
                    if (write == 0) b.Buf0 = buf; else b.Buf1 = buf;
                    b.Live = sheet.N > 0 ? sheet : null;
                    b.Use = write;
                }
            }
            catch (Exception ex)
            {
                lock (b.Gate) { b.Fault = ex.Message; }
            }
        }

        static Vector3D CellCenter(Vector3I cell, float size, MatrixD world)
        {
            return Vector3D.Transform(new Vector3D(cell.X * size, cell.Y * size, cell.Z * size), world);
        }

        static double Height(Vector3I cell, float size, MatrixD world, Vector3D axis)
        {
            return Vector3D.Dot(CellCenter(cell, size, world), axis);
        }

        static double FlatDist2(Vector3D point, Vector3D eye, Vector3D axis)
        {
            Vector3D away = point - eye;
            away -= axis * Vector3D.Dot(away, axis);
            return away.LengthSquared();
        }

        static bool _drawFault;
        /// <summary>Submit the worker's sheet. Both plugins call this; one frame draws it once.</summary>
        internal static void Draw(Vector3D eye)
        {
            if (_drawFault) return;
            try { DrawInner(eye); }
            catch (Exception ex) { _drawFault = true; WLog.Line("room water sheet threw (off): " + ex.Message); }
        }

        static void DrawInner(Vector3D eye)
        {
            Box b = Shared();
            var ses = MyAPIGateway.Session;
            int frame = ses != null ? ses.GameplayFrameCounter : 0;
            Sheet sheet;
            lock (b.Gate)
            {
                if (b.Drew == frame) return;
                b.Drew = frame;
                sheet = b.Live;
            }
            if (sheet == null || sheet.N <= 0 || sheet.P == null) return;
            Vector3 up = sheet.Up;
            int n = sheet.N;
            Vector3D[] p = sheet.P;
            if (p.Length < n * 3) return;
            for (int i = 0; i < n; i++)
            {
                int k = i * 3;
                float optic = WaterOptics.ShaderCode(WaterOptics.FrameOpticsOrDefault().Type, false);   // 2026-11-03 (0.10.2): the sheet carries its water's type
                Emitter.Tri(eye, p[k], p[k + 1], p[k + 2], up, up, up, up, Vector3.Zero, Look.NoCrest, 2f, Vector3.Zero, 4.0, Vector3.Zero, up, 0f, 0, Liquids.WaterKind, optic);
            }
        }
    }
}
