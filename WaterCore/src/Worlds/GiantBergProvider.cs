// 2026-11-07 THE GIANT BERG AS THE GAME'S VOXEL DATA: an IMyStorageDataProvider computing GiantBerg's field for any box and level of detail,
// as Keen's own providers do. Every rule here was READ from Sandbox.Game.dll (MyCompositeShapeProvider, the asteroids' provider):
//   - a request is for CONTENT or for MATERIAL, never both at once (ReadRange: Requests(Content) ? ReadContentRange : ReadMaterialRange;
//     the Caverns note of 2026-10-11 found the same in MyOctreeStorage.ReadRangeInternal);
//   - a voxel p of level lod samples the shape at p * (1 << lod) in storage voxels (ComputeContent: minInLod * lodVoxelSize, no half-voxel);
//   - content = (clamp(sd, -1, 1) / -2 + 0.5) * 255, sd = the signed distance (outside +) divided by the level's voxel size
//     (SignedDistanceToContent; MyCsgSphere.SignedDistanceInternal ends "/ lodVoxelSize");
//   - a box the shape misses: content 0 filled (unless detectOnly) and flag EmptyData (8); a box wholly inside: 255 and FullContent (16);
//     otherwise, when detectOnly, nothing written and flags 0; the request's own flags & 3 are or'ed back in;
//   - material: where the content is 0 and the request considers content, 255 (no material), else the voxel's material index;
//   - written at writeOffset + (p - minInLod).
// Registration: MyOctreeStorage registers providers by MyStorageDataProviderAttribute from its own, the game's, Sandbox's and the user
// (mod) assemblies, in its static constructor (RegisterTypes, read from the IL). A plugin is not among them, so the plugin must call
// the private static RegisterTypes(Assembly) with this assembly (Register below). ProviderTypeId: Keen's are 10002, 10042, 10102; ours
// 0x48574742 ("HWGB").
using System;
using System.IO;
using VRage.Voxels;
using VRageMath;

namespace HopelessWorlds
{
    [MyStorageDataProvider(0x48574742)]
    public sealed class GiantBergProvider : IMyStorageDataProvider
    {
        public const int Version = 1;
        public GiantBerg Field { get; private set; }
        /// <summary>The game's voxel material index for each palette entry (Iceberg.Palette order).</summary>
        public byte[] MaterialIndex = { 0, 1, 2, 3 };
        public long ContentReads, MaterialReads, EmptyBoxes, FullBoxes, VoxelsComputed;   // probe
        public GiantBergProvider() { }
        public GiantBergProvider(int seed, byte[] materialIndex) { Field = new GiantBerg(seed); if (materialIndex != null) MaterialIndex = (byte[])materialIndex.Clone(); }

        public static string Register()
        {
            var t = typeof(Sandbox.Engine.Voxels.MyOctreeStorage);
            var m = t.GetMethod("RegisterTypes", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(System.Reflection.Assembly) }, null);
            if (m == null) return "MyOctreeStorage.RegisterTypes(Assembly) not found";
            var byType = (System.Collections.IDictionary)t.GetField("m_attributesByType", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            if (byType.Contains(typeof(GiantBergProvider))) return "already registered";
            m.Invoke(null, new object[] { typeof(GiantBergProvider).Assembly });
            return byType.Contains(typeof(GiantBergProvider)) ? "registered" : "RegisterTypes ran but the provider is not in the table";
        }

        // ---------------------------------------------------------------- saving (the seed and the palette; the field is rebuilt from them)
        public int SerializedSize { get { return 4 + 4 + 1 + MaterialIndex.Length; } }
        public void WriteTo(Stream stream)
        {
            var w = new BinaryWriter(stream); w.Write(Version); w.Write(Field.Seed); w.Write((byte)MaterialIndex.Length); w.Write(MaterialIndex); w.Flush();
        }
        public void ReadFrom(int storageVersion, Stream stream, int size, ref bool isOldFormat)
        {
            var r = new BinaryReader(stream); int v = r.ReadInt32(); int seed = r.ReadInt32(); int n = r.ReadByte(); MaterialIndex = r.ReadBytes(n);
            Field = new GiantBerg(seed); isOldFormat = false;
        }

        // ---------------------------------------------------------------- reading
        void Bounds(int lod, Vector3I min, Vector3I max, out double x0, out double x1, out double y0, out double y1, out double h0, out double h1)
        {
            int s = 1 << lod;
            double ax, ay, ah, bx, by, bh;
            Field.ToBerg(min.X * s - 1, min.Y * s - 1, min.Z * s - 1, out ax, out ay, out ah);
            Field.ToBerg(max.X * s + 1, max.Y * s + 1, max.Z * s + 1, out bx, out by, out bh);
            x0 = ax; x1 = bx; y0 = ay; y1 = by; h0 = ah; h1 = bh;
        }
        int BoxClass(int lod, Vector3I min, Vector3I max)
        {
            double x0, x1, y0, y1, h0, h1; Bounds(lod, min, max, out x0, out x1, out y0, out y1, out h0, out h1);
            return Field.Box(x0, x1, y0, y1, h0, h1);
        }

        MyVoxelRequestFlags ReadContent(MyStorageData target, ref Vector3I writeOffset, int lod, ref Vector3I min, ref Vector3I max, bool detectOnly)
        {
            ContentReads++;
            int c = BoxClass(lod, min, max);
            if (c == 0) { EmptyBoxes++; if (!detectOnly) target.BlockFillContent(writeOffset, writeOffset + (max - min), 0); return MyVoxelRequestFlags.EmptyData; }
            if (c == 1) { FullBoxes++; if (!detectOnly) target.BlockFillContent(writeOffset, writeOffset + (max - min), 255); return MyVoxelRequestFlags.FullContent; }
            if (detectOnly) return 0;
            int s = 1 << lod; var p = new Vector3I(); var q = new Vector3I();
            for (p.Z = min.Z; p.Z <= max.Z; p.Z++)
                for (p.Y = min.Y; p.Y <= max.Y; p.Y++)
                    for (p.X = min.X; p.X <= max.X; p.X++)
                    {
                        double x, y, h; Field.ToBerg(p.X * s, p.Y * s, p.Z * s, out x, out y, out h);
                        double sd = -Field.Inside(x, y, h) / s;
                        q = writeOffset + (p - min);
                        target.Content(ref q, ToContent(sd));
                    }
            VoxelsComputed += (long)(max.X - min.X + 1) * (max.Y - min.Y + 1) * (max.Z - min.Z + 1);
            return 0;
        }
        public static byte ToContent(double sd) { sd = Math.Max(-1, Math.Min(1, sd)); return (byte)((sd / -2 + 0.5) * 255); }

        MyVoxelRequestFlags ReadMaterial(MyStorageData target, ref Vector3I writeOffset, int lod, ref Vector3I min, ref Vector3I max, bool detectOnly, bool considerContent)
        {
            MaterialReads++;
            int c = BoxClass(lod, min, max);
            if (c == 0) { if (!detectOnly) target.BlockFillMaterial(writeOffset, writeOffset + (max - min), 255); return MyVoxelRequestFlags.EmptyData; }
            if (detectOnly) return 0;
            int s = 1 << lod; var p = new Vector3I(); var q = new Vector3I();
            for (p.Z = min.Z; p.Z <= max.Z; p.Z++)
                for (p.Y = min.Y; p.Y <= max.Y; p.Y++)
                    for (p.X = min.X; p.X <= max.X; p.X++)
                    {
                        q = writeOffset + (p - min);
                        if (considerContent && target.Content(ref q) == 0) { target.Material(ref q, 255); continue; }
                        double x, y, h; Field.ToBerg(p.X * s, p.Y * s, p.Z * s, out x, out y, out h);
                        target.Material(ref q, MaterialIndex[Field.MaterialAt(x, y, h, 0)]);
                    }
            return 0;
        }

        public void ReadRange(MyStorageData target, MyStorageDataTypeFlags dataType, ref Vector3I writeOffset, int lodIndex, ref Vector3I minInLod, ref Vector3I maxInLod)
        {
            if (dataType.Requests(MyStorageDataTypeEnum.Content)) ReadContent(target, ref writeOffset, lodIndex, ref minInLod, ref maxInLod, false);
            else ReadMaterial(target, ref writeOffset, lodIndex, ref minInLod, ref maxInLod, false, false);
        }
        public void ReadRange(ref MyVoxelDataRequest req, bool detectOnly = false)
        {
            if (req.RequestedData.Requests(MyStorageDataTypeEnum.Content))
                req.Flags = ReadContent(req.Target, ref req.Offset, req.Lod, ref req.MinInLod, ref req.MaxInLod, detectOnly);
            else
                req.Flags = ReadMaterial(req.Target, ref req.Offset, req.Lod, ref req.MinInLod, ref req.MaxInLod, detectOnly, (req.RequestFlags & MyVoxelRequestFlags.ConsiderContent) != 0);
            req.Flags |= req.RequestFlags & MyVoxelRequestFlags.RequestFlags;
        }

        public ContainmentType Intersect(BoundingBoxI box, int lod)
        {
            int c = BoxClass(lod, box.Min, box.Max);
            return c == 0 ? ContainmentType.Disjoint : c == 1 ? ContainmentType.Contains : ContainmentType.Intersects;
        }
        public bool Intersect(ref LineD line, out double startOffset, out double endOffset) { startOffset = 0; endOffset = 1; return true; }   // conservative: the whole line may touch
        public void DebugDraw(ref MatrixD worldMatrix) { }
        public void ReindexMaterials(System.Collections.Generic.Dictionary<byte, byte> oldToNewIndexMap)
        {
            for (int i = 0; i < MaterialIndex.Length; i++) { byte n; if (oldToNewIndexMap.TryGetValue(MaterialIndex[i], out n)) MaterialIndex[i] = n; }
        }
        public void PostProcess(VrVoxelMesh mesh, MyStorageDataTypeFlags dataTypes) { }
        public void Close() { }
    }
}
