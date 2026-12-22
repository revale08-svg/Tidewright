// THE 3D WATER LAYER (2026-11-12, the back port). Game-free (test/hydro/Cells3DCheck).
//
// Overlord, 2026-11-12: "Keen has better flow then we do so I would like to get that worked in on our end"; "Now the back port";
// he chose: Keen's 3D cell layout, OUR rules. Lab FlowCompare measured Keen's SE2 cell method (VRage.Water, read with dnmeta --cs) against
// Hydro's water core: Keen's still lake moves (4.6 m/s inside), loses 0.45 % as "residue", compresses 16 % at 8 m, and its dam-break
// front runs at 0.23 cells a tick; Hydro's core is exact. What Keen HAS that the columns cannot: water in 3D -- it falls, goes through
// holes, fills rooms and caves, runs under and over things. So this layer takes Keen's LAYOUT (cubes, six faces, solid cells, a
// flow vector per cell, only wet cells and their neighbours worked) and runs it on Hydro's rules:
//
//   MASS     every cell holds a whole number of ticks (Full = 2^30 ticks = one cell of water); water only moves from a cell to a
//            neighbour as whole ticks; the part of a face's flow under a tick is owed to the face (as Basin). Poured - Drained == Held.
//   HEAD     the piezometric head H (m): a cell that is not full has its own surface, H = y0 + fill * Dx; a full cell under air has
//            H = its top. A full cell under water takes the head of the water around it: Laplace(H) = 0 over the full cells (the
//            incompressible limit, potential flow) over the ROOFED full cells (a solid over their water: rooms, pipes, under a slab),
//            solved by Gauss-Seidel sweeps warm-started from the last step; under open water a full cell takes the head of the water
//            over it (hydrostatic), so an open column is exactly Basin's shallow-water law. Still water: H is the same everywhere (a
//            lake stays still); a pipe between two tanks: H falls linearly.
//   SETTLING water in a cell over a cell that is not full but holds water (or has its floor) lands on it at once: only a cell with air
//            under its whole height is a fall (the grid's layers are not falls).
//   ENERGY   water falling into a cell with air in it is held to Bernoulli: u <= sqrt(2 g (H + v^2/2g - y_face)) (an orifice runs
//            at Torricelli's speed, a fall at free-fall speed, never faster).
//            No compression: a cell never holds more than Full except for a moment inside a step (the overflow is pushed on
//            -- to the neighbour whose water stands lowest).
//   MOMENTUM per face, as Basin: the head (surface-slope) term, Basin's momentum-conservative upwind ADVECTION in three directions
//            (Stelling & Duinmeijer 2003), semi-implicit Manning friction on a face over a solid floor:
//              u' = (u - g dt (H_b - H_a) / Dx - dt adv) / (1 + g dt n^2 |u'| / h^(4/3))
//            On a vertical face the same law gives free fall: water over air sees a head drop of about a cell per cell, so it
//            accelerates at about g; water over water sees none.
//   FACES    horizontal: the wet height on the face is the higher side's head over the face's bottom, 0 .. Dx (an empty cell's
//            head is its floor); vertical: down from any wet cell into a cell with room; up only out of a FULL cell (pressure).
//   FLOW     per cell, the mean of its six face velocities (m/s, world axes of the grid): for drag on bodies, turbines and the
//            shader's flow map.
// Axes: X, Y (UP, against gravity), Z. Outside the grid is solid.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed class Cells3D
    {
        internal const long Full = 1L << 30;                // ticks in a full cell
        public readonly int NX, NY, NZ, N;
        public readonly double Dx, CellVolume;
        public readonly bool[] Solid;
        public readonly long[] W;                            // water, ticks
        public readonly double[] H;                          // head, m (NaN: no water and no head)
        public float[] Ux, Uy, Uz;                  // face velocity, m/s, on the + face of each cell (x+1, y+1, z+1)
        readonly double[] _oweX, _oweY, _oweZ;               // owed flow per face, ticks
        readonly double[] _fx, _fy, _fz;                     // this step's flow per face, ticks, + toward the higher index
        readonly double[] _scale, _speed2;
        float[] _ux2, _uy2, _uz2;
        readonly float[] _qx, _qy, _qz;                      // the last substep flux per metre of face width, m^2/s (u x wet height)
        readonly bool[] _roofed;
        public double G = 9.81, Manning = Basin.ManningDefault;
        public int Sweeps = 12;                              // Gauss-Seidel sweeps of the head per step
        public long Poured, Drained;
        public double MaxSpeed; public int Substeps;

        public Cells3D(int nx, int ny, int nz, double dx)
        {
            NX = nx; NY = ny; NZ = nz; N = nx * ny * nz; Dx = dx; CellVolume = dx * dx * dx;
            Solid = new bool[N]; W = new long[N]; H = new double[N];
            Ux = new float[N]; Uy = new float[N]; Uz = new float[N];
            _oweX = new double[N]; _oweY = new double[N]; _oweZ = new double[N];
            _fx = new double[N]; _fy = new double[N]; _fz = new double[N]; _scale = new double[N]; _speed2 = new double[N]; _roofed = new bool[N];
            _ux2 = new float[N]; _uy2 = new float[N]; _uz2 = new float[N]; _qx = new float[N]; _qy = new float[N]; _qz = new float[N];
            for (int c = 0; c < N; c++) H[c] = double.NaN;
        }

        public int Index(int x, int y, int z) { return x + NX * (y + NY * z); }
        public long Held { get { long s = 0; for (int c = 0; c < N; c++) s += W[c]; return s; } }
        public long LedgerError { get { return Poured - Drained - Held; } }
        public double Fill(int c) { return W[c] / (double)Full; }
        public void Pour(int c, long ticks) { if (Solid[c] || ticks <= 0) return; W[c] += ticks; Poured += ticks; }
        public void Drain(int c, long ticks) { ticks = Math.Min(ticks, W[c]); W[c] -= ticks; Drained += ticks; }

        /// <summary>The flow at a cell (m/s): the mean of the velocities on its six faces.</summary>
        public void Flow(int x, int y, int z, out double fx, out double fy, out double fz)
        {
            int c = Index(x, y, z);
            fx = 0.5 * (Ux[c] + (x > 0 ? Ux[c - 1] : 0));
            fy = 0.5 * (Uy[c] + (y > 0 ? Uy[c - NX] : 0));
            fz = 0.5 * (Uz[c] + (z > 0 ? Uz[c - NX * NY] : 0));
        }

        bool Open(int x, int y, int z) { return x >= 0 && y >= 0 && z >= 0 && x < NX && y < NY && z < NZ && !Solid[Index(x, y, z)]; }

        /// <summary>Advance dt seconds, in substeps so no face moves more than half a cell and no long wave crosses more than one.</summary>
        public void Step(double dt)
        {
            Box();
            double maxDepth = 0; int sx = NX * NY;
            for (int z = Z0; z <= Z1; z++) for (int x = X0; x <= X1; x++)
            {
                double run = 0;
                for (int y = 0; y < NY; y++) { int c = Index(x, y, z); if (W[c] > 0) { run += Fill(c) * Dx; if (run > maxDepth) maxDepth = run; } else run = 0; }
            }
            double vmax = 0; for (int c = 0; c < N; c++) { vmax = Math.Max(vmax, Math.Abs(Ux[c])); vmax = Math.Max(vmax, Math.Abs(Uy[c])); vmax = Math.Max(vmax, Math.Abs(Uz[c])); }
            double wave = Math.Sqrt(G * Math.Max(maxDepth, Dx)) + vmax;
            int n = Math.Max(1, (int)Math.Ceiling(dt * wave / (0.5 * Dx)));
            if (n > 64) n = 64;
            Substeps = n;
            for (int s = 0; s < n; s++) Sub(dt / n);
            MaxSpeed = 0; for (int c = 0; c < N; c++) { MaxSpeed = Math.Max(MaxSpeed, Math.Abs(Ux[c])); MaxSpeed = Math.Max(MaxSpeed, Math.Abs(Uy[c])); MaxSpeed = Math.Max(MaxSpeed, Math.Abs(Uz[c])); }
        }

        void Heads()
        {
            // 1. Top down: a cell not full has its own surface; a full cell under air its top; a full cell under OPEN water the head of the
            //    water over it (hydrostatic: the column reduces exactly to the shallow-water law of Basin); a full cell under a solid, or
            //    under water that is itself roofed, is ROOFED -- its head comes from step 2.
            for (int z = Z0; z <= Z1; z++) for (int x = X0; x <= X1; x++)
                for (int y = Y1; y >= Y0; y--)
                {
                    int c = Index(x, y, z); _roofed[c] = false;
                    if (Solid[c] || W[c] == 0) { H[c] = double.NaN; continue; }
                    double y0 = y * Dx;
                    if (W[c] < Full) { H[c] = y0 + Fill(c) * Dx; continue; }
                    int up = y + 1 < NY ? c + NX : -1;
                    if (up >= 0 && !Solid[up] && W[up] > 0 && !_roofed[up]) { H[c] = Math.Max(y0 + Dx, H[up]); continue; }
                    if (up >= 0 && !Solid[up] && W[up] == 0) { H[c] = y0 + Dx; continue; }
                    _roofed[c] = true;
                    if (double.IsNaN(H[c]) || H[c] < y0 + Dx) H[c] = y0 + Dx;   // warm start
                }
            // 2. Laplace(H) = 0 over the roofed cells (Gauss-Seidel, warm-started), the other wet cells as fixed heads, air and solid as walls.
            //    A roofed cell under water keeps at least the head of the water over it plus its own height (it cannot pull water up).
            for (int it = 0; it < Sweeps; it++)
                for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
                {
                    int c = Index(x, y, z);
                    if (!_roofed[c]) continue;
                    double s = 0; int k = 0;
                    Add(x - 1, y, z, ref s, ref k); Add(x + 1, y, z, ref s, ref k); Add(x, y - 1, z, ref s, ref k);
                    Add(x, y + 1, z, ref s, ref k); Add(x, y, z - 1, ref s, ref k); Add(x, y, z + 1, ref s, ref k);
                    if (k > 0) H[c] = Math.Max(y * Dx + Dx, s / k);
                }
            // 3. Roofed heads pass down open stacks under them (a full cell under a roofed one is roofed too, so nothing to do) -- and the
            //    cells' speed for the energy limit.
            for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
            {
                int c = Index(x, y, z);
                if (Solid[c] || W[c] == 0) { _speed2[c] = 0; continue; }
                double fx, fy, fz; Flow(x, y, z, out fx, out fy, out fz); _speed2[c] = fx * fx + fy * fy + fz * fz;
            }
        }
        void Add(int x, int y, int z, ref double s, ref int k)
        {
            if (!Open(x, y, z)) return; int c = Index(x, y, z);
            if (W[c] == 0 || double.IsNaN(H[c])) return;
            s += H[c]; k++;
        }

        // An empty cell's head: the surface of the water under it when that water is right below (the same column's level -- else a sheet
        // one layer up would see only the cell's floor and push too little), else its floor.
        double HeadOf(int c, int y)
        {
            if (W[c] > 0) return H[c];
            if (y > 0) { int d = c - NX; if (!Solid[d] && W[d] > 0 && !double.IsNaN(H[d])) return Math.Min(y * Dx, H[d]); }
            return y * Dx;
        }

        // THE ACTIVE BOX (2026-11-13, Keen's "only wet cells and their neighbours" in its simplest form): every substep works only the box
        // round the cells holding water or a moving face, padded by 2 cells (water moves at most half a cell a substep). Dry ground costs
        // one scan of W a substep, nothing more.
        public int X0, Y0, Z0, X1 = -1, Y1 = -1, Z1 = -1;
        public long BoxCells { get { return X1 < X0 ? 0 : (long)(X1 - X0 + 1) * (Y1 - Y0 + 1) * (Z1 - Z0 + 1); } }
        public bool FullBox;   // test only: work the whole grid (the identity check against the box)
        void Box()
        {
            if (FullBox) { X0 = Y0 = Z0 = 0; X1 = NX - 1; Y1 = NY - 1; Z1 = NZ - 1; return; }
            int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = -1, y1 = -1, z1 = -1;
            for (int z = 0; z < NZ; z++) for (int y = 0; y < NY; y++) for (int x = 0; x < NX; x++)
            {
                int c = Index(x, y, z);
                if (W[c] == 0 && Ux[c] == 0 && Uy[c] == 0 && Uz[c] == 0) continue;
                if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; if (z < z0) z0 = z; if (z > z1) z1 = z;
            }
            if (x1 < 0) { X0 = Y0 = Z0 = 0; X1 = Y1 = Z1 = -1; return; }
            X0 = Math.Max(0, x0 - 2); Y0 = Math.Max(0, y0 - 2); Z0 = Math.Max(0, z0 - 2); X1 = Math.Min(NX - 1, x1 + 2); Y1 = Math.Min(NY - 1, y1 + 2); Z1 = Math.Min(NZ - 1, z1 + 2);
        }

        void Sub(double dt)
        {
            Box();
            if (X1 < X0) return;
            Heads();
            double g = G, n2 = Manning * Manning, cap = 0.5 * Dx / dt, a2 = Dx * Dx;
            // MOMENTUM: new face velocities from the old (second buffer), then the flow each face would carry
            for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
            {
                int a = Index(x, y, z);
                _ux2[a] = _uy2[a] = _uz2[a] = 0;
                if (Solid[a]) continue;
                if (x + 1 < NX && !Solid[a + 1] && (W[a] > 0 || W[a + 1] > 0))
                {
                    int b = a + 1; double ha = HeadOf(a, y), hb = HeadOf(b, y), hf = Math.Max(0, Math.Min(Dx, Math.Max(ha, hb) - y * Dx));
                    _ux2[a] = FaceU(0, a, b, x, y, z, Ux[a], ha, hb, hf, dt, g, n2, Floor(x, y, z) || Floor(x + 1, y, z), cap);
                }
                if (z + 1 < NZ && !Solid[a + NX * NY] && (W[a] > 0 || W[a + NX * NY] > 0))
                {
                    int b = a + NX * NY; double ha = HeadOf(a, y), hb = HeadOf(b, y), hf = Math.Max(0, Math.Min(Dx, Math.Max(ha, hb) - y * Dx));
                    _uz2[a] = FaceU(2, a, b, x, y, z, Uz[a], ha, hb, hf, dt, g, n2, Floor(x, y, z) || Floor(x, y, z + 1), cap);
                }
                if (y + 1 < NY && !Solid[a + NX] && (W[a] > 0 || W[a + NX] > 0))
                {
                    int b = a + NX;
                    double ha = HeadOf(a, y), hb = HeadOf(b, y + 1);
                    if (W[b] == 0 && W[a] < Full) _uy2[a] = Uy[a] < 0 && W[a] > 0 ? Uy[a] : 0;   // nothing above now: a falling stream keeps its speed on the face
                    else                                                                       // between its drops (else each drop starts again from rest)
                    {
                        // into a cell with air in it the pressure at the face is the air's: the water above falls at g; else the head law
                        double u = W[a] < Full ? Uy[a] - g * dt : Uy[a] - g * dt * (hb - ha) / Dx;
                        u -= dt * Adv(1, a, b, x, y, z, Uy[a], dt);   // the stream carries its speed down (limited: never past the upwind mean)
                        if (u > 0 && W[a] < Full) u = 0;                                // up only out of a full cell
                        if (u < 0 && W[b] == 0) u = 0;                                  // down only out of a wet cell
                        if (u < 0 && W[a] >= Full && hb <= ha) u = 0;
                        // ENERGY: water going down into a cell with air in it is no faster than its total head over the face allows,
                        // u <= sqrt(2 g (H_b + v_b^2 / 2g - y_face)) (Bernoulli; Torricelli at an orifice, free fall in a fall).
                        if (u < 0 && W[a] < Full)
                        {
                            // b resting on water or rock: its head (the orifice: Torricelli). b itself falling (partial, air under it): its water
                            // may span the whole cell and comes in at the speed of the face over it -- each cell of drop adds 2 g Dx to v^2.
                            double vin = b + NX < N && y + 2 < NY ? Uy[b] : 0;   // b's top face (this substep's new value is in _uy2 only for faces done; the old one is fine)
                            double e = W[b] < Full && W[a] < Full ? Dx + vin * vin / (2 * g) : HeadOf(b, y + 1) + _speed2[b] / (2 * g) - (y + 1) * Dx;
                            double lim = Math.Sqrt(2 * g * Math.Max(0, e));
                            if (-u > lim) u = -lim;
                        }
                        _uy2[a] = (float)Math.Max(-cap, Math.Min(cap, u));
                    }
                }
            }
            var t = Ux; Ux = _ux2; _ux2 = t; t = Uy; Uy = _uy2; _uy2 = t; t = Uz; Uz = _uz2; _uz2 = t;
            for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
            {
                int a = Index(x, y, z);
                _fx[a] = _fy[a] = _fz[a] = 0; _qx[a] = _qy[a] = _qz[a] = 0;
                if (Solid[a]) continue;
                if (Ux[a] != 0) { double hf = Math.Max(0, Math.Min(Dx, Math.Max(HeadOf(a, y), HeadOf(a + 1, y)) - y * Dx)); _qx[a] = (float)(Ux[a] * hf); _fx[a] = Ux[a] * hf * Dx * dt / CellVolume * Full; }
                if (Uz[a] != 0) { double hf = Math.Max(0, Math.Min(Dx, Math.Max(HeadOf(a, y), HeadOf(a + NX * NY, y)) - y * Dx)); _qz[a] = (float)(Uz[a] * hf); _fz[a] = Uz[a] * hf * Dx * dt / CellVolume * Full; }
                if (Uy[a] != 0) { _qy[a] = (float)(Uy[a] * Dx * Math.Min(1.0, Fill(Uy[a] < 0 && a + NX < N ? a + NX : a))); _fy[a] = Uy[a] * a2 * dt / CellVolume * Full; }
            }
            // MASS: no cell gives more than it holds
            for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
            {
                int c = Index(x, y, z);
                if (Solid[c]) { _scale[c] = 1; continue; }
                double o = 0;
                if (_fx[c] > 0) o += _fx[c]; if (_fy[c] > 0) o += _fy[c]; if (_fz[c] > 0) o += _fz[c];
                if (c % NX > 0 && _fx[c - 1] < 0) o -= _fx[c - 1];
                if ((c / NX) % NY > 0 && _fy[c - NX] < 0) o -= _fy[c - NX];
                if (c / (NX * NY) > 0 && _fz[c - NX * NY] < 0) o -= _fz[c - NX * NY];
                _scale[c] = o > W[c] ? W[c] / o : 1;
            }
            Move(_fx, _oweX, Ux, 1);
            Move(_fy, _oweY, Uy, NX);
            Move(_fz, _oweZ, Uz, NX * NY);
            Overflow();
            Settle();
        }

        bool Floor(int x, int y, int z) { return y == 0 || Solid[Index(x, y - 1, z)]; }

        float FaceU(int d, int a, int b, int x, int y, int z, float u0, double ha, double hb, double hf, double dt, double g, double n2, bool floor, double cap)
        {
            if (hf <= 1e-6) return 0;
            double u = u0 - g * dt * (hb - ha) / Dx - dt * Adv(d, a, b, x, y, z, u0, dt);
            if (floor && n2 > 0) u /= 1 + g * dt * n2 * Math.Abs(u) / Math.Pow(hf, 4.0 / 3.0);
            // ENERGY (2026-11-12, measured on a Cosmos cave: a thin film's face, its water held back by the outflow limit, gained speed every
            // substep -- 142 m/s and more substeps, so a higher cap): no faster than the upwind water's total head over the face's floor allows
            int up = u > 0 ? a : b; double e = HeadOf(up, y) + _speed2[up] / (2 * g) - y * Dx;
            double lim = Math.Sqrt(2 * g * Math.Max(0, e));
            if (Math.Abs(u) > lim) u = Math.Sign(u) * lim;
            return (float)Math.Max(-cap, Math.Min(cap, u));
        }

        /// <summary>ADVECTION of the face's momentum, Basin's momentum-conservative upwind form (Stelling & Duinmeijer 2003) in three
        /// directions: along the face's own axis with the fluxes at the cell centres either side, across it with the other two families'
        /// fluxes. Returns the advective part of du/dt (m/s^2). Without it the local inertial law runs a dam-break front at 37 % of
        /// Ritter's (measured, Lab: Basin with Advection off, 30 m of 81 m in 4 s; this layer before it, 25 m).</summary>
        double Adv(int d, int a, int b, int x, int y, int z, double u, double dt)
        {
            double hm = 0.5 * (Fill(a) + Fill(b)) * Dx;
            if (hm <= 1e-4) return 0;
            float[] U = d == 0 ? Ux : d == 1 ? Uy : Uz, Q = d == 0 ? _qx : d == 1 ? _qy : _qz;
            int s = d == 0 ? 1 : d == 1 ? NX : NX * NY, co = d == 0 ? x : d == 1 ? y : z, nn = d == 0 ? NX : d == 1 ? NY : NZ;
            double adv = 0, k = 0;   // adv = sum q_i (u - u_i); k = sum q_i
            bool back = co > 0, fwd = co + 2 < nn;
            double qa = 0.5 * (Q[a] + (back ? Q[a - s] : 0)), qb = 0.5 * (Q[a] + (fwd ? Q[a + s] : 0));
            if (qa > 0 && back) { adv += qa * (u - U[a - s]); k += qa; }
            if (qb < 0 && fwd) { adv += qb * (U[a + s] - u); k -= qb; }
            for (int e = 0; e < 3; e++)
            {
                if (e == d) continue;
                float[] Qo = e == 0 ? _qx : e == 1 ? _qy : _qz;
                int p = e == 0 ? 1 : e == 1 ? NX : NX * NY, ce = e == 0 ? x : e == 1 ? y : z, ne = e == 0 ? NX : e == 1 ? NY : NZ;
                if (ce > 0) { double ql = 0.5 * (Qo[a - p] + Qo[b - p]); if (ql > 0) { adv += ql * (u - U[a - p]); k += ql; } }
                if (ce + 1 < ne) { double qh = 0.5 * (Qo[a] + Qo[b]); if (qh < 0) { adv += qh * (U[a + p] - u); k -= qh; } }
            }
            // LIMIT (2026-11-12, measured on a Cosmos cave: thin films took 500+ m/s): the upwind step is a weighted mean of the upwind
            // velocities only while dt * sum(q) / (hm Dx) <= 1; past that it overshoots. Held there: u becomes the upwind mean, no further.
            double c = dt * k / (hm * Dx);
            return c > 1 ? adv / (hm * Dx) / c : adv / (hm * Dx);
        }

        void Move(double[] f, double[] owe, float[] u, int step)
        {
            for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
            {
                int a = Index(x, y, z);
                if (f[a] == 0) continue;
                int b = a + step;
                double q = f[a] * (f[a] > 0 ? _scale[a] : _scale[b]) + owe[a];
                long t = (long)q;   // toward zero
                if (t > 0) t = Math.Min(t, W[a]); else if (t < 0) t = -Math.Min(-t, W[b]);
                owe[a] = q - t;
                if (Math.Abs(owe[a]) > Full) owe[a] = 0;
                W[a] -= t; W[b] += t;
            }
        }

        /// <summary>SETTLING: water in a cell over a cell that is not full, where that lower cell's water (or its floor) is within the cell --
        /// the water lands on it at once, as whole ticks: a sheet that runs sideways onto a surface one layer up is not a 1 m fall, only
        /// the grid's layering. A cell with AIR under its whole height (empty, over air) is a real fall and is left to the face law.</summary>
        void Settle()
        {
            for (int z = Z0; z <= Z1; z++) for (int x = X0; x <= X1; x++)
                for (int y = Math.Max(1, Y0); y <= Y1; y++)
                {
                    int b = Index(x, y, z), a = b - NX;
                    if (W[b] == 0 || Solid[a] || W[a] >= Full) continue;
                    bool rests = W[a] > 0 || y - 1 == 0 || Solid[a - NX] || W[a - NX] >= Full;
                    if (!rests) continue;
                    long m = Math.Min(W[b], Full - W[a]);
                    W[b] -= m; W[a] += m;
                }
        }

        /// <summary>Water over Full moves on, as whole ticks, to the open neighbour whose water stands LOWEST (its head; an empty cell's
        /// is the surface under it or its floor) and has room -- up only when that is the lowest (a room filling from below, a pipe).
        /// Sealed and full all round: it stays (the only place a cell may hold more than Full).</summary>
        void Overflow()
        {
            int[] dx = { -1, 1, 0, 0, 0, 0 }, dy = { 0, 0, 0, 0, -1, 1 }, dz = { 0, 0, -1, 1, 0, 0 };
            for (int pass = 0; pass < 6; pass++)
            {
                bool any = false;
                for (int z = Z0; z <= Z1; z++) for (int y = Y0; y <= Y1; y++) for (int x = X0; x <= X1; x++)
                {
                    int c = Index(x, y, z); long ex = W[c] - Full;
                    if (ex <= 0) continue;
                    any = true;
                    int to = -1; double best = double.MaxValue;
                    for (int k = 0; k < 6; k++)
                    {
                        int xx = x + dx[k], yy = y + dy[k], zz = z + dz[k];
                        if (!Open(xx, yy, zz)) continue; int d = Index(xx, yy, zz);
                        if (W[d] >= Full) continue;
                        double h = W[d] > 0 ? yy * Dx + Fill(d) * Dx : HeadOf(d, yy);
                        if (h < best) { best = h; to = d; }
                    }
                    if (to < 0 && Open(x, y + 1, z)) to = c + NX;   // full all round: up (it rises)
                    if (to < 0) continue;
                    long m = to == c + NX && W[to] >= Full ? ex : Math.Min(ex, Full - W[to]);
                    if (m <= 0) continue;
                    W[c] -= m; W[to] += m;
                }
                if (!any) break;
            }
        }
    }
}
