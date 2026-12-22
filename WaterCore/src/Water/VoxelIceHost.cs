// 2026-10-28 THE VOXEL ICE'S HOST (owner: "I think you need to improve your render if it can't produce the results you need to show me").
// VoxelIce asks the game for very little: the session, the player, the planet under a point (its centre, its storage, its surface), the grids
// and characters in a box, the voxel materials. Those asks are here, behind IIceHost / IcePlanet, so the SAME VoxelIce code -- its scan, its
// window jobs, its slices, its writes -- runs in the game (GameHost, the default) and in test/IceSim (a planet of Keen's EarthLike terrain
// in a voxel store, the manifest's lakes, a player walking), where every tick is timed and the ice it writes is rendered.
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Voxels;
using VRageMath;

namespace HopelessWater
{
    /// <summary>A planet as VoxelIce sees it.</summary>
    internal abstract class IcePlanet
    {
        public long Id; public string Name;
        public abstract Vector3D Centre { get; }
        public abstract Vector3D Corner { get; }          // the storage's voxel 0 (PositionLeftBottomCorner)
        public abstract Vector3I Size { get; }
        public abstract bool Gone { get; }
        /// <summary>The planet's own surface radius in a direction (PlanetSurface.Height).</summary>
        public abstract double Height(Vector3D dir);
        public abstract void Read(MyStorageData d, Vector3I min, Vector3I max);
        /// <summary>Write and tell the game (the mesh, the physics) the range changed.</summary>
        public abstract void Write(MyStorageData d, Vector3I min, Vector3I max);
        /// <summary>2026-10-29 (IceHoles): something else changed the planet's voxels (a drill, a tool, another mod) -- never our own writes.</summary>
        public System.Action<IcePlanet, Vector3I, Vector3I> Changed;
    }

    internal interface IIceHost
    {
        bool InSession { get; }
        bool Multiplayer { get; }
        /// <summary>Where the player (or the camera) is, and how fast the thing he rides moves.</summary>
        bool Player(out Vector3D at, out Vector3D velocity);
        /// <summary>2026-10-29 (Torch): the places the ice is laid round -- the local player (where he will be in lookAhead s), or on a
        /// dedicated server every player (Net.Positions).</summary>
        void Players(List<Vector3D> into, double lookAhead);
        IcePlanet PlanetAt(Vector3D p);
        /// <summary>Grids (their boxes, inflated by margin) and characters in or near a box.</summary>
        void Near(BoundingBoxD box, double margin, List<MyOrientedBoundingBoxD> grids, List<Vector3D> chars);
        /// <summary>A voxel material's index by name, or -1.</summary>
        int Material(string name, out string minedOre);
        /// <summary>The game's grid loads on the ice (VoxelIce.GridPass); a host without grids does nothing.</summary>
        bool HasGrids { get; }
        /// <summary>2026-10-29 (IceHoles): the world's own clock (game seconds played, in the save), the season's day (s: IceSeason.DaySeconds), the world's folder.</summary>
        double WorldSeconds { get; }
        double DayLength { get; }
        string WorldFolder { get; }
    }

    internal sealed class GamePlanet : IcePlanet
    {
        public readonly MyPlanet Planet; public readonly PlanetSurface Surf;
        bool _writing;
        static int _activeWrites;
        internal static bool AnyWriting { get { return System.Threading.Volatile.Read(ref _activeWrites) > 0; } }
        public GamePlanet(MyPlanet p)
        {
            Planet = p; Surf = PlanetSurface.For(p); Id = p.EntityId; Name = Surf != null ? Surf.Name : p.StorageName;
            try { if (p.Storage != null) p.Storage.RangeChanged += (a, b, f) => { if (!_writing && Changed != null) Changed(this, a, b); }; } catch (System.Exception) { }
        }
        public override Vector3D Centre { get { return Planet.PositionComp.GetPosition(); } }
        public override Vector3D Corner { get { return Planet.PositionLeftBottomCorner; } }
        public override Vector3I Size { get { return Planet.Storage.Size; } }
        public override bool Gone { get { return Planet.MarkedForClose || Planet.Storage == null || Surf == null; } }
        public override double Height(Vector3D dir) { return Surf.Height(dir); }
        public override void Read(MyStorageData d, Vector3I min, Vector3I max) { Planet.Storage.ReadRange(d, MyStorageDataTypeFlags.ContentAndMaterial, 0, min, max); }
        public override void Write(MyStorageData d, Vector3I min, Vector3I max)
        {
            System.Threading.Interlocked.Increment(ref _activeWrites);
            _writing = true;                                       // our own: not a hole (Changed)
            try
            {
                Planet.Storage.WriteRange(d, MyStorageDataTypeFlags.ContentAndMaterial, min, max, false, false);
                Planet.Storage.NotifyChanged(min, max, MyStorageDataTypeFlags.ContentAndMaterial);
                var corner = Planet.PositionLeftBottomCorner;
                var box = new BoundingBoxD(corner + (Vector3D)min, corner + (Vector3D)(max + 1));
                Sandbox.Engine.Voxels.MyVoxelGenerator.NotifyVoxelChanged(MyVoxelBase.OperationType.Fill, Planet, ref box);
            }
            finally { _writing = false; System.Threading.Interlocked.Decrement(ref _activeWrites); }
        }
    }

    internal sealed class GameHost : IIceHost
    {
        readonly Dictionary<long, GamePlanet> _planets = new Dictionary<long, GamePlanet>();
        readonly List<VRage.Game.Entity.MyEntity> _near = new List<VRage.Game.Entity.MyEntity>();
        public bool InSession { get { return MyAPIGateway.Session != null; } }
        public bool Multiplayer { get { return MyAPIGateway.Multiplayer != null && MyAPIGateway.Multiplayer.MultiplayerActive; } }
        public bool HasGrids { get { return true; } }
        public double WorldSeconds { get { return HopelessWorlds.Net.WorldSeconds(); } }   // 2026-10-29: the server's clock on a player's plugin
        public double DayLength { get { return HopelessWorlds.IceSeason.DaySeconds; } }   // 2026-10-29 the season's day (96 h a year), not the sun's
        public string WorldFolder { get { var s = MyAPIGateway.Session; return s != null ? s.CurrentPath : null; } }
        public void Players(List<Vector3D> into, double lookAhead)
        {
            into.Clear();
            if (HopelessWorlds.Net.Dedicated) { HopelessWorlds.Net.Positions(into); return; }
            Vector3D a0, v0; if (Player(out a0, out v0)) into.Add(a0 + v0 * lookAhead);   // in a seat: the ship's motion
        }
        public bool Player(out Vector3D at, out Vector3D velocity)
        {
            var ses = MyAPIGateway.Session; at = Vector3D.Zero; velocity = Vector3D.Zero; if (ses == null) return false;
            var player = ses.Player != null && ses.Player.Character != null ? (IMyEntity)ses.Player.Character : ses.ControlledObject != null ? ses.ControlledObject.Entity : null;
            at = player != null ? player.GetPosition() : ses.Camera != null ? ses.Camera.Position : Vector3D.Zero;
            var top = player; while (top != null && top.Parent != null) top = top.Parent;      // in a seat: the ship's motion
            if (top != null && top.Physics != null) velocity = top.Physics.LinearVelocity;
            return true;
        }
        public IcePlanet PlanetAt(Vector3D p)
        {
            var planet = MyGamePruningStructure.GetClosestPlanet(p); if (planet == null) return null;
            GamePlanet gp;
            if (!_planets.TryGetValue(planet.EntityId, out gp) || !ReferenceEquals(gp.Planet, planet)) { gp = new GamePlanet(planet); _planets[planet.EntityId] = gp; }
            return gp;
        }
        public void Near(BoundingBoxD box, double margin, List<MyOrientedBoundingBoxD> grids, List<Vector3D> chars)
        {
            _near.Clear(); MyGamePruningStructure.GetTopMostEntitiesInBox(ref box, _near);
            foreach (var e in _near)
            {
                if (e is IMyCubeGrid && e.Physics != null) { var lb = e.PositionComp.LocalAABB; lb.Inflate((float)margin); grids.Add(new MyOrientedBoundingBoxD((BoundingBoxD)lb, e.WorldMatrix)); }
                else if (e is IMyCharacter) chars.Add(e.PositionComp.WorldAABB.Center);
            }
        }
        public int Material(string name, out string minedOre)
        {
            VRage.Game.MyVoxelMaterialDefinition d; minedOre = null;
            Sandbox.Definitions.MyDefinitionManager.Static.TryGetVoxelMaterialDefinition(name, out d);
            if (d == null) return -1; minedOre = d.MinedOre; return d.Index;
        }
        public void Clear() { _planets.Clear(); }
    }
}
