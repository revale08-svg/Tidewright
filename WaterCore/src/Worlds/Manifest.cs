// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE PLANET'S WATER MANIFEST (HHYD), as GaianProphesy's planet model writes it and Hopeless Hydro and Hopeless Water read it.
// The format is described at the top of Hydro's Hydration.cs (v1 rivers, lakes, the ocean mask; v2 the lake outlines; v3 the
// liquids and the climate; v4 who draws each body).
using System;
using System.Collections.Generic;
using System.IO;
using VRageMath;

namespace HopelessWorlds
{
    internal sealed class Manifest
    {
        internal struct Lake { public Vector3D Dir; public double Level; public double Area; public bool Endorheic; public int Outlet; }
        internal struct Node { public Vector3D Dir; public double Surface; public double Q; public double Width; public int Down; public byte Stage; }

        public string Planet, Mark;
        public double R, MinRadius, SeaRadius;
        public int MaskW, MaskH;
        public byte[] Mask;
        public Lake[] Lakes;
        public Node[] Nodes;
        public int Version, LakeW, LakeH;
        public ushort[] LakeIds;                   // v2: lake index + 1 per lat/lon cell (0: none); null in v1
        // v3 (Hopeless Worlds planet model, 2026-10-21): each lake's liquid and the sea's (0 water, 1 methane), whether the
        // sea is salt, and the climate on a lat/lon grid (mean C at each place's ground, the day's range, that ground's
        // height, the lapse rate) -- what the ice needs to know about a place; null and 0 before v3 (all water, no climate)
        public byte[] LakeKind; public byte SeaKind, SeaSalt;
        public int ClimW, ClimH; public float Lapse; public float[] ClimMean, ClimDay, ClimElev;
        public float Datum; public float[] ClimPrecip, ClimPet, ClimWarm;   // 2026-11-03 (0.10.2) PREC: the sea datum; m/yr rain and evaporation, warm-month C
        // v4 (Hopeless Worlds, 2026-10-21): who draws each body -- 1 Hopeless Water (the sea, lakes larger than OwnerArea m^2),
        // 0 Hydro -- and the bloom as liquid kind 2; null before v4 (Hydro draws everything)
        public byte[] LakeOwner; public byte SeaOwner; public float OwnerArea;
        public List<int>[] Up;                     // upstream nodes of each node
        public double[] LakeInflow;                // m^3/s arriving at each lake from the graph
        public double SeaInflow;
        public bool Prophesied;                    // 0.12.0: the river graph is the world's prophesied courses (ProphesyRivers)

        public bool Ocean(Vector3D d)
        {
            if (Mask == null) return false;
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), lon = Math.Atan2(d.X, -d.Z);
            int j = (int)((0.5 - lat / Math.PI) * MaskH), i = (int)((lon + Math.PI) / (2 * Math.PI) * MaskW);
            j = Math.Max(0, Math.Min(MaskH - 1, j)); i = Math.Max(0, Math.Min(MaskW - 1, i));
            long bit = (long)j * MaskW + i;
            return (Mask[bit >> 3] >> (int)(bit & 7) & 1) != 0;
        }

        /// <summary>The liquid at a place: the sea's where the ocean mask says sea, else the lake's whose outline holds it
        /// (0 water, 1 methane; always water before v3).</summary>
        public byte LiquidAt(Vector3D d)
        {
            if (Ocean(d)) return SeaKind;
            if (LakeIds == null || LakeKind == null) return 0;
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), lon = Math.Atan2(d.X, -d.Z);
            int j = Math.Max(0, Math.Min(LakeH - 1, (int)((0.5 - lat / Math.PI) * LakeH))), i = Math.Max(0, Math.Min(LakeW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * LakeW)));
            int id = LakeIds[j * LakeW + i]; return id > 0 && id - 1 < LakeKind.Length ? LakeKind[id - 1] : (byte)0;
        }
        /// <summary>Stage 3 (Hopeless Water's bodies): the lat/lon cell of a direction on a W x H grid (rows from the north pole,
        /// columns from longitude -pi), as the planet's own maps and every grid here use.</summary>
        internal static void Cell(Vector3D d, int w, int h, out int i, out int j)
        {
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), lon = Math.Atan2(d.X, -d.Z);
            j = Math.Max(0, Math.Min(h - 1, (int)((0.5 - lat / Math.PI) * h))); i = Math.Max(0, Math.Min(w - 1, (int)((lon + Math.PI) / (2 * Math.PI) * w)));
        }
        bool OceanBit(int i, int j) { i = ((i % MaskW) + MaskW) % MaskW; if (j < 0 || j >= MaskH) return false; long bit = (long)j * MaskW + i; return (Mask[bit >> 3] >> (int)(bit & 7) & 1) != 0; }
        /// <summary>The ocean mask, or any of its eight neighbours (a coast drawn from the mask is never short: the ground
        /// under the level decides the shore inside it).</summary>
        public bool OceanNear(Vector3D d)
        {
            if (Mask == null) return false;
            int i, j; Cell(d, MaskW, MaskH, out i, out j);
            for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++) if (OceanBit(i + di, j + dj)) return true;
            return false;
        }
        /// <summary>The lake whose outline holds this place (its index), or -1 (none, or before v2).</summary>
        public int LakeAt(Vector3D d)
        {
            if (LakeIds == null) return -1;
            int i, j; Cell(d, LakeW, LakeH, out i, out j);
            return LakeIds[j * LakeW + i] - 1;
        }
        /// <summary>Lake L's outline, or any of its eight neighbours (as OceanNear).</summary>
        public bool LakeNear(Vector3D d, int lake)
        {
            if (LakeIds == null || lake < 0) return false;
            int i, j; Cell(d, LakeW, LakeH, out i, out j);
            for (int dj = -1; dj <= 1; dj++)
            {
                int jj = j + dj; if (jj < 0 || jj >= LakeH) continue;
                for (int di = -1; di <= 1; di++) { int ii = ((i + di) % LakeW + LakeW) % LakeW; if (LakeIds[jj * LakeW + ii] == lake + 1) return true; }
            }
            return false;
        }
        /// <summary>Who draws the body at a place: 1 Hopeless Water, 0 Hydro (and 0 where there is no body, or before v4).</summary>
        public byte OwnerAt(Vector3D d)
        {
            if (LakeOwner == null) return 0;
            if (Ocean(d)) return SeaOwner;
            if (LakeIds == null) return 0;
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), lon = Math.Atan2(d.X, -d.Z);
            int j = Math.Max(0, Math.Min(LakeH - 1, (int)((0.5 - lat / Math.PI) * LakeH))), i = Math.Max(0, Math.Min(LakeW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * LakeW)));
            int id = LakeIds[j * LakeW + i]; return id > 0 && id - 1 < LakeOwner.Length ? LakeOwner[id - 1] : (byte)0;
        }
        /// <summary>The place's climate for the water standing at height surfM (m over the radius): its mean temperature there
        /// (the grid's, moved by the lapse rate from the grid's ground to the water) and the day's range. False before v3.</summary>
        public bool ClimateAt(Vector3D d, double surfM, out double meanC, out double dayRangeC)
        {
            meanC = 15; dayRangeC = 12; if (ClimMean == null) return false;
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), lon = Math.Atan2(d.X, -d.Z);
            int j = Math.Max(0, Math.Min(ClimH - 1, (int)((0.5 - lat / Math.PI) * ClimH))), i = Math.Max(0, Math.Min(ClimW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * ClimW)));
            int q = j * ClimW + i; meanC = ClimMean[q] - Lapse * (surfM - ClimElev[q]); dayRangeC = ClimDay[q]; return true;
        }

        /// <summary>2026-11-03 (rebuilt from 0.10.2): the planet model's rain, evaporation (m/yr) and warm month (C) at a direction
        /// from the centre, from PREC; false when the manifest has none.</summary>
        public bool WaterAt(Vector3D d, out double rainM, out double petM, out double warmC)
        {
            rainM = petM = warmC = double.NaN;
            if (ClimPrecip == null) return false;
            double lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, d.Y))), lon = Math.Atan2(d.X, -d.Z);
            int j = Math.Max(0, Math.Min(ClimH - 1, (int)((0.5 - lat / Math.PI) * ClimH))), i = Math.Max(0, Math.Min(ClimW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * ClimW)));
            int q = j * ClimW + i; rainM = ClimPrecip[q]; petM = ClimPet[q]; warmC = ClimWarm[q]; return true;
        }

        public static Manifest Read(Stream s)
        {
            var r = new BinaryReader(s);
            if (new string(r.ReadChars(4)) != "HHYD") throw new InvalidDataException("not a Hydro manifest");
            int v = r.ReadInt32(); if (v < 1 || v > 4) throw new InvalidDataException("manifest version " + v + " (this Hydro reads 1 to 4)");
            var m = new Manifest();
            int n = r.ReadInt32(); var nb = r.ReadBytes(n);
            for (int i = 0; i < nb.Length; i++) nb[i] ^= 0x5A;
            m.Mark = System.Text.Encoding.UTF8.GetString(nb);
            int slash = m.Mark.IndexOf('/'); m.Planet = slash > 0 ? m.Mark.Substring(0, slash) : m.Mark;
            m.R = r.ReadDouble(); m.MinRadius = r.ReadDouble(); m.SeaRadius = r.ReadDouble();
            m.MaskW = r.ReadInt32(); m.MaskH = r.ReadInt32();
            int bytes = (int)(((long)m.MaskW * m.MaskH + 7) / 8);
            m.Mask = r.ReadBytes(bytes);
            if (m.Mask.Length != bytes) throw new InvalidDataException("manifest ends inside the ocean mask");
            m.Lakes = new Lake[r.ReadInt32()];
            for (int k = 0; k < m.Lakes.Length; k++)
                m.Lakes[k] = new Lake { Dir = Vector3D.Normalize(new Vector3D(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())), Level = r.ReadDouble(), Area = r.ReadSingle(), Endorheic = r.ReadByte() != 0, Outlet = r.ReadInt32() };
            m.Nodes = new Node[r.ReadInt32()];
            for (int k = 0; k < m.Nodes.Length; k++)
                m.Nodes[k] = new Node { Dir = Vector3D.Normalize(new Vector3D(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())), Surface = r.ReadDouble(), Q = r.ReadSingle(), Width = r.ReadSingle(), Down = r.ReadInt32(), Stage = r.ReadByte() };
            if (v >= 2)
            {
                // v2 (Gaian, 2026-10-18; gaian/lake_mask.py): the lakes' outlines on the ocean mask's lat/lon grid, run-length
                // rows of lake index + 1 -- what the far layer draws lakes from (FarInland.cs).
                if (new string(r.ReadChars(4)) != "LAKM") throw new InvalidDataException("manifest v2 without its lake mask");
                m.LakeW = r.ReadInt32(); m.LakeH = r.ReadInt32();
                if (m.LakeW <= 0 || m.LakeH <= 0 || (long)m.LakeW * m.LakeH > 64L << 20) throw new InvalidDataException("lake mask " + m.LakeW + " x " + m.LakeH);
                m.LakeIds = new ushort[m.LakeW * m.LakeH];
                for (int j = 0; j < m.LakeH; j++)
                {
                    int runs = r.ReadInt32();
                    for (int q = 0; q < runs; q++)
                    {
                        int s0 = r.ReadInt32(), len = r.ReadInt32(); ushort id = r.ReadUInt16();
                        if (s0 < 0 || len < 0 || s0 + len > m.LakeW || id == 0 || id > m.Lakes.Length) throw new InvalidDataException("lake mask row " + j + ": run " + s0 + "+" + len + " of lake " + id);
                        for (int i = s0; i < s0 + len; i++) m.LakeIds[j * m.LakeW + i] = id;
                    }
                }
            }
            if (v >= 3)
            {
                if (new string(r.ReadChars(4)) != "LIQK") throw new InvalidDataException("manifest v3 without its liquids");
                int nk = r.ReadInt32(); if (nk != m.Lakes.Length) throw new InvalidDataException("liquids for " + nk + " lakes, the manifest has " + m.Lakes.Length);
                m.LakeKind = r.ReadBytes(nk); m.SeaKind = r.ReadByte(); m.SeaSalt = r.ReadByte();
                if (new string(r.ReadChars(4)) != "CLIM") throw new InvalidDataException("manifest v3 without its climate");
                m.ClimW = r.ReadInt32(); m.ClimH = r.ReadInt32(); m.Lapse = r.ReadSingle();
                if (m.ClimW <= 0 || m.ClimH <= 0 || (long)m.ClimW * m.ClimH > 16L << 20) throw new InvalidDataException("climate grid " + m.ClimW + " x " + m.ClimH);
                int cn = m.ClimW * m.ClimH; m.ClimMean = new float[cn]; m.ClimDay = new float[cn]; m.ClimElev = new float[cn];
                for (int q = 0; q < cn; q++) { m.ClimMean[q] = r.ReadSingle(); m.ClimDay[q] = r.ReadSingle(); m.ClimElev[q] = r.ReadSingle(); }
            }
            if (v >= 4)
            {
                if (new string(r.ReadChars(4)) != "OWNR") throw new InvalidDataException("manifest v4 without its owners");
                m.OwnerArea = r.ReadSingle();
                int no = r.ReadInt32(); if (no != m.Lakes.Length) throw new InvalidDataException("owners for " + no + " lakes, the manifest has " + m.Lakes.Length);
                m.LakeOwner = r.ReadBytes(no); m.SeaOwner = r.ReadByte();
            }
            // 2026-11-03 (0.10.2): PREC after the owners, when the model wrote one (an older v4 file simply ends here)
            if (v >= 4 && s.CanSeek && s.Length - s.Position >= 16)
            {
                string tag = new string(r.ReadChars(4));
                if (tag == "PREC")
                {
                    m.Datum = r.ReadSingle();
                    int pw = r.ReadInt32(), ph = r.ReadInt32();
                    if (pw != m.ClimW || ph != m.ClimH) throw new InvalidDataException("rain grid " + pw + " x " + ph + ", climate grid " + m.ClimW + " x " + m.ClimH);
                    int pn = pw * ph;
                    m.ClimPrecip = new float[pn]; m.ClimPet = new float[pn]; m.ClimWarm = new float[pn];
                    for (int q = 0; q < pn; q++) { m.ClimPrecip[q] = r.ReadSingle(); m.ClimPet[q] = r.ReadSingle(); m.ClimWarm[q] = r.ReadSingle(); }
                }
            }
            m.Version = v;
            m.Link();
            return m;
        }

        internal void Link()
        {
            Up = new List<int>[Nodes.Length];
            for (int k = 0; k < Nodes.Length; k++) Up[k] = new List<int>();
            LakeInflow = new double[Lakes.Length]; SeaInflow = 0;
            for (int l = 0; l < Lakes.Length; l++)
                if (Lakes[l].Outlet >= Nodes.Length) throw new InvalidDataException("lake " + l + " flows out at node " + Lakes[l].Outlet + ", past the end");
            for (int k = 0; k < Nodes.Length; k++)
            {
                int d = Nodes[k].Down;
                if (d >= Nodes.Length) throw new InvalidDataException("node " + k + " flows to node " + d + ", past the end");
                if (d >= 0) Up[d].Add(k);
                else if (d == -1) SeaInflow += Nodes[k].Q;
                else { int l = -2 - d; if (l >= Lakes.Length) throw new InvalidDataException("node " + k + " flows to lake " + l + ", past the end"); LakeInflow[l] += Nodes[k].Q; }
            }
        }
    }

}
