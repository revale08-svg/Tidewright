// THE PLANET'S OWN SURFACE AND MAPS, through the engine's own functions (read from Sandbox.Game IL,
// 2026-10-14):
//
//   MyCubemapHelpers.CalculateSampleTexcoord(ref Vector3 localPos, out int face, out Vector2 tc)
//       public static; the same call the shape and material providers make. localPos is relative to the
//       planet centre; only its direction matters.
//   MyPlanetShapeProvider.GetValueForPositionCachelessAndDetails(face, ref tc, out normal) + Radius
//       the surface radius. MyPlanetShapeProvider.GetDistanceToSurfaceCacheless computes exactly
//       "length - (Radius + GetValueForPositionCacheless(...))"; the AndDetails variant adds the surface
//       detail texture where the slope matches it. Its caches are [ThreadStatic], so worker threads are safe.
//   MyPlanetMaterialProvider.Maps[0] -- the material map (the provider assigns Maps[0] to m_materialMap,
//       Maps[1] biome, Maps[2] ore). Faces[face].GetValue(tc.X, tc.Y) is a plain read of the loaded map.
//   MyPlanetGeneratorDefinition.MaterialGroups -- Name and Value per group. EarthLike's group
//       "Lake areas" is value 82: Ice_03 twenty metres deep on slopes 0-5 degrees. Keen's frozen lakes.
//
// The surface function is the terrain AS GENERATED: it does not know about player digging or about
// caves carved by Hopeless Caverns. Every lake build therefore also reads the real voxels at its lowest
// point and logs the difference (Control), so the assumption is measured on every lake.
using System;
using System.Collections.Generic;
using Sandbox.Engine.Voxels;
using Revale.Tidewright;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.Entities;
using VRage.Game.Voxels;
using VRage.Voxels;
using VRageMath;

namespace HopelessWater
{
    internal sealed class PlanetSurface
    {
        public MyPlanet Planet;
        public long PlanetId;
        public string Name;
        public Vector3D Centre;
        public double Radius;
        Vector3D _centreInStorage;
        double _innerRadius, _outerRadius;
        public byte[] LakeValues;
        public string LakeGroups;
        MyPlanetShapeProvider _shape;
        IMyStorage _storage;
        MyCubemap _map;

        /// <summary>Snapshot on the game thread.</summary>
        public static PlanetSurface For(MyPlanet p)
        {
            var prov = p.Provider;
            if (prov == null || prov.Shape == null) return null;
            var s = new PlanetSurface
            {
                Planet = p, PlanetId = p.EntityId, Name = p.Generator != null ? p.Generator.Id.SubtypeName : "?",
                Centre = p.PositionComp.GetPosition(), _shape = prov.Shape, _storage = p.Storage, Radius = prov.Shape.Radius,
            };
            s._centreInStorage = s.Centre - p.PositionLeftBottomCorner;
            s._innerRadius = p.MinimumRadius;
            s._outerRadius = Math.Max(p.MaximumRadius, prov.Shape.OuterRadius) + 256.0;
            var maps = prov.Material != null ? prov.Material.Maps : null;
            s._map = maps != null && maps.Length > 0 ? maps[0] : null;
            var vals = new List<byte>(); var names = new List<string>();
            if (p.Generator != null && p.Generator.MaterialGroups != null)
                foreach (var g in p.Generator.MaterialGroups)
                    if (g != null && g.Name != null && g.Name.IndexOf("lake", StringComparison.OrdinalIgnoreCase) >= 0)
                    { vals.Add(g.Value); names.Add("'" + g.Name + "'=" + g.Value); }
            s.LakeValues = vals.ToArray();
            s.LakeGroups = names.Count > 0 ? string.Join(", ", names) : "none";
            return s;
        }

        public bool HasMap { get { return _map != null; } }

        /// <summary>True while <paramref name="p"/> still owns the same Storage and ShapeProvider snapshot.
        /// Multiplayer sync (MyVoxelReplicable.OnLoad) can swap planet.Storage on the same MyPlanet instance
        /// and free the old shape's native height-detail buffer.</summary>
        public bool Matches(MyPlanet p)
        {
            return p != null && ReferenceEquals(Planet, p) && p.Provider != null
                && ReferenceEquals(_shape, p.Provider.Shape) && ReferenceEquals(_storage, p.Storage);
        }

        /// <summary>Pin the underlying voxel storage on the game thread before spawning a worker that samples Height/MapValue.
        /// Keeps MyStorageBase.PerformClose from freeing MyHeightDetailTexture.m_nativeBuffer while the worker runs.</summary>
        public StoragePin Pin()
        {
            return _storage != null ? _storage.Pin() : default(StoragePin);
        }

        internal void SubscribeRangeChanged(Action<Vector3I, Vector3I, MyStorageDataTypeFlags> changed)
        {
            if (_storage != null) _storage.RangeChanged += changed;
        }

        internal void UnsubscribeRangeChanged(Action<Vector3I, Vector3I, MyStorageDataTypeFlags> changed)
        {
            if (_storage != null) _storage.RangeChanged -= changed;
        }

        [ThreadStatic] static ContentChunks _contentChunks;

        // The caller pins this snapshot (including the native procedural provider) for the
        // entire build. The chunk cache is thread-private and invalidated for each tile.
        internal SavedVoxelTerrain EditedTerrain(Func<bool> current)
        {
            var storage = (MyStorageBase)_storage;
            var chunks = _contentChunks ?? (_contentChunks = new ContentChunks());
            chunks.Reset();
            return new SavedVoxelTerrain(_centreInStorage, storage.Size, _innerRadius,
                storage.IsRangeModified, p => chunks.Read(storage, p), current,
                (ref BoundingBox box) => storage.Intersect(ref box, true), _outerRadius);
        }

        sealed class ContentChunks
        {
            // 8x8x8 (512 voxels) cuts MyPlanetStorageProvider.ReadRange cost 8x vs 16^3 (4096 voxels),
            // and 512 slots prevent hash-eviction thrashing across 32 m fine cells and 16 km sea builds.
            const int Shift = 3, Mask = (1 << Shift) - 1, Slots = 512;
            readonly Vector3I[] _origins = new Vector3I[Slots];
            readonly bool[] _valid = new bool[Slots];
            readonly MyStorageData[] _data = new MyStorageData[Slots];

            internal void Reset() { Array.Clear(_valid, 0, Slots); }

            internal byte Read(MyStorageBase storage, Vector3I p)
            {
                Vector3I key = p >> Shift, origin = key << Shift;
                int slot = unchecked(key.X * 73856093 ^ key.Y * 19349663 ^ key.Z * 83492791) & (Slots - 1);
                MyStorageData data = _data[slot];
                if (!_valid[slot] || _origins[slot] != origin)
                {
                    if (data == null) _data[slot] = data = new MyStorageData(MyStorageDataTypeFlags.Content);
                    var max = Vector3I.Min(origin + new Vector3I(Mask), storage.Size - Vector3I.One);
                    data.Resize(origin, max);
                    storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, origin, max);
                    _origins[slot] = origin;
                    _valid[slot] = true;
                }
                p -= origin;
                return data.Content(ref p);
            }
        }

        /// <summary>Surface radius in the direction of <paramref name="dir"/> (planet frame).</summary>
        public double Height(Vector3D dir)
        {
            Vector3 l = (Vector3)dir; int face; Vector2 tc; Vector3 n;
            MyCubemapHelpers.CalculateSampleTexcoord(ref l, out face, out tc);
            return Radius + _shape.GetValueForPositionCachelessAndDetails(face, ref tc, out n);
        }

        /// <summary>The material-map value (red channel) in that direction.</summary>
        public byte MapValue(Vector3D dir)
        {
            if (_map == null) return 0;
            Vector3 l = (Vector3)dir; int face; Vector2 tc;
            MyCubemapHelpers.CalculateSampleTexcoord(ref l, out face, out tc);
            float x = Math.Min(Math.Max(tc.X, 0f), 0.99999f), y = Math.Min(Math.Max(tc.Y, 0f), 0.99999f);
            return _map.Faces[face].GetValue(x, y);
        }

        public bool IsLake(byte v) { for (int i = 0; i < LakeValues.Length; i++) if (LakeValues[i] == v) return true; return false; }

        /// <summary>Read a bounded LOD-0 content snapshot while the caller holds Pin().</summary>
        internal bool ReadVoxelBox(BoundingBoxI voxelBox, out byte[] content, out Vector3I min, out Vector3I size)
        {
            content = null; min = Vector3I.Zero; size = Vector3I.Zero;
            var storage = _storage;
            if (storage == null || Planet == null || Planet.Closed || Planet.MarkedForClose || !ReferenceEquals(Planet.Storage, storage))
                return false;
            min = Vector3I.Max(voxelBox.Min, Vector3I.Zero);
            var max = Vector3I.Min(voxelBox.Max, storage.Size - Vector3I.One);
            size = max - min + Vector3I.One;
            if (size.X <= 0 || size.Y <= 0 || size.Z <= 0 || size.X > 64 || size.Y > 64 || size.Z > 64
                || (long)size.X * size.Y * size.Z > 64L * 64 * 64) return false;
            var data = new MyStorageData();
            data.Resize(size);
            storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max);
            content = new byte[size.X * size.Y * size.Z];
            for (int z = 0; z < size.Z; z++)
                for (int y = 0; y < size.Y; y++)
                    for (int x = 0; x < size.X; x++)
                    {
                        var p = new Vector3I(x, y, z);
                        content[x + size.X * (y + size.Y * z)] = data.Content(ref p);
                    }
            return true;
        }

        /// <summary>
        /// THE CONTROL: the ground the game actually built at a direction, from the voxels (LOD 0), as the
        /// renderer contours it -- the iso-127.5 crossing between the last solid and first open voxel down
        /// a column along the axis nearest to up. NaN if the column has no crossing.
        /// </summary>
        public double VoxelGround(Vector3D dir, out string note)
        {
            note = null;
            var storage = Planet.Storage;
            Vector3D corner = Planet.PositionLeftBottomCorner;
            double hs = Height(dir);
            Vector3D w = Centre + dir * hs;
            Vector3D v = w - corner;
            Vector3D a = new Vector3D(Math.Abs(dir.X), Math.Abs(dir.Y), Math.Abs(dir.Z));
            int axis = a.X >= a.Y && a.X >= a.Z ? 0 : (a.Y >= a.Z ? 1 : 2);
            int sign = (axis == 0 ? dir.X : axis == 1 ? dir.Y : dir.Z) >= 0 ? 1 : -1;
            var c = new Vector3I((int)Math.Round(v.X), (int)Math.Round(v.Y), (int)Math.Round(v.Z));
            const int H = 24;
            var min = c; var max = c;
            if (axis == 0) { min.X -= H; max.X += H; } else if (axis == 1) { min.Y -= H; max.Y += H; } else { min.Z -= H; max.Z += H; }
            min = Vector3I.Max(min, Vector3I.Zero); max = Vector3I.Min(max, storage.Size - Vector3I.One);
            var data = new MyStorageData();
            data.Resize(max - min + Vector3I.One);
            storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max);
            int len = (axis == 0 ? max.X - min.X : axis == 1 ? max.Y - min.Y : max.Z - min.Z) + 1;
            // Walk from the top (outward) end down; the first solid voxel below an open one is the ground.
            double best = double.NaN;
            for (int k = 0; k < len - 1; k++)
            {
                int iHi = sign > 0 ? len - 1 - k : k, iLo = sign > 0 ? iHi - 1 : iHi + 1;
                var pHi = Vector3I.Zero; var pLo = Vector3I.Zero;
                if (axis == 0) { pHi.X = iHi; pLo.X = iLo; } else if (axis == 1) { pHi.Y = iHi; pLo.Y = iLo; } else { pHi.Z = iHi; pLo.Z = iLo; }
                byte cHi = data.Content(ref pHi), cLo = data.Content(ref pLo);
                if (cHi <= 127 && cLo > 127)
                {
                    double t = (cLo - 127.5) / (cLo - cHi);
                    Vector3D lo = corner + new Vector3D(min + pLo), hi = corner + new Vector3D(min + pHi);
                    best = ((lo + (hi - lo) * t) - Centre).Length();
                    break;
                }
            }
            if (double.IsNaN(best)) note = "no ground crossing in a " + len + " m column";
            return best;
        }
    }
}
