// 2026-11-07 GIANT TABULAR ICEBERGS, with the RAMPART AND MOAT (owner: "you mentioned a gap in our generator that needs fixed. larger
// bergs to fit that rampart-moat"; "A procedural data provider is fine as long as you can do it right").
//
// WHY A NEW KIND. The rampart-moat is the bending of the slab near its edge: the submerged foot left by wave erosion pushes the edge up,
// and the slab answers as an elastic beam on the water (Wagner et al. 2014). Its scale is the buoyancy length
//     l_w = (B / (rho_w g))^(1/4),  B = E h^3 / (12 (1 - nu^2))                                   (Wagner et al. 2014, eq. 2)
// several hundred metres for a slab 200-400 m thick, so it needs a berg kilometres across -- far past what a dense byte array holds
// (8 km x 6 km x 300 m = 1.4e10 voxels). So a giant berg is a FIELD: the game asks for any box at any level of detail and gets it
// computed (GiantBergProvider, the game's IMyStorageDataProvider, as Keen's own asteroid and planet providers work). Game-free here.
//
// WHERE THE NUMBERS COME FROM
//   Profile of the rampart-moat: w(x) = A exp(-x / (sqrt2 l_w)) cos(x / (sqrt2 l_w)), x in from the edge (Wagner et al. 2014, eq. 3,
//   the decaying solution of eq. 1 B w'''' + rho_w g w = Q): the rim highest at the edge, crossing zero at x = (pi/2) sqrt2 l_w, the moat
//   deepest at x = (3 pi / 4) sqrt2 l_w = 3.33 l_w, its depth e^(-3pi/4) |cos(3pi/4)| = 6.7% of the rampart's height. The whole slab
//   bends (top and bottom move together).
//   Rampart height A: 2..5 m (Scambos, Sergienko, Sargent, MacAyeal & Fastook 2005, "ICESat profiles of tabular iceberg margins and
//   iceberg breakup at low latitudes", Geophys. Res. Lett. 32, L23S09; their moat about 1.5 km wide).
//   E = 1 GPa (Wagner et al. 2014, after Vaughan 1995). nu = 0.3 (GAME CHOICE: the abstract states none; 0..0.33 moves l_w by 3%).
//   The foot: its stable length is l_crit = e^(pi/4)/6 (rho_w/rho_i) (h/l_w) sigma_y/(g (rho_w - rho_i)) (Wagner et al. 2014, eq. 4 --
//   RECONSTRUCTED from an extraction of the paper; it gives 57/11/82/52 m where the paper quotes 42/9/72/50 m, 5..26% long: marked),
//   sigma_y 100..500 kPa (the paper's range): 10..80 m out, under the waterline.
//   Thickness 200..400 m (Antarctic ice-shelf fronts; GAME CHOICE inside it), height:draft 1:5 the tabular class (Iceberg.cs), floating by
//   Archimedes (rho_i = IceModel.Rho 916.8, sea 1025) solved on the field itself.
//   Size: 4..9 km long, 0.55..0.9 as wide but at least 2 x 3.33 l_w + 1.5 km, so the moat lies whole inside (GAME CHOICE: real giant
//   bergs run to tens and hundreds of kilometres -- the US National Ice Center names those over 10 nautical miles).
// The wall details follow Iceberg.cs (studied photographs, Savage 2001): calving facets, the wave-cut notch, grottos along it.
using System;

namespace HopelessWorlds
{
    public sealed class GiantBerg
    {
        public const double RhoIce = 916.8, RhoSea = 1025.0, G = 9.81, YoungE = 1e9, Poisson = 0.3;   // E: Wagner 2014; nu GAME CHOICE
        public readonly int Seed;
        public readonly double Length, Width, Thickness, Freeboard, Draft, CornerR;
        public readonly double Lw, RampartA, FootLen, FootThick, SigmaY, NotchDepth, NotchHalf;
        public readonly int SizeVoxels;                 // the storage's side (a power of two), metres
        public readonly double WaterY;                  // the storage's Y of the waterline (Y is up)
        readonly int NF; readonly double[] FcNx, FcNy, FcNz, FcD;
        readonly int NG; readonly double[] GrX, GrY, GrR, GrA;     // GrA: angle round the middle, ascending
        int GrottoFrom(double ang) { int lo = 0, hi = NG; while (lo < hi) { int m = (lo + hi) >> 1; if (GrA[m] < ang - 0.02) lo = m + 1; else hi = m; } return lo; }
        readonly double CoastAmp;

        public static double BuoyancyLength(double h) { return Math.Pow(YoungE * h * h * h / (12 * (1 - Poisson * Poisson)) / (RhoSea * G), 0.25); }
        public static double CriticalFoot(double h, double sigmaY) { return Math.Exp(Math.PI / 4) / 6 * RhoSea / RhoIce * h / BuoyancyLength(h) * sigmaY / (G * (RhoSea - RhoIce)); }
        /// <summary>The rampart-moat bend at x metres in from the edge, per metre of rampart (Wagner 2014 eq. 3 shape).</summary>
        public static double Bend(double x, double lw) { double s = Math.Max(0, x) / (Math.Sqrt(2) * lw); return s > 12 ? 0 : Math.Exp(-s) * Math.Cos(s); }
        public static double MoatDistance(double lw) { return 0.75 * Math.PI * Math.Sqrt(2) * lw; }

        public GiantBerg(int seed)
        {
            Seed = seed; var r = new Random(seed * 7919 + 13);
            Thickness = 200 + 200 * r.NextDouble();
            Lw = BuoyancyLength(Thickness);
            double minW = 2 * MoatDistance(Lw) + 1500;
            Length = Math.Max(4000 + 5000 * r.NextDouble(), minW / 0.9);
            Width = Math.Max(Length * (0.55 + 0.35 * r.NextDouble()), minW);
            CornerR = 0.08 * Math.Min(Length, Width);
            RampartA = 2 + 3 * r.NextDouble();                                           // Scambos 2005
            SigmaY = 100e3 + 400e3 * r.NextDouble();                                     // Wagner 2014's range
            FootLen = CriticalFoot(Thickness, SigmaY) * (0.4 + 0.6 * r.NextDouble());    // a foot that has not yet broken off
            FootThick = Math.Min(0.25 * Thickness, 60);                                  // under 61 m (Wagner 2014, Event 1's bound)
            NotchDepth = 2 + 4 * r.NextDouble(); NotchHalf = 1.5 + 0.01 * Thickness;
            CoastAmp = 0.006 * Math.Min(Length, Width);
            // floating: a flat slab floats with rho_i/rho_w under the water; the bend, foot and notch move it a little -- solved below
            Draft = Thickness * RhoIce / RhoSea; Freeboard = Thickness - Draft;
            int size = 1; double need = Math.Max(Length, Width) + 2 * FootLen + 256; while (size < need) size <<= 1;
            SizeVoxels = size; WaterY = size / 2;
            // facets along the walls: one per about 80 m of rim, cut 1..6 m in, tilted up to 12 degrees
            double per = 2 * (Length + Width); NF = Math.Min(400, (int)(per / 80)); FcNx = new double[NF]; FcNy = new double[NF]; FcNz = new double[NF]; FcD = new double[NF];
            for (int k = 0; k < NF; k++)
            {
                double th = (k + r.NextDouble()) / NF * 2 * Math.PI, tilt = (r.NextDouble() - 0.5) * 2 * 12 * Math.PI / 180;
                double cx = Math.Cos(th), cy = Math.Sin(th), rr = RimRadius(cx, cy) - (1 + 5 * r.NextDouble());
                FcNx[k] = cx * Math.Cos(tilt); FcNy[k] = cy * Math.Cos(tilt); FcNz[k] = Math.Sin(tilt); FcD[k] = rr * Math.Cos(tilt);
            }
            // grottos along the notch every 12..30 m, in places
            var gx = new System.Collections.Generic.List<double[]>(); double along = 0;
            while (along < per && gx.Count < 2000)
            {
                double th = along / per * 2 * Math.PI, cx = Math.Cos(th), cy = Math.Sin(th), rk = 2.5 + 3 * r.NextDouble(), rr = RimRadius(cx, cy) - NotchDepth - 0.3 * rk;
                if (r.NextDouble() < 0.55) gx.Add(new[] { cx * rr, cy * rr, rk });
                along += 12 + 18 * r.NextDouble();
            }
            NG = gx.Count; GrX = new double[NG]; GrY = new double[NG]; GrR = new double[NG]; GrA = new double[NG];
            for (int k = 0; k < NG; k++) { GrX[k] = gx[k][0]; GrY[k] = gx[k][1]; GrR[k] = gx[k][2]; GrA[k] = Math.Atan2(GrY[k], GrX[k]); if (GrA[k] < 0) GrA[k] += 2 * Math.PI; }
            SolveFloat();
        }

        /// <summary>Signed distance into the footprint's rounded rectangle (positive inside), metres, with the coast's large wobble.</summary>
        double EdgeIn(double x, double y)
        {
            double ax = Math.Abs(x) - (0.5 * Length - CornerR), ay = Math.Abs(y) - (0.5 * Width - CornerR);
            double ox = Math.Max(ax, 0), oy = Math.Max(ay, 0);
            double sd = Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(ax, ay), 0) - CornerR;   // Inigo Quilez's rounded box
            double th = Math.Atan2(y, x);
            double wob = CoastAmp * (Math.Sin(3 * th + Seed) * 0.5 + Math.Sin(7 * th + 2.1 * Seed) * 0.3 + Math.Sin(17 * th + 0.7 * Seed) * 0.2);
            return -sd + wob;
        }
        /// <summary>The rim's distance from the middle along a direction (for placing facets and grottos): bisection on EdgeIn.</summary>
        double RimRadius(double cx, double cy)
        {
            double lo = 0, hi = Length + Width;
            for (int i = 0; i < 40; i++) { double m = 0.5 * (lo + hi); if (EdgeIn(cx * m, cy * m) > 0) lo = m; else hi = m; }
            return lo;
        }

        double _dShift;   // the solved draft change (metres, + deeper)

        /// <summary>The field: metres inside (+) or outside (-), x and y from the middle, h up from the waterline. About a signed distance
        /// near the surface (each part is metric: the top and bottom vertically, the walls horizontally).</summary>
        public double Inside(double x, double y, double h)
        {
            double e = EdgeIn(x, y);
            if (e < -FootLen - 30) return Math.Min(e + FootLen, -1.0);                  // far outside: cheap
            double w = RampartA * Bend(Math.Max(0, e), Lw);                             // the slab's bend here
            double top = Freeboard + w, bottom = -(Draft + _dShift) + w;
            double side = e;
            // the notch, cut back round the waterline
            double u = (h - 0.5) / NotchHalf; if (u > -1 && u < 1) side -= NotchDepth * (1 - u * u);
            // the foot: under the water the ice runs out FootLen past the wall, its top 1.5 m under, tapering over FootThick
            if (h < -1.5 && h > -FootThick - 20)
            {
                double v = (-1.5 - h) / FootThick, f = v < 1 ? 1 : Math.Max(0, 1 - (v - 1) * FootThick / 20);
                side = Math.Max(side, e + FootLen * f * Math.Min(1, (-1.5 - h) / 2.0));
            }
            double d = Math.Min(Math.Min(top - h, h - bottom), side);
            double ang = Math.Atan2(y, x); if (ang < 0) ang += 2 * Math.PI;
            if (h > -1.0 && e < 40)
            {
                int k0 = (int)(ang / (2 * Math.PI) * NF);                                // facets are laid round in order: only the near ones can cut
                for (int j = -3; j <= 3; j++)
                {
                    int k = ((k0 + j) % NF + NF) % NF;
                    double pd = FcD[k] - (x * FcNx[k] + y * FcNy[k] + h * FcNz[k]);
                    if (pd < d) d = pd;
                }
            }
            if (e < 12 && h > -4 && h < 8)
                for (int k = GrottoFrom(ang); k < NG && GrA[k] < ang + 0.02; k++)
                {
                    double dx = x - GrX[k], dy = y - GrY[k]; if (dx * dx + dy * dy > 100) continue;
                    double dz = (h + 0.8) / 1.25, gd = Math.Sqrt(dx * dx + dy * dy + dz * dz) - GrR[k];
                    if (gd < d) d = gd;
                }
            // the snow top: sastrugi (low wind-cut ridges, a few decimetres) -- GAME CHOICE
            if (top - h < 2) d += 0.25 * Math.Sin(x * 0.11 + 0.6 * Math.Sin(y * 0.031)) * Math.Cos(y * 0.07);
            return d;
        }

        public byte MaterialAt(double x, double y, double h, double inside)
        {
            if (h < 1.2) return Iceberg.MatWashed;
            double e = EdgeIn(x, y);
            double ang = Math.Atan2(y, x); if (ang < 0) ang += 2 * Math.PI;
            if (e < 14 && e > -1 && h < 8)
                for (int k = GrottoFrom(ang); k < NG && GrA[k] < ang + 0.02; k++) { double dx = x - GrX[k], dy = y - GrY[k], dz = (h + 0.8) / 1.25; if (Math.Sqrt(dx * dx + dy * dy + dz * dz) < GrR[k] + 1.6) return Iceberg.MatBlue; }   // the roof shell, not a column
            return Iceberg.MatWhite;
        }

        /// <summary>Storage voxel coordinates (Y up) to the berg's metres.</summary>
        public void ToBerg(double vx, double vy, double vz, out double x, out double y, out double h) { x = vx - SizeVoxels * 0.5; y = vz - SizeVoxels * 0.5; h = vy - WaterY; }

        /// <summary>Box test for the provider, in metres (conservative): 0 disjoint, 1 inside (all solid), 2 crossing.</summary>
        public int Box(double x0, double x1, double y0, double y1, double h0, double h1)
        {
            double reach = Math.Max(Length, Width) * 0.5 + FootLen + CoastAmp + 40;
            if (x0 > reach || x1 < -reach || y0 > reach || y1 < -reach) return 0;
            double hiTop = Freeboard + RampartA + 2, loBot = -(Draft + _dShift) - RampartA - 2;
            if (h0 > hiTop || h1 < loBot) return 0;
            // all four corners and the box well inside: the wall is far, the top above, the bottom below
            double coreTop = Freeboard - RampartA * 0.1 - 3, coreBot = -(Draft + _dShift) + RampartA + 3;
            if (h0 > coreBot && h1 < coreTop)
            {
                double mn = Math.Min(Math.Min(EdgeIn(x0, y0), EdgeIn(x1, y0)), Math.Min(EdgeIn(x0, y1), EdgeIn(x1, y1)));
                double diag = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                if (mn > 30 + diag) return 1;                                            // the rounded box is convex: corners in = box in (wobble < 30 m margin)
            }
            return 2;
        }

        /// <summary>Archimedes on the field: the draft moved until the part under the water is rho_i/rho_w of the whole (sampled on a 16 m
        /// grid in plan and 1 m in height near the faces -- the slab is flat between).</summary>
        void SolveFloat()
        {
            double want = RhoIce / RhoSea;
            for (int it = 0; it < 3; it++)
            {
                double above = 0, below = 0; double step = 16;
                for (double x = -0.5 * Length - FootLen; x <= 0.5 * Length + FootLen; x += step)
                    for (double y = -0.5 * Width - FootLen; y <= 0.5 * Width + FootLen; y += step)
                    {
                        double e = EdgeIn(x, y); if (e < -FootLen - 5) continue;
                        double w = RampartA * Bend(Math.Max(0, e), Lw);
                        double top = Freeboard + w, bot = -(Draft + _dShift) + w;
                        if (e > 60) { above += step * step * Math.Max(0, top); below += step * step * Math.Max(0, -bot); continue; }
                        for (double h = bot - 1; h <= top + 1; h += 1)
                        {
                            double v = Math.Max(0, Math.Min(1, Inside(x, y, h) + 0.5)) * step * step;
                            if (h >= 0) above += v; else below += v;
                        }
                    }
                double frac = below / (above + below);
                // d(frac)/d(draft) ~ above / (above+below)^2 per metre of plan area... move the bottom by the volume error over the area
                double area = Length * Width; _dShift += (want - frac) * (above + below) / area / (1 - want);
                LastFraction = frac;
            }
        }
        public double LastFraction;
    }
}
