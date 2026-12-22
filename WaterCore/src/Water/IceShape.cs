// 2026-10-28 THE SHAPE OF A FROZEN LAKE'S SURFACE (owner: "I would also like some of the physical characteristics of frozen lakes to come into
// play in the surface ... I want all of it except for the season changes"). Game-free: VoxelIce asks it for each 1 m column of a window;
// test/IceScene runs the same code. Every feature is a function of the column's place on the planet (planet-centred coordinates), so it is
// the same in every window, every session, and the same where two windows meet.
// Researched 2026-10-28:
//   - PRESSURE RIDGES (MN DNR "ice formations"; Nordic Skaters "pressure ridges"; CRREL report 259): ice expands as it warms, buckles and
//     pushes up broken plates in long lines across the lake, a few inches to over 10 ft high (here 0.6 - 2.4 m); about half buckle DOWN
//     instead (up to 2 ft under water: the ice is flooded there, here 0.4 m), and there can be open water beside them.
//   - SHORE (TIDE) CRACK: the ice floats and goes up and down with the water; where it is held by the shore it hinges -- a crack along the
//     shore a few metres out (here 2.5 - 5.5 m), a groove in the surface (0.5 m).
//   - ICE SHOVE (Wikipedia "Ice shove"; Nordic Skaters): on a gentle sandy shore the expanding ice is pushed up the beach in piles of slabs
//     (here up to 2.4 m high, up to 14 m inland, where the shore rises less than 10 degrees, along about two fifths of such shores).
//   - GAS HOLES (MN DNR): gas from rotting plants on the bed carries warmer bottom water up and melts a hole, a few inches at the top and
//     several feet under it -- here open holes 0.7 - 1.5 m across in water 1.5 - 10 m deep, one in about 5,000 m2.
//   - 2026-10-29 VARYING THICKNESS (owner: "All of them" -- the list's "varying ice thickness + thin ice"): ice is thinner over SPRINGS
//     (groundwater comes in at about 4-10 C: open or skim-iced holes, the ice thin for tens of metres round -- MN DNR "ice safety": "springs,
//     currents ... cause thin ice"; Ashton, "River and Lake Ice Engineering": heat flux from inflow), round GAS HOLES (the warm water they
//     carry up thins the ice a few metres round), and in broad patches (+-10%: snow insulates unevenly). Thin ice (under 60% of the lake's)
//     is clear and dark (no snow stays on it: it is wet), the material HopelessLakeIceThin; it holds less (Gold's load from the local
//     thickness: VoxelIce.Load).
//   - THE MATERIALS (LakeIce): black ice in two seeds, snow ice, and snow ice with lake stars (stars only where snow lies), in patches.
using System;
using VRageMath;

namespace HopelessWater
{
    internal static class IceShape
    {
        internal const int KBase = 0, KRidge = 1, KFold = 2, KLead = 3, KHole = 4, KHoleRim = 5, KCrack = 6, KShove = 7, KSpring = 8, KThin = 9;
        internal static readonly string[] KindNames = { "plain", "ridge", "ridge folded down (flooded)", "open lead", "gas hole", "gas hole rim", "shore crack", "ice shove", "spring (open water)", "thin ice" };

        // the sizes (metres)
        internal const double RidgeSpacing = 260, RidgeWidth = 2.2, RidgeMin = 0.6, RidgeMax = 2.4, FoldDepth = 0.4, FoldWidth = 1.2;
        internal const double CrackGroove = 0.5, CrackHalf = 0.75, CrackMin = 2.5, CrackMax = 5.5;
        internal const double ShoveMaxRise = 1.6, ShoveMaxSlope = 0.18, ShoveReach = 14, ShoveMin = 0.6, ShoveMax = 2.4;
        internal const double HoleCell = 14, HoleChance = 0.015, HoleMinDepth = 1.5, HoleMaxDepth = 10;
        internal const double SpringCell = 160, SpringChance = 0.12, SpringOpenMin = 1.5, SpringOpenMax = 4, SpringReach = 25, SpringMinDepth = 0.4;
        internal const double HoleThinReach = 3, ThinShare = 0.6, SpringFloor = 0.15, HoleFloor = 0.4;

        internal struct Plan { public bool Ice, Near; public double Top, Bottom, H; public int Mat, Kind; }   // H: the real ice here (m)   // Near: slabs may reach this column (Blocks)

        // ------------------------------------------------------------------ noise on the planet (planet-centred metres)

        static double Hash(long x, long y, long z, int seed)
        {
            return Mix((ulong)(x * 73856093L) ^ (ulong)(y * 19349663L) ^ (ulong)(z * 83492791L) ^ ((ulong)seed * 0x9E3779B97F4A7C15UL));
        }

        static double Mix(ulong h)
        {
            h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33;
            return (h >> 11) * (1.0 / 9007199254740992.0);
        }

        static readonly double[] _rot = MakeRot();
        static double[] MakeRot()
        {
            var r = new double[128 * 4];
            for (int seed = 0; seed < 128; seed++)
            {
                double ra = 0.61 + seed * 0.37, rb = 1.13 + seed * 0.71;
                r[4 * seed] = Math.Cos(ra); r[4 * seed + 1] = Math.Sin(ra); r[4 * seed + 2] = Math.Cos(rb); r[4 * seed + 3] = Math.Sin(rb);
            }
            return r;
        }
        static void Rot(int seed, out double ca, out double sa, out double cb, out double sb)
        {
            if (seed >= 0 && seed < 128) { int k = 4 * seed; ca = _rot[k]; sa = _rot[k + 1]; cb = _rot[k + 2]; sb = _rot[k + 3]; return; }
            double ra = 0.61 + seed * 0.37, rb = 1.13 + seed * 0.71; ca = Math.Cos(ra); sa = Math.Sin(ra); cb = Math.Cos(rb); sb = Math.Sin(rb);
        }

        /// <summary>Value noise 0..1 with cells of scale metres. MEASURED (icescene top map, 2026-10-28): on the planet's own axes its cells
        /// drew square patches and straight edges; the lattice is turned (a fixed rotation, another for each seed) so no edge follows an axis.</summary>
        internal static double Noise(Vector3D p, double scale, int seed)
        {
            // 2026-10-28 performance pass: the rotation's sines and cosines made once a seed (the same numbers: Rot), the lattice's products
            // once a corner pair -- the same arithmetic in the same order as before, so every value is the same to the last bit (IceScene bench)
            double ca, sa, cb, sb; Rot(seed, out ca, out sa, out cb, out sb);
            double rx = ca * p.X - sa * p.Y, ry = sa * p.X + ca * p.Y, rz = p.Z;          // about z, then about x
            double ry2 = cb * ry - sb * rz, rz2 = sb * ry + cb * rz;
            double x = rx / scale, y = ry2 / scale, z = rz2 / scale;
            long ix = (long)Math.Floor(x), iy = (long)Math.Floor(y), iz = (long)Math.Floor(z);
            double fx = x - ix, fy = y - iy, fz = z - iz;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
            ulong hs = (ulong)seed * 0x9E3779B97F4A7C15UL;
            ulong hx0 = (ulong)(ix * 73856093L), hx1 = (ulong)((ix + 1) * 73856093L), hy0 = (ulong)(iy * 19349663L), hy1 = (ulong)((iy + 1) * 19349663L);
            ulong hz0 = (ulong)(iz * 83492791L), hz1 = (ulong)((iz + 1) * 83492791L);
            double gx = 1 - fx, gy = 1 - fy, gz = 1 - fz;
            double v = 0;
            v += Mix(hx0 ^ hy0 ^ hz0 ^ hs) * gx * gy * gz;
            v += Mix(hx1 ^ hy0 ^ hz0 ^ hs) * fx * gy * gz;
            v += Mix(hx0 ^ hy1 ^ hz0 ^ hs) * gx * fy * gz;
            v += Mix(hx1 ^ hy1 ^ hz0 ^ hs) * fx * fy * gz;
            v += Mix(hx0 ^ hy0 ^ hz1 ^ hs) * gx * gy * fz;
            v += Mix(hx1 ^ hy0 ^ hz1 ^ hs) * fx * gy * fz;
            v += Mix(hx0 ^ hy1 ^ hz1 ^ hs) * gx * fy * fz;
            v += Mix(hx1 ^ hy1 ^ hz1 ^ hs) * fx * fy * fz;
            return v;
        }

        internal static double Fbm(Vector3D p, double scale, int octaves, int seed)
        {
            double v = 0, amp = 1, tot = 0;
            for (int k = 0; k < octaves; k++) { v += amp * Noise(p, scale, seed + k); tot += amp; amp *= 0.5; scale *= 0.5; }
            return v / tot;
        }

        /// <summary>A 1 m cell's own random number (the voxels' cells: blocks of a ridge, slabs of a shove).</summary>
        static double Cell(Vector3D p, int seed) { return Hash((long)Math.Floor(p.X), (long)Math.Floor(p.Y), (long)Math.Floor(p.Z), seed); }

        // ------------------------------------------------------------------ the materials

        /// <summary>Which of LakeIce's variants a column is: snow ice where a broad field is high (about a fifth), lake stars in the heart
        /// of some snow patches, else black ice in two seeds in patches (so its 32 m tile never repeats in a row).</summary>
        internal static int Material(Vector3D p) { return Material(p, 1); }
        /// <summary>2026-10-29 snow 0..1: how far the winter's snow has come (IceSeason: none on new black ice, all of it after NewDays) --
        /// the snow patches grow from the heart of the broad field outwards.</summary>
        internal static int Material(Vector3D p, double snow)
        {
            p += new Vector3D(Noise(p, 37, 54) - 0.5, Noise(p, 37, 55) - 0.5, Noise(p, 37, 56) - 0.5) * 40;   // ragged edges, as wind leaves snow
            double s = Fbm(p, 110, 3, 51);
            if (s > 0.60 + 0.3 * (1 - Math.Max(0, Math.Min(1, snow)))) return s > 0.66 && Noise(p, 50, 52) > 0.55 ? LakeIce.Star : LakeIce.Snow;
            return Fbm(p, 45, 2, 53) > 0.5 ? LakeIce.Black2 : LakeIce.Black;
        }

        // ------------------------------------------------------------------ frozen water

        /// <summary>A column over frozen lake water: p its point (planet-centred), up the planet's up there, e1/e2 across, level the water's
        /// radius, iceTop the crust's top (level + freeboard), iceH the real ice, ground the bed, slope the bed's slope (m/m, NaN: not
        /// known -- no shore crack).</summary>
        /// <summary>2026-10-29 THE SEASON (worlds/IceSeason, our own -- owner): Snow how far the winter's snow has come (0 on new black ice,
        /// 1 after IceSeason.NewDays); Rot how far spring has candled it (0..1). Winter: Snow 1, Rot 0 (the surface as before the seasons).</summary>
        internal struct Season { public double Snow, Rot; }
        internal static readonly Season Winter = new Season { Snow = 1, Rot = 0 };
        internal static Season SeasonOf(int stage, double daysFrozen, double rot)
        {
            return new Season { Snow = stage == HopelessWorlds.IceSeason.New ? Math.Max(0, Math.Min(1, daysFrozen / HopelessWorlds.IceSeason.NewDays)) : 1, Rot = stage == HopelessWorlds.IceSeason.Spring ? rot : 0 };
        }

        internal static Plan Water(Vector3D p, Vector3D up, Vector3D e1, Vector3D e2, double level, double iceTop, double iceH, double ground, double slope)
        {
            return Water(p, up, e1, e2, level, iceTop, iceH, ground, slope, Winter);
        }

        internal static Plan Water(Vector3D p, Vector3D up, Vector3D e1, Vector3D e2, double level, double iceTop, double iceH, double ground, double slope, Season season)
        {
            var P = WaterPlan(p, up, e1, e2, level, iceTop, iceH, ground, slope, season.Snow);
            // spring: the ice candles -- grey rotten ice spreading over it as it rots (the snow on it gone first), the thin wet ice stays dark
            if (season.Rot > 0 && P.Mat != LakeIce.Thin && (LakeIce.IsSnow(P.Mat) || Noise(p, 30, 91) < 0.35 + 0.65 * season.Rot)) P.Mat = LakeIce.Candled;
            return P;
        }

        static Plan WaterPlan(Vector3D p, Vector3D up, Vector3D e1, Vector3D e2, double level, double iceTop, double iceH, double ground, double slope, double snow)
        {
            var P = new Plan { Ice = true, Top = iceTop, Mat = Material(p, snow), Kind = KBase };
            double depth = level - ground;
            // gas holes: the 14 m cells round p, each with a hole by chance at its own point
            double hr, hd; bool hole = HoleNear(p, up, depth, out hr, out hd);
            if (hole && hd < hr) { P.Ice = false; P.Kind = KHole; P.Bottom = VoxelIce.Bottom(iceTop, iceH); return P; }
            if (hole && hd < hr + 1.2) { P.Mat = LakeIce.Black; P.Kind = KHoleRim; }          // the warm water thinned the ice round it: no snow
            // 2026-10-29 the thickness here: springs, the gas hole's warm water, broad patches
            bool open; double share = Share(p, up, depth, hole, hr, hd, out open);
            P.H = iceH * share; P.Bottom = VoxelIce.Bottom(iceTop, P.H);
            if (open) { P.Ice = false; P.Kind = KSpring; return P; }
            if (share < ThinShare) { P.Mat = LakeIce.Thin; if (P.Kind == KBase) P.Kind = KThin; }   // thin, wet ice: clear and dark, no snow
            // (a ridge that crosses it stays: its slabs are the cells' own -- SlabOf -- and do not know the thickness)
            // pressure ridges: the lines where a broad field crosses its middle; the distance to the line from the field's gradient
            if (depth > 0.8 && Noise(p, 420, 32) > 0.45)
            {
                double F = Fbm(p, RidgeSpacing, 2, 31) - 0.5;
                double dist = Math.Abs(F) > RidgeFar * (RidgeWidth + SlabReach) ? double.PositiveInfinity : RidgeDist(p, e1, e2, F);
                if (dist < RidgeWidth + SlabReach) P.Near = true;
                if (dist < RidgeWidth)
                {
                    P.Mat = LakeIce.Black;                                                   // broken plates of clear ice, no snow on them
                    if (Noise(p, 40, 33) < 0.3)
                    {   // buckled down: flooded; here and there open
                        if (dist < FoldWidth)
                        {
                            if (Noise(p, 24, 34) < 0.35) { P.Ice = false; P.Kind = KLead; return P; }
                            P.Top = level - FoldDepth; P.Kind = KFold;
                        }
                        return P;
                    }
                    double H = RidgeMin + (RidgeMax - RidgeMin) * Noise(p, 45, 35), tent = 1 - dist / RidgeWidth;
                    P.Top += MoundShare * H * tent; P.Kind = KRidge;               // a low mound of rubble; the plates on it: Blocks
                    return P;
                }
            }
            return Crack(P, p, depth, slope);
        }

        /// <summary>The shore crack: a groove where the ice hinges, CrackMin..CrackMax out from the shore (the distance from the depth and the slope).</summary>
        static Plan Crack(Plan P, Vector3D p, double depth, double slope)
        {
            if (!double.IsNaN(slope) && depth < 4)
            {
                double out_ = depth / Math.Max(slope, 0.02), at = CrackMin + (CrackMax - CrackMin) * Noise(p, 60, 37);
                if (Math.Abs(out_ - at) < CrackHalf) { P.Top -= CrackGroove; P.Mat = LakeIce.Black; P.Kind = KCrack; }   // water seeps up: the snow there is gone
            }
            return P;
        }

        /// <summary>The nearest gas hole round p (on the water sphere; depth: the water there): its radius r and the distance d across to its
        /// middle. False: none within reach (or no holes at this depth).</summary>
        static bool HoleNear(Vector3D p, Vector3D up, double depth, out double r, out double d)
        {
            r = 0; d = double.PositiveInfinity; bool any = false;
            if (depth < HoleMinDepth || depth > HoleMaxDepth) return false;
            long cx = (long)Math.Floor(p.X / HoleCell), cy = (long)Math.Floor(p.Y / HoleCell), cz = (long)Math.Floor(p.Z / HoleCell);
            for (long i = cx - 1; i <= cx + 1; i++) for (long j = cy - 1; j <= cy + 1; j++) for (long k = cz - 1; k <= cz + 1; k++)
            {
                if (Hash(i, j, k, 61) >= HoleChance) continue;
                var c = new Vector3D((i + Hash(i, j, k, 62)) * HoleCell, (j + Hash(i, j, k, 63)) * HoleCell, (k + Hash(i, j, k, 64)) * HoleCell);
                var dv = p - c; double vert = Vector3D.Dot(dv, up);
                if (Math.Abs(vert) > HoleCell) continue;
                dv -= up * vert;
                double rr = 0.35 + 0.4 * Hash(i, j, k, 65), dh = dv.Length();
                if (dh - rr < d - r) { d = dh; r = rr; any = true; }
            }
            return any;
        }

        /// <summary>The nearest spring round p: its open radius r and the distance d across to it. Springs: one 160 m cell in eight has one,
        /// where the water is at least SpringMinDepth deep.</summary>
        internal static bool SpringNear(Vector3D p, Vector3D up, double depth, out double r, out double d)
        {
            r = 0; d = double.PositiveInfinity; bool any = false;
            if (depth < SpringMinDepth) return false;
            long cx = (long)Math.Floor(p.X / SpringCell), cy = (long)Math.Floor(p.Y / SpringCell), cz = (long)Math.Floor(p.Z / SpringCell);
            for (long i = cx - 1; i <= cx + 1; i++) for (long j = cy - 1; j <= cy + 1; j++) for (long k = cz - 1; k <= cz + 1; k++)
            {
                if (Hash(i, j, k, 81) >= SpringChance) continue;
                var c = new Vector3D((i + Hash(i, j, k, 82)) * SpringCell, (j + Hash(i, j, k, 83)) * SpringCell, (k + Hash(i, j, k, 84)) * SpringCell);
                var dv = p - c; double vert = Vector3D.Dot(dv, up);
                if (Math.Abs(vert) > SpringCell) continue;
                dv -= up * vert;
                double rr = SpringOpenMin + (SpringOpenMax - SpringOpenMin) * Hash(i, j, k, 85), dh = dv.Length();
                if (dh - rr < d - r) { d = dh; r = rr; any = true; }
            }
            return any;
        }

        /// <summary>The ice here as a share of the lake's (0..1.1): springs (open within their radius, SpringFloor at its edge, the lake's
        /// SpringReach out), round gas holes (HoleFloor at the rim, the lake's HoleThinReach out), broad patches +-10%.</summary>
        internal static bool NoThickness;                                  // test only (IceScene NO_THICKNESS=1): the ice the lake's everywhere, as before 2026-10-29
        static double Share(Vector3D p, Vector3D up, double depth, bool hole, double hr, double hd, out bool open)
        {
            open = false;
            if (NoThickness) return 1;
            double f = 0.9 + 0.2 * Noise(p, 80, 71);
            double sr, sd;
            if (SpringNear(p, up, depth, out sr, out sd))
            {
                if (sd < sr) { open = true; return 0; }
                double t = (sd - sr) / (SpringReach - sr);
                if (t < 1) { t = t * t * (3 - 2 * t); f *= SpringFloor + (1 - SpringFloor) * t; }
            }
            if (hole)
            {
                double t = (hd - hr) / HoleThinReach;
                if (t < 1) { t = Math.Max(0, t); t = t * t * (3 - 2 * t); f *= HoleFloor + (1 - HoleFloor) * t; }
            }
            return f;
        }

        /// <summary>Game-free: the real ice at p over water depth deep, for a lake whose ice is iceH (VoxelIce.Load: Gold's load). 0: open.</summary>
        internal static double Thickness(Vector3D p, Vector3D up, double depth, double iceH)
        {
            double hr, hd; bool hole = HoleNear(p, up, depth, out hr, out hd);
            if (hole && hd < hr) return 0;
            bool open; double f = Share(p, up, depth, hole, hr, hd, out open);
            return open ? 0 : iceH * f;
        }

        // ------------------------------------------------------------------ the shore

        /// <summary>A dry column by a frozen lake whose water is at level: ice shove piled up the beach, or nothing (Ice false).</summary>
        internal static Plan Land(Vector3D p, double level, double ground, double slope)
        {
            var P = new Plan { Ice = false, Kind = KBase, Mat = LakeIce.Black };
            double rise = ground - level;
            if (rise < 0 || rise > ShoveMaxRise || double.IsNaN(slope) || slope > ShoveMaxSlope) return P;
            double inland = rise / Math.Max(slope, 0.01);
            if (inland > ShoveReach + SlabReach || Noise(p, 70, 41) < 0.5) return P;
            P.Near = true;
            double H = ShoveLift(p, inland);
            if (H < 0.5) return P;
            P.Ice = true; P.Top = ground + MoundShare * H; P.Bottom = ground - VoxelIce.MinThick; P.Kind = KShove;   // a low mound; the slabs on it: Blocks
            return P;
        }

        // ------------------------------------------------------------------ the slabs (ridges and shove)

        /// <summary>2026-10-28 (icescene render: a ridge drawn as a smooth hump -- the crust's 2 m falloff, VoxelIce.Content, rounds anything
        /// on it): ridges and shove are broken PLATES standing at steep angles (Nordic Skaters; MN DNR "shelf ice"). Each 2 m cell of the planet
        /// may hold one slab: a plate 0.9-1.4 m thick (thinner is not drawn by the 1 m voxels), 1.8-3.2 m across, tilted 25-75 degrees,
        /// standing on the ridge or the shove as high as the ridge or the pile is there. A slab is the cell's own -- from its centre on the
        /// level sphere -- so every window and column draws the same one. Its content falls off over SlabFalloff (sharp faces, the mesher's
        /// least squares makes them flat).</summary>
        internal const double SlabCell = 2.0, SlabFalloff = 0.5, SlabReach = 2.0, MoundShare = 0.35;

        sealed class Slab { public Vector3D C, N, A, B; public double T, L; }
        static readonly System.Collections.Generic.Dictionary<long, Slab> _slabs = new System.Collections.Generic.Dictionary<long, Slab>();
        static readonly Slab NoSlab = new Slab();
        internal static long SlabsMade, SlabCells;
        internal static void ClearSlabs() { lock (_slabs) _slabs.Clear(); }   // 2026-10-29: VoxelIce's worker reads the cache; a session end clears it

        /// <summary>2026-10-28 performance pass: the most the ridge field's slope across the surface can be, per metre -- a value noise's slope
        /// along a lattice axis is at most 1.5 (smoothstep's) x its range (1) / its cell; |gradient| at most sqrt 3 of that; the two octaves
        /// (cells 260 and 130 m, the second at half weight, the sum over 1.5): sqrt 3 (1/260 + 0.5/130) = 0.01332; the finite differences along
        /// two directions at most sqrt 2 of it: 0.01884; and 1 % for rounding. Where |F| is over RidgeFar x d the line is farther than d: its
        /// slope (4 more fields) is not worked out. The same columns, the same plans (IceScene bench: every voxel as before).</summary>
        internal const double RidgeFar = 0.01884 * 1.01;

        internal static double RidgeDist(Vector3D p, Vector3D e1, Vector3D e2) { return RidgeDist(p, e1, e2, Fbm(p, RidgeSpacing, 2, 31) - 0.5); }

        internal static double RidgeDist(Vector3D p, Vector3D e1, Vector3D e2, double F)
        {
            double h = 2.0;
            double gx = (Fbm(p + e1 * h, RidgeSpacing, 2, 31) - Fbm(p - e1 * h, RidgeSpacing, 2, 31)) / (2 * h);
            double gy = (Fbm(p + e2 * h, RidgeSpacing, 2, 31) - Fbm(p - e2 * h, RidgeSpacing, 2, 31)) / (2 * h);
            return Math.Abs(F) / Math.Max(1e-9, Math.Sqrt(gx * gx + gy * gy));
        }

        static double ShoveLift(Vector3D p, double inland)
        {
            if (inland > ShoveReach) return 0;
            return (ShoveMin + (ShoveMax - ShoveMin) * Noise(p, 30, 42)) * Math.Pow(1 - inland / ShoveReach, 0.7) * (0.5 + 0.8 * Cell(p, 43));
        }

        /// <summary>The slab of 2 m cell (i, j, k), or NoSlab: on a ridge (frozen water) or on shove (dry ground by it).</summary>
        static Slab SlabOf(long i, long j, long k, double level, double freeboard, Func<Vector3D, double> ground)
        {
            long key = (i & 0x1FFFFF) << 42 | (j & 0x1FFFFF) << 21 | (k & 0x1FFFFF);
            Slab sl; lock (_slabs) { if (_slabs.TryGetValue(key, out sl)) return sl; if (_slabs.Count > 40000) _slabs.Clear(); }
            sl = NoSlab; SlabCells++;
            if (Hash(i, j, k, 71) < 0.8)
            {
                var cc = new Vector3D((i + 0.5 + 0.6 * (Hash(i, j, k, 72) - 0.5)) * SlabCell, (j + 0.5 + 0.6 * (Hash(i, j, k, 73) - 0.5)) * SlabCell, (k + 0.5 + 0.6 * (Hash(i, j, k, 74) - 0.5)) * SlabCell);
                var up = Vector3D.Normalize(cc); var sp = up * level;
                if (Math.Abs(cc.Length() - level) < SlabCell * 1.5)
                {
                    Vector3D e1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(up)), e2 = Vector3D.Cross(up, e1);
                    // 2026-10-28 (test/IceSim: the first voxel near a ridge made up to 27 cells, each asking the ground first -- a 2-4 ms tick):
                    // the noise first (a ridge here? shove here?), the ground only if one may be -- the same slabs (IceScene bench, every voxel)
                    double ridgeH = 0; bool shoveMay = Noise(sp, 70, 41) >= 0.5;
                    if (Noise(sp, 420, 32) > 0.45 && Noise(sp, 40, 33) >= 0.3)
                    {
                        double F = Fbm(sp, RidgeSpacing, 2, 31) - 0.5;
                        double dist = Math.Abs(F) > RidgeFar * RidgeWidth ? double.PositiveInfinity : RidgeDist(sp, e1, e2, F);
                        if (dist < RidgeWidth) ridgeH = (RidgeMin + (RidgeMax - RidgeMin) * Noise(sp, 45, 35)) * (1 - dist / RidgeWidth);
                    }
                    double gr = ridgeH >= 0.5 || shoveMay ? ground(up) : double.NaN, H = 0, baseR = level + freeboard;
                    if (double.IsNaN(gr)) { }
                    else if (gr < level - 0.8) H = ridgeH;
                    else if (gr >= level && gr - level <= ShoveMaxRise && shoveMay)
                    {
                        double gx = (ground(Vector3D.Normalize(sp + e1)) - ground(Vector3D.Normalize(sp - e1))) * 0.5, gy = (ground(Vector3D.Normalize(sp + e2)) - ground(Vector3D.Normalize(sp - e2))) * 0.5;
                        double slope = Math.Sqrt(gx * gx + gy * gy);
                        if (slope <= ShoveMaxSlope) { H = ShoveLift(sp, (gr - level) / Math.Max(slope, 0.01)); baseR = gr; }
                    }
                    double sr, sd;   // 2026-10-29 no slab stands in a spring's open water
                    if (H >= 0.5 && !NoThickness && gr < level && SpringNear(sp, up, level - gr, out sr, out sd) && sd < sr + 1) H = 0;
                    if (H >= 0.5)
                    {
                        double tilt = (25 + 50 * Hash(i, j, k, 75)) * Math.PI / 180, az = 2 * Math.PI * Hash(i, j, k, 76);
                        var hz = e1 * Math.Cos(az) + e2 * Math.Sin(az);
                        var n = up * Math.Cos(tilt) + hz * Math.Sin(tilt); var a = Vector3D.Normalize(Vector3D.Cross(n, up)); var b = Vector3D.Cross(n, a);
                        double L = 0.9 + 0.7 * Hash(i, j, k, 77), lift = H * (0.45 + 0.55 * Hash(i, j, k, 78));
                        sl = new Slab { C = up * (baseR + lift - 0.5 * L * Math.Sin(tilt)), N = n, A = a, B = b, T = 0.45 + 0.25 * Hash(i, j, k, 79), L = L };
                        SlabsMade++;
                    }
                }
            }
            lock (_slabs) _slabs[key] = sl; return sl;
        }

        /// <summary>Game-free: a voxel's content at v (planet-centred) for a column with plan P: the crust's (VoxelIce.Content) and, where
        /// slabs may reach (P.Near), the fullest of it and the slabs of the 27 cells round v. level: the lake's water; freeboard: the ice's
        /// top over it; ground: the planet's surface radius in a direction.</summary>
        internal static byte VoxelContent(Plan P, Vector3D v, double r, double level, double freeboard, Func<Vector3D, double> ground)
        {
            double c = P.Ice && !double.IsNaN(P.Top) ? VoxelIce.Content(r, P.Top, P.Bottom) / 255.0 : 0;
            if (!P.Near || c >= 1) return (byte)Math.Round(c * 255);
            // 2026-10-28 performance pass: no slab reaches a voxel outside level - 4.5 .. level + 8.5. A slab's centre is radial, from
            // level - 0.8 (half a 1.6 m plate tilted down) to level + 1.6 + 3.12 (the highest beach for shove and its highest lift, 2.4 x 1.3);
            // its content is over 0 only within 2.8 m of it (sqrt((0.7 + 0.25)^2 + 2 (1.6 + 0.25)^2)) -- the window's other voxels: the crust's.
            if (r < level - 4.5 || r > level + 8.5) return (byte)Math.Round(c * 255);
            long ci = (long)Math.Floor(v.X / SlabCell), cj = (long)Math.Floor(v.Y / SlabCell), ck = (long)Math.Floor(v.Z / SlabCell);
            for (long i = ci - 1; i <= ci + 1; i++) for (long j = cj - 1; j <= cj + 1; j++) for (long k = ck - 1; k <= ck + 1; k++)
            {
                var sl = SlabOf(i, j, k, level, freeboard, ground); if (sl == NoSlab) continue;
                var d = v - sl.C; double dn = Math.Abs(Vector3D.Dot(d, sl.N)), da = Math.Abs(Vector3D.Dot(d, sl.A)), db = Math.Abs(Vector3D.Dot(d, sl.B));
                double s = Math.Min((sl.T - dn) / SlabFalloff, (sl.L - Math.Max(da, db)) / SlabFalloff) + 0.5;
                if (s > c) c = s;
            }
            return (byte)Math.Round(Math.Max(0, Math.Min(1, c)) * 255);
        }
    }
}
