// 2026-11-07 AN ICEBERG INTO THE GAME'S VOXELS (game-free: VRage types only, so the checks run it offline under mono).
// The Overlord's generator (Iceberg.Make) gives a box of Keen content (z up); the game keeps a voxel map as a cube storage with Y up.
// This file is the one place that turns the one into the other:
//   - the cube side: a power of two holding the box (MyOctreeStorage is a power-of-two octree; the game's own empty storages are
//     made the same way: new MyOctreeStorage(null, size), read from Sandbox.Game.dll);
//   - storage voxel (X, Y, Z) = (OX + x, OY + z, OZ + (NY - 1 - y)): z goes to Y (up); y is turned over so that the berg is NOT a
//     mirror image (body x, y, z are right-handed; the voxel map's Right, Up, Backward must be too -- see World);
//   - the world matrix (MyVoxelBase.InitVoxelMap, read from the IL: the translation is the CENTRE of the cube, the local box is
//     -half .. +half; we pass useVoxelOffset false, because that option adds 0.5 m to all three WORLD axes, which is wrong for a turned map):
//     Up = the planet's up at the berg, Right = the berg's heading (the yaw from Hopeless Cosmos), Backward = Right x Up;
//   - the waterline layer (the generator's WaterZ) at the sea's radius, lifted when the berg is grounded (Lift).
// Accuracy: the game samples a voxel at its corner or its centre depending on the path (half a voxel, 0.5 m); the sea's curve under a
// 320 m berg on a 60 km planet is L^2 / 8R = 0.2 m. Both are below one voxel and are not corrected.
using System;
using VRage.Voxels;
using VRageMath;

namespace HopelessWorlds
{
    public static class BergPlace
    {
        /// <summary>Where the berg's box sits in the cube storage.</summary>
        public struct Layout
        {
            public int S, OX, OY, OZ;
            public override string ToString() { return "cube " + S + ", box at (" + OX + ", " + OY + ", " + OZ + ")"; }
        }

        /// <summary>GAME CHOICE: a grounded berg sinks this far into the sea floor, so no light shows under its keel.</summary>
        public const double Embed = 1.0;

        public static Layout Lay(IcebergBody b)
        {
            int need = Math.Max(b.NX, Math.Max(b.NY, b.NZ)) + 2, s = 32;
            while (s < need) s <<= 1;
            return new Layout { S = s, OX = (s - b.NX) / 2, OY = (s - b.NZ) / 2, OZ = (s - b.NY) / 2 };
        }

        /// <summary>The storage voxel of a body voxel.</summary>
        public static Vector3I ToStorage(Layout L, IcebergBody b, int x, int y, int z) { return new Vector3I(L.OX + x, L.OY + z, L.OZ + (b.NY - 1 - y)); }

        /// <summary>Writes the berg into a storage, in slabs of `slab` body layers (a VeryLarge berg is too big for one MyStorageData).
        /// paletteToGame: the game's voxel material index for each Iceberg.Palette entry. Returns the voxels written.</summary>
        public static long Write(IcebergBody b, Layout L, VRage.Game.Voxels.IMyStorage storage, byte[] paletteToGame, int slab = 32)
        {
            long n = 0; var d = new MyStorageData(); var p = new Vector3I();
            for (int z0 = 0; z0 < b.NZ; z0 += slab)
            {
                int z1 = Math.Min(b.NZ, z0 + slab);
                var min = new Vector3I(L.OX, L.OY + z0, L.OZ); var max = new Vector3I(L.OX + b.NX - 1, L.OY + z1 - 1, L.OZ + b.NY - 1);
                d.Resize(max - min + 1);
                for (int z = z0; z < z1; z++)
                    for (int y = 0; y < b.NY; y++)
                        for (int x = 0; x < b.NX; x++)
                        {
                            int i = x + b.NX * (y + b.NY * z);
                            p.X = x; p.Y = z - z0; p.Z = b.NY - 1 - y;
                            d.Content(ref p, b.Content[i]);
                            d.Material(ref p, paletteToGame[b.Material[i]]);
                        }
                storage.WriteRange(d, MyStorageDataTypeFlags.ContentAndMaterial, min, max, true, false);
                n += (long)b.NX * b.NY * (z1 - z0);
            }
            return n;
        }

        /// <summary>The berg's heading in the plane of the sea: east/north from the planet's up (world Y is the reference, X near the poles),
        /// turned by the yaw. Right-handed: right x up = backward.</summary>
        public static void Basis(Vector3D up, double yaw, out Vector3D right, out Vector3D backward)
        {
            up = Vector3D.Normalize(up);
            var refAxis = Math.Abs(up.Y) < 0.99 ? Vector3D.Up : Vector3D.Right;
            var east = Vector3D.Normalize(Vector3D.Cross(refAxis, up)); var north = Vector3D.Cross(up, east);
            right = Vector3D.Normalize(north * Math.Cos(yaw) + east * Math.Sin(yaw));
            backward = Vector3D.Cross(right, up);
        }

        /// <summary>The voxel map's world matrix: the box's middle at the waterline layer goes to centre + up * (seaR + lift).</summary>
        public static MatrixD World(Vector3D centre, Vector3D up, double yaw, double seaR, double lift, IcebergBody b, Layout L)
        {
            up = Vector3D.Normalize(up); Vector3D right, back; Basis(up, yaw, out right, out back);
            var m = MatrixD.Identity; m.Right = right; m.Up = up; m.Backward = back;
            var anchor = ToStorage(L, b, b.NX / 2, b.NY / 2, b.WaterZ);
            var local = new Vector3D(anchor) - L.S * 0.5;
            var target = centre + up * (seaR + lift);
            m.Translation = target - (right * local.X + up * local.Y + back * local.Z);
            return m;
        }

        /// <summary>The world point of a body voxel (checks and probes).</summary>
        public static Vector3D BodyToWorld(MatrixD w, Layout L, IcebergBody b, double x, double y, double z)
        {
            var local = new Vector3D(L.OX + x, L.OY + z, L.OZ + (b.NY - 1 - y)) - L.S * 0.5;
            return Vector3D.Transform(local, w);
        }

        /// <summary>A grounded berg's lift: when its keel (Draft below the waterline) is deeper than the water, it stands on the floor with
        /// Embed metres in it, and its waterline rises out of the sea. 0 when it floats.</summary>
        public static double Lift(double draft, double waterDepth) { return Math.Max(0, draft - waterDepth - Embed); }

        /// <summary>A giant berg (GiantBergProvider): the storage's middle (x, z) at the waterline (Y = WaterY) goes to the sea.</summary>
        public static MatrixD GiantWorld(Vector3D centre, Vector3D up, double yaw, double seaR, int size, double waterY)
        {
            up = Vector3D.Normalize(up); Vector3D right, back; Basis(up, yaw, out right, out back);
            var m = MatrixD.Identity; m.Right = right; m.Up = up; m.Backward = back;
            m.Translation = centre + up * seaR - up * (waterY - size * 0.5);
            return m;
        }
    }
}
