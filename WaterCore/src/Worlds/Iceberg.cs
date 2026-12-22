// 2026-11-07 THE ICEBERG GENERATOR. Owner: icebergs as custom-shaped asteroids floating on the water ("it would be a custom shaped
// astaroid floating on the waters surface"), and "make the iceberg generator first before you start placing random objects in the
// water". Game-free: it makes a voxel content field (bytes 0..255, 1 m voxels) and measures what it made; IcebergCheck tests it, the
// preview tool renders it, and only then does the game get it.
//
// WHERE THE NUMBERS COME FROM
//   Size classes (height above the water, length at the waterline), North Atlantic: US Coast Guard International Ice Patrol,
//   "Iceberg Formation" (navcen.uscg.gov/sites/default/files/pdf/iip/Iceberg_Formation.pdf), and Environment and Climate Change
//   Canada, "Iceberg shapes, sizes and colours" (canada.ca, Canadian Ice Service):
//     growler < 1 m / < 5 m; bergy bit 1-5 / 5-15; small 5-15 / 15-60; medium 16-45 / 61-120; large 46-75 / 121-200;
//     very large > 75 / > 200.
//   Shape classes and their average height-to-draft ratios (the same two sources): tabular 1:5, domed 1:4, pinnacle 1:2, wedge 1:5,
//   drydock 1:1, blocky 1:5.
//   Floating: Archimedes -- the part under the water is rho_ice / rho_water of the whole. rho_ice = IceModel.Rho (916.8 kg/m^3, pure
//   ice, the value the plugin's ice already uses; glacier ice with air bubbles is lighter -- open, marked); sea water 1025 (Waters' Rho).
//
// HOW A BERG IS MADE (GAME CHOICE where marked)
//   1. Its height H and length L are drawn inside the class's ranges (seeded); width W = L x 0.55..0.9 (GAME CHOICE).
//      The very large class is capped at H 110 m and L 320 m (GAME CHOICE: the storage stays a size the game can hold).
//   2. Above the water: a top surface by shape over a superellipse footprint (tabular and blocky flat-topped with steep sides; domed a
//      dome; pinnacle one to three spires; wedge a slope down to one steep end; drydock two towers with a U-shaped slot between).
//   3. Under the water: a keel down to the draft D = H x the shape's ratio, its footprint the waterline's scaled by k(z). The scale is
//      solved (bisection on the voxels themselves) so the part under the water is exactly rho_ice / rho_water of the whole: the berg
//      floats with its waterline where it was built, by construction, and the check measures it.
//   4. Rough faces: seeded 3-D value noise, about 3% of the berg's size (GAME CHOICE), on top of 1 and 2.
//
// 2026-11-07 THE DETAILS (owner chose 1 2 4 5 7 9 10 of the list; 16, sound, comes with the game work). Real features; their sizes are
// GAME CHOICES -- no published table of them was found (the wave-cut and the submerged foot are described by Wagner et al. 2014,
// "The footloose mechanism: iceberg decay from hydrostatic stresses", Geophys. Res. Lett. 41, 5522, without a size table):
//   NOTCH   the waves cut a groove along the waterline, so the ice above it overhangs: depth 6% of the berg's width (1.5..8 m),
//           centred 0.5 m above the water, about 1.5 m + 2% of the height tall.
//   RAM     the part under the notch is not cut, and on one side it runs out under the water as a shelf ("ram", the submerged foot):
//           10% of the length out, 1..4% of the draft deep -- a danger to a ship that comes close.
//   CREVASSES  cracks across the top, carried from the glacier: 0..4, 1.5..3 m wide, 30..60% of the height deep.
//   CAVES   wave-cut caves at the waterline (partly flooded), and through some tabular, blocky and wedge bergs an arch.
//   SCALLOPS   the cup-shaped hollows melting carves under water. Real ones are centimetres to decimetres, under one voxel: these are
//           drawn 3 m across and 0.6 m deep so they show (GAME CHOICE, exaggerated -- marked).
//   MATERIALS  the game's own voxel materials, MEASURED (mean colour of each texture, read from Content\Textures\Voxels):
//           white bubbly ice = "Ice" (Keen's planetary ice, 150,178,192), mines Ice;
//           blue dense ice = "Ice_02" (Keen's asteroid ice, 77,123,135), mines Ice -- on fresh faces: crevasse, cave and notch walls,
//           the underwater surface, and thin blue veins;
//           dirty bands = "Stone" (Keen's planetary stone, 88,87,84), mines Stone -- rock frozen in from the glacier's bed, in tilted
//           bands mostly in the lower part of the berg.
//
// 2026-11-07 MORE DETAIL (owner: "use the browser to look at more iceberg examples for detail features and do more research. these are a
// well documented thing in science"). Studied in the browser (Wikimedia Commons, categories Tabular icebergs, Icebergs in Antarctica,
// Icebergs in Greenland): "Tabulaires 03.JPG" (a tabular berg with a row of blue wave-cut grottos along its waterline), "Panoramic views
// of Icebergs off Greenland", "Scenic view of Greenland icebergs in Baffin Bay" (calved walls made of flat fracture facets with sharp
// edges between them), "On the Summit of an Iceberg" (a rolled berg banded by old, tilted waterline notches), "Detalle iceberg 11"
// (vertical melt runnels down a wall), "Alanngorsuaq fjordmouth labrador sea iceberg" (the snow-capped top's rounded edge), "Mushroom
// ice formation, 1912 - Frank Hurley" (an overhang on a wave-cut pedestal). The processes: wave erosion cuts the notch, the overhang
// calves along fracture planes and the foot is left (Savage 2001, "Aspects of iceberg deterioration and drift", in Geomorphological Fluid
// Mechanics, Lecture Notes in Physics 582, Springer, 279-318; Wagner et al. 2014); a berg that calves loses its balance and tilts or rolls,
// so its old waterline notches stand above the water at a tilt (Savage 2001); melt water running down a face cuts runnels.
// The rampart-moat of giant tabular bergs (a raised rim 2-5 m with a moat inboard about 1.5 km wide: Scambos et al. 2005, Geophys. Res.
// Lett. 32, L23S09; Wagner et al. 2014) is NOT drawn: its bending length for ice 100+ m thick is several hundred metres (E h^3 / 12(1-nu^2)
// rho_w g)^(1/4), longer than our biggest berg. The sizes of the new details are GAME CHOICES (no published table was found):
//   FACETS   6..12 planar fracture faces cut 0.5..3 m into the walls above the water (tabular, blocky, wedge, drydock; 3..5 on domed
//            and pinnacle bergs, which are weathered rounder), tilted up to 12 degrees from the vertical.
//   GROTTOS  a row of half-domes along the waterline of big notched bergs: radius 1.5..4 m (with the height), 7..16 m apart, cut into the
//            notch; their roofs are fresh blue ice.
//   OLD WATERLINES  half of the domed, pinnacle, wedge and blocky bergs carry 1..3 older notches above the water, tilted 3..15 degrees,
//            40..70% of the notch's depth.
//   RUNNELS  vertical grooves 0.3..0.6 m deep, 1.6..3 m apart, down the walls above the notch, fading out at the top and the notch.
//   ROUNDED TOP EDGE  the top meets the wall in a curve of radius 6% of the height (1..3 m) on flat-topped bergs (the snow cap).
using System;
using VRageMath;

namespace HopelessWorlds
{
    public enum IceSize : byte { Growler = 0, BergyBit = 1, Small = 2, Medium = 3, Large = 4, VeryLarge = 5 }
    public enum IceShape : byte { Tabular = 0, Domed = 1, Pinnacle = 2, Wedge = 3, Drydock = 4, Blocky = 5 }

    /// <summary>One generated berg: a content field (X fastest, then Y, then Z up), 1 m voxels, and what was measured on it.</summary>
    public sealed class IcebergBody
    {
        public int NX, NY, NZ;
        public byte[] Content;              // 0 empty .. 255 full (Keen's voxel content)
        public byte[] Material;             // index into Iceberg.Palette, per voxel
        public int Crevasses, Caves; public bool Arch, Ram;
        public int Facets, Grottos, OldWaterlines; public bool Runnels;   // 2026-11-07 more detail
        public double[][] GrottoAt;        // x, y (m from the box centre), radius
        public IceCaves CaveSet;            // the caves carved into it, with the view points for the renderer
        public int WaterZ;                  // the voxel layer the waterline lies on (z < WaterZ is under the water)
        public IceSize Size; public IceShape Shape; public int Seed;
        public double TargetH, TargetL, TargetW, TargetD, KeelScale, KeelMax;
        public int IslandsRemoved;          // voxels of loose pieces cleared (a loose piece would be a berg of its own)
        // measured on the content (a voxel counts by its content / 255)
        public double Height, Draft, Length, Width, Volume, SubmergedFraction;
        public int Byte(int x, int y, int z) { return Content[x + NX * (y + NY * z)]; }
        public string Describe()
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return string.Format(c, "{0} {1} seed {2}: {3}x{4}x{5} voxels, height {6:0.0} m, draft {7:0.0} m (1:{8:0.00}), length {9:0.0} m, width {10:0.0} m, volume {11:0} m^3, under water {12:0.0000} (want {13:0.0000}), keel scale {14:0.000}",
                Size, Shape, Seed, NX, NY, NZ, Height, Draft, Draft / Math.Max(1e-6, Height), Length, Width, Volume, SubmergedFraction, Iceberg.UnderFraction, KeelScale);
        }
    }

    public static class Iceberg
    {
        public const double RhoIce = IceModel.Rho, RhoSea = 1025.0;
        public static double UnderFraction { get { return RhoIce / RhoSea; } }
        /// <summary>The voxel materials, by Keen's subtype names (the game turns them into its own indices when the berg is written).</summary>
        // 2026-11-07: our own iceberg ice (Water/BergIce.cs, made by the plugin; was Keen's Ice, Ice_02, Stone), same order + the washed ice
        public static readonly string[] Palette = HopelessWater.BergIce.Names;
        public const byte MatWhite = 0, MatBlue = 1, MatDirt = 2, MatWashed = 3;

        // IIP / Canadian Ice Service: height above water (m) and length (m) per size class
        static readonly double[] Hmin = { 0.3, 1, 5, 16, 46, 76 }, Hmax = { 1, 5, 15, 45, 75, 110 };
        static readonly double[] Lmin = { 2, 5, 15, 61, 121, 201 }, Lmax = { 5, 15, 60, 120, 200, 320 };
        // height : draft (1 : ratio), same sources
        static readonly double[] DraftRatio = { 5, 4, 2, 5, 1, 5 };
        public static double HeightMin(IceSize s) { return Hmin[(int)s]; }
        public static double HeightMax(IceSize s) { return Hmax[(int)s]; }
        public static double LengthMin(IceSize s) { return Lmin[(int)s]; }
        public static double LengthMax(IceSize s) { return Lmax[(int)s]; }
        public static double RatioOf(IceShape s) { return DraftRatio[(int)s]; }

        /// <summary>Makes one berg. Deterministic for (seed, size, shape).</summary>
        public static IcebergBody Make(int seed, IceSize size, IceShape shape)
        {
            // growlers are classed by size alone (the shape classes are for icebergs); under 1 m high a drydock, pinnacle or wedge cannot be
            // drawn in 1 m voxels, so a growler is a rounded lump (GAME CHOICE)
            if (size == IceSize.Growler) shape = IceShape.Domed;
            var rnd = new Random(seed * 7919 + (int)size * 131 + (int)shape * 17);
            int si = (int)size;
            double H = Hmin[si] + rnd.NextDouble() * (Hmax[si] - Hmin[si]);
            double L = Lmin[si] + rnd.NextDouble() * (Lmax[si] - Lmin[si]);
            double W = L * (0.55 + 0.35 * rnd.NextDouble());
            if (shape == IceShape.Blocky || shape == IceShape.Domed) W = L * (0.8 + 0.2 * rnd.NextDouble());   // these are round or square in plan
            double D = H * DraftRatio[(int)shape];

            var b = new IcebergBody { Size = size, Shape = shape, Seed = seed, TargetH = H, TargetL = L, TargetW = W, TargetD = D };
            // the box: the keel may spread wider than the waterline (pinnacles, drydocks), so leave room for it
            double spread = shape == IceShape.Drydock ? 3.6 : 2.2;   // a drydock's draft is only its height: its keel must spread far
            b.NX = Pow2(L * spread + 4); b.NY = Pow2(W * spread + 4);
            int below = (int)Math.Ceiling(D) + 3, above = (int)Math.Ceiling(H * 1.15) + 3;
            b.NZ = Pow2(below + above);
            b.WaterZ = below + (b.NZ - below - above) / 2;

            var shapeFn = new ShapeField(shape, H, L, W, D, seed);
            // solve the keel scale so the part under the water is UnderFraction of the whole (measured on the voxels)
            double lo = 0.15, hi = spread / 1.05; b.KeelMax = hi;
            // the search samples every 'st'-th voxel (a large berg is 10^8 voxels); the final fill and the measure use every voxel
            int st = Math.Max(1, (int)Math.Round(Math.Pow((double)b.NX * b.NY * b.NZ / 4e6, 1.0 / 3)));
            double vAbove = Fill(b, shapeFn, 1.0, aboveOnly: true, step: st);
            double want = UnderFraction / (1 - UnderFraction) * vAbove;
            for (int it = 0; it < 30; it++)
            {
                double mid = 0.5 * (lo + hi);
                double vBelow = Fill(b, shapeFn, mid, belowOnly: true, step: st);
                if (vBelow < want) lo = mid; else hi = mid;
                if (hi - lo < 1e-4) break;
            }
            b.KeelScale = 0.5 * (lo + hi);
            Fill(b, shapeFn, b.KeelScale);
            b.Crevasses = shapeFn.CrevasseCount; b.Arch = shapeFn.HasArch; b.Ram = shapeFn.HasRam;
            b.Facets = shapeFn.FacetCount; b.Grottos = shapeFn.GrottoCount; b.OldWaterlines = shapeFn.OldWaterlineCount; b.Runnels = shapeFn.HasRunnels;
            b.GrottoAt = new double[shapeFn.GrottoCount][]; for (int k = 0; k < shapeFn.GrottoCount; k++) b.GrottoAt[k] = shapeFn.GrottoXYR(k);
            // the caves: planned on the finished body, carved into its voxels
            double keelNow = b.KeelScale;
            b.CaveSet = IceCaves.Plan(seed, shape, H, L, W, D, (x, y, z) => shapeFn.Inside(x, y, z, keelNow), shapeFn.BandTiltX, shapeFn.BandTiltZ,
                                      shapeFn.CrevNx, shapeFn.CrevNy, shapeFn.CrevA, shapeFn.CrevasseCount);
            double belowBefore = HalfVolume(b, false);
            b.CaveSet.Carve(b, shapeFn.ScallopAt);
            b.Caves = b.CaveSet.SeaCaves + b.CaveSet.Conduits;
            if (b.Caves > 0)
            {
                // the caves took ice away, most of it above the water: solve the keel again so the berg still floats at its waterline
                // (Archimedes on the carved body: keel volume = f/(1-f) x the ice above + what the caves took from under the water)
                double aboveAfter = HalfVolume(b, true), carvedBelow = belowBefore - HalfVolume(b, false);
                double want2 = UnderFraction / (1 - UnderFraction) * aboveAfter + carvedBelow;
                lo = 0.15; hi = b.KeelMax;
                for (int it = 0; it < 30; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (Fill(b, shapeFn, mid, belowOnly: true, step: st) < want2) lo = mid; else hi = mid;
                    if (hi - lo < 1e-4) break;
                }
                b.KeelScale = 0.5 * (lo + hi);
                var plan = b.CaveSet;
                Fill(b, shapeFn, b.KeelScale);
                plan.VoxelsCarved = 0; plan.VoxelsAdded = 0;
                plan.Carve(b, shapeFn.ScallopAt);                 // the same caves, into the re-filled body
            }
            b.IslandsRemoved = KeepLargestPiece(b);
            Measure(b);
            return b;
        }

        /// <summary>Clears every voxel not joined (6 neighbours, through full voxels) to the largest piece; the surface voxels next to it stay.</summary>
        static int KeepLargestPiece(IcebergBody b)
        {
            int n = b.Content.Length, sy = b.NX, sz = b.NX * b.NY;
            var label = new int[n]; int best = 0, bestCount = 0, next = 0;
            var st = new System.Collections.Generic.Stack<int>();
            for (int i = 0; i < n; i++)
            {
                if (b.Content[i] < 128 || label[i] != 0) continue;
                next++; int count = 0; label[i] = next; st.Push(i);
                while (st.Count > 0)
                {
                    int c = st.Pop(); count++;
                    int x = c % b.NX, y = (c / b.NX) % b.NY, z = c / sz;
                    if (x > 0) Visit(b, label, st, c - 1, next); if (x < b.NX - 1) Visit(b, label, st, c + 1, next);
                    if (y > 0) Visit(b, label, st, c - sy, next); if (y < b.NY - 1) Visit(b, label, st, c + sy, next);
                    if (z > 0) Visit(b, label, st, c - sz, next); if (z < b.NZ - 1) Visit(b, label, st, c + sz, next);
                }
                if (count > bestCount) { bestCount = count; best = next; }
            }
            int cleared = 0;
            for (int i = 0; i < n; i++)
            {
                if (b.Content[i] == 0 || label[i] == best) continue;
                int x = i % b.NX, y = (i / b.NX) % b.NY, z = i / sz;
                bool touches = (x > 0 && label[i - 1] == best) || (x < b.NX - 1 && label[i + 1] == best) || (y > 0 && label[i - sy] == best)
                            || (y < b.NY - 1 && label[i + sy] == best) || (z > 0 && label[i - sz] == best) || (z < b.NZ - 1 && label[i + sz] == best);
                if (label[i] == 0 && touches) continue;          // a partial surface voxel of the main piece
                b.Content[i] = 0; cleared++;
            }
            return cleared;
        }
        static void Visit(IcebergBody b, int[] label, System.Collections.Generic.Stack<int> st, int q, int id)
        { if (label[q] == 0 && b.Content[q] >= 128) { label[q] = id; st.Push(q); } }

        static double HalfVolume(IcebergBody b, bool above)
        {
            double v = 0; int z0 = above ? b.WaterZ : 0, z1 = above ? b.NZ : b.WaterZ, sl = b.NX * b.NY;
            for (int z = z0; z < z1; z++) for (int i = z * sl, e = i + sl; i < e; i++) v += b.Content[i];
            return v / 255.0;
        }

        static int Pow2(double v) { int n = 8; while (n < v) n <<= 1; return n; }

        /// <summary>Writes the content (or only measures a half) and returns the filled volume (m^3) of the half asked.</summary>
        static double Fill(IcebergBody b, ShapeField f, double keel, bool aboveOnly = false, bool belowOnly = false, int step = 1)
        {
            if (aboveOnly || belowOnly) return Sample(b, f, keel, aboveOnly, step);
            bool write = !aboveOnly && !belowOnly;
            if (write) { b.Content = new byte[b.NX * b.NY * b.NZ]; b.Material = new byte[b.Content.Length]; }
            double cx = b.NX * 0.5, cy = b.NY * 0.5, vol = 0;
            int z0 = belowOnly ? 0 : (aboveOnly ? b.WaterZ : 0), z1 = aboveOnly ? b.NZ : (belowOnly ? b.WaterZ : b.NZ);
            for (int z = z0; z < z1; z++)
            {
                double h = z + 0.5 - b.WaterZ;                       // metres above (+) or below (-) the waterline, at the voxel centre
                for (int y = 0; y < b.NY; y++)
                    for (int x = 0; x < b.NX; x++)
                    {
                        double d = f.Inside(x + 0.5 - cx, y + 0.5 - cy, h, keel);   // metres inside (+) / outside (-), about
                        double c = d + 0.5; if (c <= 0) continue; if (c > 1) c = 1;
                        vol += c;
                        if (write)
                        {
                            int q = x + b.NX * (y + b.NY * z);
                            b.Content[q] = (byte)Math.Round(c * 255);
                            b.Material[q] = f.MaterialAt(x + 0.5 - cx, y + 0.5 - cy, h, d);
                        }
                    }
            }
            return vol;
        }

        static double Sample(IcebergBody b, ShapeField f, double keel, bool above, int st)
        {
            double cx = b.NX * 0.5, cy = b.NY * 0.5, vol = 0;
            int z0 = above ? b.WaterZ : 0, z1 = above ? b.NZ : b.WaterZ;
            for (int z = z0; z < z1; z += st)
            {
                double h = z + 0.5 - b.WaterZ; if (above ? h < 0 : h >= 0) continue;
                for (int y = 0; y < b.NY; y += st)
                    for (int x = 0; x < b.NX; x += st)
                    {
                        double c = f.Inside(x + 0.5 - cx, y + 0.5 - cy, h, keel) + 0.5;
                        if (c <= 0) continue; vol += c > 1 ? 1 : c;
                    }
            }
            return vol * st * st * st;
        }

        static void Measure(IcebergBody b)
        {
            double vol = 0, under = 0; int zTop = -1, zBot = int.MaxValue, xMin = int.MaxValue, xMax = -1, yMin = int.MaxValue, yMax = -1;
            for (int z = 0; z < b.NZ; z++)
                for (int y = 0; y < b.NY; y++)
                    for (int x = 0; x < b.NX; x++)
                    {
                        int c = b.Content[x + b.NX * (y + b.NY * z)]; if (c == 0) continue;
                        double v = c / 255.0; vol += v; if (z < b.WaterZ) under += v;
                        if (c >= 128) { if (z > zTop) zTop = z; if (z < zBot) zBot = z; }
                        if (c >= 128 && z == b.WaterZ)
                        { if (x < xMin) xMin = x; if (x > xMax) xMax = x; if (y < yMin) yMin = y; if (y > yMax) yMax = y; }
                    }
            b.Volume = vol; b.SubmergedFraction = vol > 0 ? under / vol : 0;
            b.Height = zTop >= b.WaterZ ? zTop + 1 - b.WaterZ : 0;
            b.Draft = zBot < b.WaterZ ? b.WaterZ - zBot : 0;
            b.Length = xMax >= xMin ? xMax - xMin + 1 : 0;
            b.Width = yMax >= yMin ? yMax - yMin + 1 : 0;
        }

        /// <summary>The berg's shape as a field: metres inside (+) or outside (-), roughly a signed distance near the surface.</summary>
        sealed class ShapeField
        {
            readonly IceShape S; readonly double H, L, W, D, Rough; readonly int Seed;
            readonly double[] PkX = new double[3], PkY = new double[3], PkH = new double[3], PkR = new double[3]; readonly int Peaks;
            readonly double Exp;
            // the details (header)
            readonly double NotchDepth, NotchHalf, RamLen, RamDepth, RamDirX, RamDirY;
            readonly int NC; readonly double[] CrA = new double[4], CrNx = new double[4], CrNy = new double[4], CrW = new double[4], CrDepth = new double[4];
            readonly int NV; readonly double[] CvAx = new double[4], CvAy = new double[4], CvAz = new double[4], CvBx = new double[4], CvBy = new double[4], CvBz = new double[4], CvR = new double[4];
            readonly double BandNx, BandNz, BandSpacing, BandThick, BandTop, VeinNx, VeinNy, VeinNz;
            public int CrevasseCount { get { return NC; } }
            public double BandTiltX { get { return BandNx; } } public double BandTiltZ { get { return BandNz; } }
            public double[] CrevNx { get { return CrNx; } } public double[] CrevNy { get { return CrNy; } } public double[] CrevA { get { return CrA; } }
            public double ScallopAt(double x, double y, double z) { return ScallopSized(x, y, z, 1.4, 0.3); }
            // 2026-11-07 more detail (header)
            readonly int NF; readonly double[] FcNx = new double[12], FcNy = new double[12], FcNz = new double[12], FcD = new double[12];
            readonly int NG; readonly double[] GrX = new double[24], GrY = new double[24], GrR = new double[24];
            readonly int NO; readonly double[] OwH = new double[3], OwSx = new double[3], OwSy = new double[3], OwDepth = new double[3];
            readonly double RunDepth, RunLambda, EdgeR;
            public double[] GrottoXYR(int k) { return new[] { GrX[k], GrY[k], GrR[k] }; }
            public int FacetCount { get { return NF; } } public int GrottoCount { get { return NG; } } public int OldWaterlineCount { get { return NO; } }
            public bool HasRunnels { get { return RunDepth > 0; } }
            public int CaveCount { get; private set; }
            public bool HasArch { get; private set; }
            public bool HasRam { get { return RamLen > 0; } }
            public ShapeField(IceShape s, double h, double l, double w, double d, int seed)
            {
                S = s; H = h; L = l; W = w; D = d; Seed = seed;
                Rough = 0.03 * Math.Max(h, 0.5 * w);                                    // GAME CHOICE
                Exp = s == IceShape.Domed || s == IceShape.Pinnacle ? 2.0 : (s == IceShape.Wedge ? 3.0 : 4.0);
                var r = new Random(seed * 31 + 7);
                Peaks = s == IceShape.Pinnacle ? 1 + r.Next(3) : 0;
                for (int k = 0; k < Peaks; k++)
                {
                    PkX[k] = (k == 0 ? 0 : (r.NextDouble() - 0.5)) * 0.5 * L; PkY[k] = (k == 0 ? 0 : (r.NextDouble() - 0.5)) * 0.4 * W;
                    PkH[k] = H * (k == 0 ? 1.0 : 0.45 + 0.4 * r.NextDouble()); PkR[k] = 0.32 * L * (k == 0 ? 1.0 : 0.6);
                }
                var q = new Random(seed * 977 + 3);
                bool big = Math.Min(l, w) >= 12 && h >= 4;          // under this a detail is smaller than its voxels
                // NOTCH and RAM
                NotchDepth = big ? Math.Max(1.5, Math.Min(8.0, 0.06 * w)) : 0;
                NotchHalf = 1.5 + 0.02 * h;
                double ra = q.NextDouble() * 2 * Math.PI; RamDirX = Math.Cos(ra); RamDirY = Math.Sin(ra);
                RamLen = big ? 0.10 * l : 0; RamDepth = Math.Max(1.5, (0.01 + 0.03 * q.NextDouble()) * d);
                // CREVASSES across the top (not on pinnacles: their spires are the berg)
                NC = big && s != IceShape.Pinnacle ? q.Next(5) : 0;
                for (int k = 0; k < NC; k++)
                {
                    double a = q.NextDouble() * Math.PI; CrNx[k] = Math.Cos(a); CrNy[k] = Math.Sin(a);
                    CrA[k] = (q.NextDouble() - 0.5) * 0.6 * Math.Min(l, w); CrW[k] = 1.5 + 1.5 * q.NextDouble(); CrDepth[k] = (0.3 + 0.3 * q.NextDouble()) * h;
                }
                // CAVES at the waterline, and an arch through some tabular, blocky and wedge bergs
                NV = 0;
                if (big)
                {
                    int caves = 0;                                   // 2026-11-07: the caves are IceCaves now (the arch stays here)
                    for (int k = 0; k < caves; k++)
                    {
                        double a = q.NextDouble() * 2 * Math.PI, ca = Math.Cos(a), sa = Math.Sin(a);
                        double rr = Math.Max(2.0, Math.Min(10.0, 0.12 * h + 0.03 * w));
                        CvAx[NV] = ca * 0.6 * l; CvAy[NV] = sa * 0.6 * w; CvAz[NV] = 0.3 * rr;                 // starts outside the berg
                        CvBx[NV] = ca * (0.5 - 0.3) * l * 0.5; CvBy[NV] = sa * (0.5 - 0.3) * w * 0.5; CvBz[NV] = 0.3 * rr; // ends 10% of the length from the middle
                        CvR[NV] = rr; NV++;
                    }
                    CaveCount = NV;
                    if ((s == IceShape.Tabular || s == IceShape.Blocky || s == IceShape.Wedge) && q.NextDouble() < 0.5 && h >= 10)
                    {
                        double rr = Math.Min(0.3 * h, 0.15 * l), zc = 0.3 * rr;
                        CvAx[NV] = (q.NextDouble() - 0.5) * 0.3 * l; CvAy[NV] = -w; CvAz[NV] = zc;
                        CvBx[NV] = CvAx[NV]; CvBy[NV] = w; CvBz[NV] = zc; CvR[NV] = rr; NV++; HasArch = true;
                    }
                }
                // MATERIAL BANDS: dirty bands tilted 5..25 degrees, mostly low in the berg; thin blue veins at another tilt
                // 2026-11-07 (owner: "fix the stair steps"): a voxel holds ONE material, so a tilted band thinner than a few metres is drawn
                // as 1 m stairs. The bands are now LEVEL, whole voxel layers thick (2+ m); the fine folded layering is in the dirty ice's
                // texture (BergIce Dirty, [P10]). The draw of ba is kept so the rest of the seeded berg does not change. GAME CHOICE.
                double ba = (5 + 20 * q.NextDouble()) * Math.PI / 180; ba = 0;
                BandNx = Math.Sin(ba); BandNz = Math.Cos(ba);
                BandSpacing = Math.Round(Math.Max(4.0, 0.08 * (h + d))); BandThick = Math.Max(2.0, Math.Round(0.25 * BandSpacing));
                // a berg that has rolled shows its old bed above the water: half of them carry bands up to 60% of their height (GAME CHOICE)
                BandTop = q.NextDouble() < 0.5 ? 0.6 * h : -0.2 * d + 0.25 * h;
                double va = q.NextDouble() * 2 * Math.PI, vt = (30 + 40 * q.NextDouble()) * Math.PI / 180;
                VeinNx = Math.Cos(va) * Math.Sin(vt); VeinNy = Math.Sin(va) * Math.Sin(vt); VeinNz = Math.Cos(vt);
                // 2026-11-07 MORE DETAIL (header), drawn from their own seed so every earlier draw stays as it was
                var u = new Random(seed * 1543 + 11);
                bool sharp = s == IceShape.Tabular || s == IceShape.Blocky || s == IceShape.Wedge || s == IceShape.Drydock;
                if (big)
                {
                    NF = sharp ? 6 + u.Next(7) : 3 + u.Next(3);
                    for (int k = 0; k < NF; k++)
                    {
                        double th = u.NextDouble() * 2 * Math.PI, tilt = (u.NextDouble() - 0.5) * 2 * 12 * Math.PI / 180;
                        double cx = Math.Cos(th), cy = Math.Sin(th);
                        double rr = 1.0 / Math.Max(1e-6, Rim(cx, cy, 0.5 * l, 0.5 * w));          // the footprint's radius that way
                        double cut = 0.5 + 2.5 * u.NextDouble();
                        FcNx[k] = cx * Math.Cos(tilt); FcNy[k] = cy * Math.Cos(tilt); FcNz[k] = Math.Sin(tilt);
                        FcD[k] = (rr - cut) * Math.Cos(tilt);                                     // the plane's distance from the middle at the waterline
                    }
                    if (NotchDepth > 0 && (sharp || u.NextDouble() < 0.5))
                    {
                        double gr = Math.Max(1.5, Math.Min(4.0, 0.12 * h)), per = 2 * Math.PI * 0.25 * (l + w), along = u.NextDouble() * 10;
                        while (along < per && NG < GrX.Length)
                        {
                            double th = along / per * 2 * Math.PI, cx = Math.Cos(th), cy = Math.Sin(th);
                            double rr = 1.0 / Math.Max(1e-6, Rim(cx, cy, 0.5 * l, 0.5 * w));
                            double rk = gr * (0.7 + 0.6 * u.NextDouble());
                            if (u.NextDouble() < 0.75) { GrX[NG] = cx * (rr - NotchDepth - 0.3 * rk); GrY[NG] = cy * (rr - NotchDepth - 0.3 * rk); GrR[NG] = rk; NG++; }
                            along += 7 + 9 * u.NextDouble();
                        }
                    }
                    if (s != IceShape.Tabular && s != IceShape.Drydock && NotchDepth > 0 && u.NextDouble() < 0.5)
                    {
                        NO = 1 + u.Next(3);
                        double ta = u.NextDouble() * 2 * Math.PI, tt = (3 + 12 * u.NextDouble()) * Math.PI / 180;
                        for (int k = 0; k < NO; k++)
                        {
                            OwH[k] = (0.18 + 0.22 * k + 0.08 * u.NextDouble()) * h; OwSx[k] = Math.Cos(ta) * Math.Tan(tt); OwSy[k] = Math.Sin(ta) * Math.Tan(tt);
                            OwDepth[k] = NotchDepth * (0.4 + 0.3 * u.NextDouble());
                        }
                    }
                    RunDepth = sharp && h >= 8 ? 0.3 + 0.3 * u.NextDouble() : 0; RunLambda = 1.6 + 1.4 * u.NextDouble();
                }
                EdgeR = (s == IceShape.Tabular || s == IceShape.Blocky) ? Math.Max(1.0, Math.Min(3.0, 0.06 * h)) : 0;
            }

            /// <summary>Superellipse radius (0 at the centre, 1 on the rim) of a point against a footprint of half-axes a, b.</summary>
            double Rim(double x, double y, double a, double b) { return Math.Pow(Math.Pow(Math.Abs(x) / a, Exp) + Math.Pow(Math.Abs(y) / b, Exp), 1.0 / Exp); }

            /// <summary>Height of the top surface above the waterline at (x, y), or a negative value off the footprint.</summary>
            double Top(double x, double y)
            {
                double a = 0.5 * L, b = 0.5 * W, r = Rim(x, y, a, b);
                if (r >= 1) return -1;
                switch (S)
                {
                    case IceShape.Tabular:
                    case IceShape.Blocky:
                        return H * Math.Min(1.0, (1 - r) * 12);                            // flat top, steep sides
                    case IceShape.Domed:
                        return H * Math.Sqrt(Math.Max(0, 1 - r * r));
                    case IceShape.Pinnacle:
                        {
                            double t = 0.12 * H * (1 - r);                                  // a low base round the spires
                            for (int k = 0; k < Peaks; k++)
                            {
                                double dx = x - PkX[k], dy = y - PkY[k], q = Math.Sqrt(dx * dx + dy * dy) / PkR[k];
                                if (q < 1) t = Math.Max(t, PkH[k] * Math.Pow(1 - q, 1.4));
                            }
                            return t * Math.Min(1.0, (1 - r) * 8);
                        }
                    case IceShape.Wedge:
                        {
                            double u = (x + a) / (2 * a);                                   // 0 at the low end, 1 at the steep end
                            return H * Math.Min(1.0, 0.08 + 0.92 * u) * Math.Min(1.0, (1 - r) * 10);
                        }
                    case IceShape.Drydock:
                        {
                            double slot = Math.Abs(x) / (0.22 * L);                         // a U-shaped slot across the middle
                            double floor = 0.12 * H;
                            double t = H * Math.Min(1.0, (1 - r) * 5);                     // towers with sloping sides
                            if (slot < 1) t = floor + (t - floor) * Math.Pow(slot, 4);
                            return t;
                        }
                }
                return -1;
            }

            public double Inside(double x, double y, double h, double keel)
            {
                double n = Rough * (Noise(x * 0.09, y * 0.09, h * 0.09) - 0.5) * 2;
                double m = 0.5 * Math.Min(L, W);
                double d;
                if (h >= 0)
                {
                    double rimD = (1 - Rim(x, y, 0.5 * L, 0.5 * W)) * m;                    // metres in from the side, about (negative outside)
                    double t = Math.Max(0, Top(x, y));
                    double side = rimD + NotchCut(h, x, y) + OldWaterlines(x, y, h);
                    d = (EdgeR > 0 ? SMin(t - h, side, EdgeR) : Math.Min(t - h, side)) + n;   // the top's rounded edge (header)
                    for (int k = 0; k < NF; k++) d = Math.Min(d, FcD[k] - (x * FcNx[k] + y * FcNy[k] + h * FcNz[k]));   // the calving facets
                    if (RunDepth > 0 && d > -1.5 && d < 1.5 && h > NotchHalf + 0.5 && h < t - 1.0) d -= Runnel(x, y, h, t);
                    d = Math.Min(d, Crevasse(x, y, t, h));
                }
                else
                {
                    // under the water: the waterline's footprint, scaled by the keel profile, down to the draft
                    double z = -h / D;
                    double zz = Math.Min(Math.Max(z, 0), 1);
                    double spreadNow = 1 + (keel - 1) * Math.Sin(Math.Min(1.0, zz / 0.35) * Math.PI / 2);   // the waterline's own footprint at the waterline, the keel's below
                    double prof = spreadNow * Math.Pow(Math.Max(0, 1 - Math.Pow(zz, 2.2)), 0.6);              // closing at the draft
                    double bottom = (1 - z) * D;
                    if (prof <= 1e-3) d = Math.Min(bottom, -1) + n;
                    else
                    {
                        double side = (1 - Rim(x, y, 0.5 * L * prof, 0.5 * W * prof)) * m * prof;
                        d = Math.Min(side + NotchCut(h, x, y) + RamOut(x, y, h), bottom) + n;
                    }
                    if (d > -1.5 && d < 1.5 && h < -1.0) d -= Scallop(x, y, h);           // only near the surface: the cups are a surface detail
                }
                for (int k = 0; k < NV; k++) d = Math.Min(d, CapsuleDist(x, y, h, k) - CvR[k]); // caves and the arch are cut last
                for (int k = 0; k < NG; k++) d = Math.Min(d, GrottoDist(x, y, h, k));      // the waterline grottos
                return d;
            }
            /// <summary>A smooth minimum (polynomial, radius k): a and b meet in a curve instead of a corner.</summary>
            static double SMin(double a, double b, double k) { double e = Math.Max(k - Math.Abs(a - b), 0) / k; return Math.Min(a, b) - e * e * k * 0.25; }
            /// <summary>Signed distance into a waterline grotto (negative inside): a half-dome on the waterline, a little taller than wide.</summary>
            double GrottoDist(double x, double y, double h, int k)
            {
                double dx = x - GrX[k], dy = y - GrY[k], dz = (h + 0.8) / 1.25;
                return Math.Sqrt(dx * dx + dy * dy + dz * dz) - GrR[k];
            }
            /// <summary>Metres cut back by the old, tilted waterline notches (0 away from them).</summary>
            double OldWaterlines(double x, double y, double h)
            {
                double c = 0;
                for (int k = 0; k < NO; k++)
                {
                    double v = (h - (OwH[k] + OwSx[k] * x + OwSy[k] * y)) / (0.8 * NotchHalf);
                    if (v > -1 && v < 1) c = Math.Min(c, -OwDepth[k] * (1 - v * v));
                }
                return c;
            }
            /// <summary>The runnels' depth at this point of a wall: vertical grooves around the berg, wandering a little, fading at the top and the notch.</summary>
            double Runnel(double x, double y, double h, double t)
            {
                double s = Math.Atan2(y, x) * 0.25 * (L + W) + 1.2 * (Noise(x * 0.05, y * 0.05, h * 0.05) - 0.5) * RunLambda;   // metres round the berg
                double f = s / RunLambda; f -= Math.Floor(f);
                double g = Math.Max(0, Math.Cos((f - 0.5) * 2 * Math.PI)); g = g * g * g;
                double fade = Math.Min(1, (h - NotchHalf - 0.5) / 2.0) * Math.Min(1, (t - 1.0 - h) / 3.0);
                return RunDepth * g * Math.Max(0, fade) * (0.6 + 0.8 * Hsh((int)Math.Floor(s / RunLambda), 13, 5));
            }

            /// <summary>The notch: metres the side is cut back at this height (0 away from the waterline); none on the ram's side under the water.</summary>
            double NotchCut(double h, double x, double y)
            {
                if (NotchDepth <= 0) return 0;
                double u = (h - 0.5) / NotchHalf; if (u <= -1 || u >= 1) return 0;
                return -NotchDepth * (1 - u * u);
            }
            /// <summary>The ram: metres the side runs out under the water on the ram's side.</summary>
            double RamOut(double x, double y, double h)
            {
                if (RamLen <= 0 || h > -0.5 || h < -RamDepth) return 0;
                double len = Math.Sqrt(x * x + y * y); if (len < 1e-6) return 0;
                double c = (x * RamDirX + y * RamDirY) / len; if (c <= 0.3) return 0;
                double t = (c - 0.3) / 0.7, v = -h / RamDepth;
                return RamLen * t * t * (1 - v * v) + NotchDepth;                         // under the notch the ice is whole, and it runs out
            }
            /// <summary>Signed distance to the crevasses (negative inside a crack), or a large value.</summary>
            double Crevasse(double x, double y, double t, double h)
            {
                double best = 1e9;
                for (int k = 0; k < NC; k++)
                {
                    double off = Math.Abs(x * CrNx[k] + y * CrNy[k] - CrA[k]) - 0.5 * CrW[k] * Math.Max(0.15, 1 - (t - h) / CrDepth[k]);   // narrowing downward
                    if (t - h > CrDepth[k]) continue;
                    if (off < best) best = off;
                }
                return best < 1e8 ? best : 1e9;
            }
            double CapsuleDist(double x, double y, double z, int k)
            {
                double ax = CvBx[k] - CvAx[k], ay = CvBy[k] - CvAy[k], az = CvBz[k] - CvAz[k];
                double px = x - CvAx[k], py = y - CvAy[k], pz = z - CvAz[k];
                double t = Math.Max(0, Math.Min(1, (px * ax + py * ay + pz * az) / (ax * ax + ay * ay + az * az)));
                double dx = px - ax * t, dy = py - ay * t, dz = pz - az * t;
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            /// <summary>Scallops: Worley cups 3 m across, 0.6 m deep (GAME CHOICE, exaggerated -- header).</summary>
            double Scallop(double x, double y, double z) { return ScallopSized(x, y, z, 3.0, 0.6); }
            double ScallopSized(double x, double y, double z, double cell, double depth)
            {
                double fx = x / cell, fy = y / cell, fz = z / cell; int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy), iz = (int)Math.Floor(fz);
                double f1 = 9;
                for (int c = -1; c <= 1; c++) for (int bq = -1; bq <= 1; bq++) for (int a = -1; a <= 1; a++)
                {
                    int X = ix + a, Y = iy + bq, Z = iz + c;
                    double px = X + Hsh(X, Y, Z), py = Y + Hsh(X + 31, Y, Z), pz = Z + Hsh(X, Y + 17, Z);
                    double dd = (px - fx) * (px - fx) + (py - fy) * (py - fy) + (pz - fz) * (pz - fz);
                    if (dd < f1) f1 = dd;
                }
                double r = Math.Sqrt(f1);                                                     // 0 at a cup's centre .. about 0.7 at its rim
                return depth * Math.Max(0, 1 - r / 0.7) * Math.Max(0, 1 - r / 0.7);
            }

            /// <summary>The material of a solid voxel (d = how far inside it is, metres).</summary>
            public byte MaterialAt(double x, double y, double h, double d)
            {
                // dirty bands: tilted, and only below BandTop (most of the debris is near the glacier's old bed, low in the berg)
                double along = x * BandNx + h * BandNz;
                if (h < BandTop)
                {
                    double u = along / BandSpacing; u -= Math.Floor(u);
                    if (u * BandSpacing < BandThick && Hsh((int)Math.Floor(along / BandSpacing), 7, 3) < 0.6) return MatDirt;
                }
                // blue on fresh faces: near a crevasse, a cave, the notch, under the water near the surface, and in thin veins
                bool surface = d < 1.6;
                if (surface)
                {
                    // 2026-11-07: at and under the waterline the faces are wave- and melt-scalloped, wet ([P3] [P5] [P12] in BergIce.cs)
                    if (h < 1.2) return MatWashed;
                    if (NotchDepth > 0 && Math.Abs(h - 0.5) < NotchHalf + 0.5) return MatWashed;
                    for (int k = 0; k < NV; k++) if (CapsuleDist(x, y, h, k) - CvR[k] < 2.0) return MatBlue;
                    for (int k = 0; k < NG; k++) if (GrottoDist(x, y, h, k) < 1.6) return MatBlue;   // the grottos' roofs ("Tabulaires 03")
                    double t = Math.Max(0, Top(x, y)); if (Crevasse(x, y, t, h) < 2.0) return MatBlue;
                }
                // 2026-11-07: the thin tilted blue veins (one voxel thick: dashed stairs) are gone; the white ice's texture carries its blue layer
                // lines ([P2] [P8]), and fresh faces (crevasses, caves) stay blue
                return MatWhite;
            }

            // seeded 3-D value noise, two octaves, 0..1
            double Noise(double x, double y, double z) { return 0.65 * V(x, y, z) + 0.35 * V(x * 2.3 + 17, y * 2.3 - 5, z * 2.3 + 3); }
            double V(double x, double y, double z)
            {
                int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y), zi = (int)Math.Floor(z);
                double fx = x - xi, fy = y - yi, fz = z - zi; fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
                double c000 = Hsh(xi, yi, zi), c100 = Hsh(xi + 1, yi, zi), c010 = Hsh(xi, yi + 1, zi), c110 = Hsh(xi + 1, yi + 1, zi);
                double c001 = Hsh(xi, yi, zi + 1), c101 = Hsh(xi + 1, yi, zi + 1), c011 = Hsh(xi, yi + 1, zi + 1), c111 = Hsh(xi + 1, yi + 1, zi + 1);
                double a = c000 + (c100 - c000) * fx, bb = c010 + (c110 - c010) * fx, c = c001 + (c101 - c001) * fx, d = c011 + (c111 - c011) * fx;
                double e = a + (bb - a) * fy, g = c + (d - c) * fy;
                return e + (g - e) * fz;
            }
            double Hsh(int x, int y, int z)
            {
                unchecked
                {
                    uint h = (uint)(x * 374761393 + y * 668265263 + z * 1274126177 + Seed * 1442695041);
                    h = (h ^ (h >> 13)) * 1274126177; h ^= h >> 16;
                    return (h & 0xFFFFFF) / (double)0xFFFFFF;
                }
            }
        }
    }
}
