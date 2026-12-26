// THE GPU WATER'S DATA (0.10.0). Game-free: built from a planet's manifest, a body's waves and its tile, with no device, so
// the checks (test/GpuCheck.cs) and the render kit (GpuScene) run exactly this code.
//   - Masks: the manifest's ocean mask as a texture the GPU reads one texel of (each texel already Manifest.OceanNear: the sea
//     or any of its eight neighbours), and the lake ids as they are (the shader tests a lake's eight neighbours itself, as
//     Manifest.LakeNear).
//   - Patches: one lat/long box per lake the GPU draws, over its outline and one cell round it, unwrapped across the
//     180-degree seam (a lake on the seam gets one box past +-180, not two).
//   - Waves: a body's WaveSet (and the one it is fading out of) as the shader's lists, with every phase that depends on
//     where the camera is taken here in double: Kx x + Ky y - w t + phase at the camera's plane point, mod 2 pi; the shader
//     adds only Kx dx + Ky dy for its own small offset from the camera. Float alone would lose the phase kilometres out.
//   - Codes: what the billboard emitter would have sent for this body (Emitter.Tri, MovingSurface), per body.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class GpuData
    {
        // ------------------------------------------------------------------ masks
        /// <summary>One byte a texel of the manifest's ocean-mask grid: 255 where Manifest.OceanNear holds there.</summary>
        internal static byte[] OceanNearMask(Manifest m)
        {
            int w = m.MaskW, h = m.MaskH;
            var near = new byte[w * h];
            if (m.Mask == null || w <= 0 || h <= 0) return near;
            var sea = new bool[w * h];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    long bit = (long)j * w + i;
                    sea[j * w + i] = (m.Mask[bit >> 3] >> (int)(bit & 7) & 1) != 0;
                }
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    bool any = false;
                    for (int dj = -1; dj <= 1 && !any; dj++)
                    {
                        int jj = j + dj; if (jj < 0 || jj >= h) continue;
                        for (int di = -1; di <= 1 && !any; di++) { int ii = ((i + di) % w + w) % w; if (sea[jj * w + ii]) any = true; }
                    }
                    near[j * w + i] = any ? (byte)255 : (byte)0;
                }
            return near;
        }

        /// <summary>The direction at the centre of cell (i, j) of a w x h grid (Manifest.Cell's inverse).</summary>
        internal static Vector3D CellCentre(int i, int j, int w, int h)
        {
            double lat = (0.5 - (j + 0.5) / h) * Math.PI, lon = (i + 0.5) / w * 2 * Math.PI - Math.PI;
            double c = Math.Cos(lat);
            return new Vector3D(c * Math.Sin(lon), Math.Sin(lat), -c * Math.Cos(lon));
        }

        // ------------------------------------------------------------------ patches
        internal struct LakeBox
        {
            internal int Lake;                     // index into Manifest.Lakes
            internal double Lon0, Lat0, Lon1, Lat1;  // radians, Lon may run past +-pi across the seam
            internal int Cells;
        }

        /// <summary>The box of every lake (with at least one cell) that passes 'want', over its cells and one cell round them.</summary>
        internal static List<LakeBox> LakeBoxes(Manifest m, Func<int, bool> want)
        {
            var list = new List<LakeBox>();
            if (m.LakeIds == null || m.Lakes == null) return list;
            int w = m.LakeW, h = m.LakeH, n = m.Lakes.Length;
            var j0 = new int[n]; var j1 = new int[n]; var cells = new int[n];
            var cols = new List<int>[n];
            for (int k = 0; k < n; k++) { j0[k] = int.MaxValue; j1[k] = -1; }
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    int id = m.LakeIds[j * w + i];
                    if (id <= 0 || id > n) continue;
                    int k = id - 1;
                    if (j < j0[k]) j0[k] = j; if (j > j1[k]) j1[k] = j;
                    if (cols[k] == null) cols[k] = new List<int>();
                    cols[k].Add(i);
                    cells[k]++;
                }
            for (int k = 0; k < n; k++)
            {
                if (cells[k] == 0 || !want(k)) continue;
                // the narrowest run of columns that holds them all, on the circle (a lake across the seam unwraps)
                var c = cols[k]; c.Sort();
                var u = new List<int>(); foreach (var x in c) if (u.Count == 0 || u[u.Count - 1] != x) u.Add(x);
                int bestGap = -1, at = 0;
                for (int q = 0; q < u.Count; q++)
                {
                    int next = q + 1 < u.Count ? u[q + 1] : u[0] + w;
                    int gap = next - u[q];
                    if (gap > bestGap) { bestGap = gap; at = q; }
                }
                int first = u[(at + 1) % u.Count], last = u[at];
                if (last < first) last += w;                 // across the seam
                int i0 = first - 1, i1 = last + 1;           // one cell round it (LakeNear's neighbours)
                int ja = Math.Max(0, j0[k] - 1), jb = Math.Min(h - 1, j1[k] + 1);
                list.Add(new LakeBox
                {
                    Lake = k, Cells = cells[k],
                    Lon0 = (double)i0 / w * 2 * Math.PI - Math.PI, Lon1 = (double)(i1 + 1) / w * 2 * Math.PI - Math.PI,
                    Lat0 = (0.5 - (double)(jb + 1) / h) * Math.PI, Lat1 = (0.5 - (double)ja / h) * Math.PI,
                });
            }
            return list;
        }

        /// <summary>The direction at (u, v) in [0, 1] of a box: what the vertex shader computes.</summary>
        internal static Vector3D BoxDir(LakeBox b, double u, double v)
        {
            double lon = b.Lon0 + (b.Lon1 - b.Lon0) * u, lat = b.Lat0 + (b.Lat1 - b.Lat0) * v, c = Math.Cos(lat);
            return new Vector3D(c * Math.Sin(lon), Math.Sin(lat), -c * Math.Cos(lon));
        }

        // ------------------------------------------------------------------ waves
        internal const int Floats = 4 * 3 * GpuShader.MaxWaves * GpuShader.WaveSets;

        /// <summary>
        /// The shader's wave lists for a body at the camera's plane point (camX, camY) m at time t: its waves at 'scale', then
        /// the ones it is fading out of at 1 - scale (WaterLake.Surface's blend). Writes A (Kx, Ky, amp, phase), B (K, lambda,
        /// swell, seed bits), C (along, across, 1/along, 1/across) for each wave into the three arrays; returns the count.
        /// </summary>
        internal static int Waves(WaveSet ws, double scale, WaveSet old, double oldScale, double camX, double camY, double t,
                                  float[] A, float[] B, float[] C)
        {
            int n = 0;
            n = Put(ws, scale, camX, camY, t, A, B, C, n);
            if (old != null && oldScale > 0) n = Put(old, oldScale, camX, camY, t, A, B, C, n);
            return n;
        }

        static int Put(WaveSet ws, double scale, double camX, double camY, double t, float[] A, float[] B, float[] C, int n)
        {
            if (ws == null || scale <= 0) return n;
            const double Tau = 2 * Math.PI;
            for (int i = 0; i < ws.N && n < GpuShader.MaxWaves * GpuShader.WaveSets; i++, n++)
            {
                double a = ws.Amp[i] * scale;
                double ph = ws.Kx[i] * camX + ws.Ky[i] * camY - ws.Omega[i] * t + ws.Phase[i];
                ph %= Tau; if (ph < 0) ph += Tau;
                A[4 * n] = (float)ws.Kx[i]; A[4 * n + 1] = (float)ws.Ky[i]; A[4 * n + 2] = (float)a; A[4 * n + 3] = (float)ph;
                bool swell = i >= WaveSpectrum.WindBins;
                B[4 * n] = (float)ws.K[i]; B[4 * n + 1] = (float)ws.Omega[i]; B[4 * n + 2] = swell ? 1f : 0f;   // 2026-10-23 B.y omega (was Lambda: the shader takes 2 pi / k)
                B[4 * n + 3] = BitConverter.ToSingle(BitConverter.GetBytes(ws.RandomSeed ^ (i * 1789)), 0);   // asint() in the shader
                if (swell)
                {
                    double invK = 1.0 / ws.K[i], fx = ws.Kx[i] * invK, fy = ws.Ky[i] * invK;
                    double invAlong = 1.0 / (i == WaveSpectrum.WindBins ? 43.0 : 31.0), invAcross = 1.0 / (i == WaveSpectrum.WindBins ? 8.0 : 7.0);
                    C[4 * n] = (float)((fx * camX + fy * camY - ws.Omega[i] * invK * 0.5 * t) * invAlong);
                    C[4 * n + 1] = (float)((-fy * camX + fx * camY) * invAcross);
                    C[4 * n + 2] = (float)invAlong; C[4 * n + 3] = (float)invAcross;
                }
                else
                {
                    // 2026-10-23 a wind band: its trochoidal motion (WaveSet.Choppy, HW_WindWaves)
                    C[4 * n] = (float)ws.Choppy; C[4 * n + 1] = C[4 * n + 2] = C[4 * n + 3] = 0;
                }
            }
            return n;
        }

        // ------------------------------------------------------------------ codes
        /// <summary>The material's AlphaSaturation for a liquid (Look.Material / MethaneMaterial / BloomMaterial, number for number).</summary>
        internal static float LiquidCode(byte kind, float moonCode)
        {
            if (kind == Liquids.MethaneKind) return -(moonCode + 1f);
            if (kind == Liquids.BloomKind) return moonCode + Look.BloomFlag;
            return moonCode;
        }

        /// <summary>The billboard data a body sends with no lake of its own built (far): a still lake's codes at the default wind.</summary>
        internal static void FarCodes(Vector3D up, double u10, byte kind, float moonCode, out Vector4 bd0, out Vector4 bd1, out float phase, int rainLvl = 0)
        {
            Vector3 u = (Vector3)up, t1, t2; Look.Frame(u, out t1, out t2);
            bd0 = new Vector4(Look.VarCode(Look.VarSamples(u10)), Look.NoCrest, Look.MaskCode, 0f);
            float pc = Look.PhaseCode(u);
            int rain = (kind == Liquids.WaterKind || kind == Liquids.BloomKind) ? rainLvl : 0;
            bd1 = new Vector4(-1f, Look.WithRain(0f, rain), LiquidCode(kind, moonCode), Look.WindCode(t1, Look.PhaseUp(pc)));
            phase = pc;
        }

        // ------------------------------------------------------------------ the constant buffer (GpuShader.Gpu: cbuffer HW_Gpu)
        /// <summary>float4 vectors of HW_Gpu before the Wave 4D tail: HW_W4CSNear is vector 124 (MaxWaves 14, WaveSets 2, Mouths 8). Wave15Check pins it against the C# image and Wave15Warp against the compiled cbuffer.</summary>
        internal const int HeadVectors = 10 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets + 1 + 3 + 1 + 4 + 1 + 1 + 1 + 1 + 1 + 2 * GpuMouths.Max;
        internal const int HeadFloats = 4 * HeadVectors;
        internal const int E1At = 4 * 3;   // HW_E1 and HW_E2 occupy the next two vectors.
        /// <summary>HW_Fft[3] (vectors 99..101) and HW_FftT (vector 102) as float offsets: the billboard pass's shafts read the Fourier sea from the same buffer.</summary>
        internal const int FftAt = 4 * 99, FftTAt = 4 * 102;
        /// <summary>The fine shore atlas (SheetLake.FineBlock / FineAtlas; GpuShader HW_FINE_ROW): blocks a row, the largest block side, the most blocks.</summary>
        internal const int FineRow = 64, MaxFineSub = 16, MaxFineBlocks = 16384;
        internal const int CbFloats = HeadFloats + 4 * GpuWave4.Float4Count;   // Wave 4D +11 float4 in b12 (t100/t101/t102 + NightSky + PhaseAnchor)   // 2026-11-09 + HW_MouthN, HW_Mouth, HW_MouthAx   // 2026-10-31 + HW_Optic   // 2026-10-26 + HW_RegOwn   // 2026-10-25 + HW_FftShore   // 2026-10-23 + HW_Pass (before the atmosphere)
          // 2026-10-23 + the Fourier sea (HW_Fft[3], HW_FftT)   // ... the region, then HW_Storm   // ... WaveN, then Hydro's region (RegUp, RegE1, RegE2)

        internal static FftSea.Pair FftDraw;
        internal static float FftDrawFrac;
        internal static bool FftDrawHold;
        static float _liveFrac;
        static long _liveA, _liveB;
        static double _presentT = double.NaN, _presentMono;
        static FftSea.Pair _showPair;
        static object _showOwner;
        internal static double TestMono;

        internal static double PresentT { get { return System.Threading.Volatile.Read(ref _presentT); } }
        internal static FftSea.Pair ShownPair { get { return _showPair; } }

        internal static void ResetLiveFrac()
        {
            _liveFrac = 0; _liveA = 0; _liveB = 0; System.Threading.Volatile.Write(ref _presentT, double.NaN); _presentMono = 0; TestMono = 0; _showPair = null; _showOwner = null;
            FftSeaDrive.ClearDisplay();
        }

        static double MonoNow()
        {
            return TestMono > 0 ? TestMono : (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        }

        static long PairStampA(FftSea.Pair p) { return p.StampA != 0 ? p.StampA : (p.Prev != null ? p.Prev.Stamp : 0); }
        static long PairStampB(FftSea.Pair p) { return p.StampB != 0 ? p.StampB : (p.Cur != null ? p.Cur.Stamp : 0); }

        internal static void TickPresent(double simTime)
        {
            double mono = MonoNow();
            double cur = System.Threading.Volatile.Read(ref _presentT);
            if (double.IsNaN(cur) || Math.Abs(simTime - cur) > 5.0)
            {
                System.Threading.Volatile.Write(ref _presentT, simTime);
                _presentMono = mono;
            }
            else
            {
                double dt = mono - _presentMono;
                if (dt < 0) dt = 0;
                // v0.2.25: monotonic phase-locked loop keeps _presentT smoothly tracking simTime across
                // simSpeed < 1.0 and Esc-menu pauses without backward snaps or 5-second drift-snap deadlocks.
                double err = simTime - cur;
                double rate = 1.0;
                if (err > 0.15) rate = Math.Min(1.25, 1.0 + (err - 0.15) * 0.25);
                else if (err < -0.03) rate = Math.Max(0.0, 1.0 + (err + 0.03) * 3.0);
                System.Threading.Volatile.Write(ref _presentT, cur + dt * rate);
                _presentMono = mono;
            }
        }

        internal static bool CommitDrawPair(FftSea.Pair p, long stampA = 0, long stampB = 0)
        {
            if (p == null || p.Cur == null)
            {
                _showPair = null; _showOwner = null; _liveA = 0; _liveB = 0;
                FftSeaDrive.ClearDisplay();
                return false;
            }
            long a = stampA != 0 ? stampA : PairStampA(p);
            long b = stampB != 0 ? stampB : PairStampB(p);
            if (!FftSeaDrive.TryHoldDisplay(p.Prev, p.Cur, a, b))
                return false; // Preserve existing valid display lease on acquisition failure.
            _showPair = p;
            _showOwner = PairOwner(p);
            _liveA = a;
            _liveB = b;
            return true;
        }

        static object PairOwner(FftSea.Pair p)
        {
            if (p == null) return null;
            if (p.Cur != null && p.Cur.Owner != null) return p.Cur.Owner;
            return p.Prev != null ? p.Prev.Owner : null;
        }

        /// <summary>Keep the leased displayed pair until _presentT reaches the new Prev.Time. Validates and leases incoming while pinned so the worker cannot recycle a slot across the handoff.</summary>
        internal static FftSea.Pair SelectDrawPair(FftSea.Pair incoming, long stampA = 0, long stampB = 0)
        {
            if (incoming == null || incoming.Cur == null) return _showPair;
            long a = stampA != 0 ? stampA : PairStampA(incoming);
            long b = stampB != 0 ? stampB : PairStampB(incoming);
            if (_showPair == null || _showPair.Cur == null || (_liveA == a && _liveB == b))
            {
                CommitDrawPair(incoming, a, b);
                return _showPair;
            }
            // Pin incoming under PublishGate; read owner/time AND acquire its display lease BEFORE unpinning.
            if (!FftSeaDrive.TryPinRender(incoming.Prev, incoming.Cur, a, b))
                return _showPair;
            try
            {
                object newOwn = PairOwner(incoming);
                double t0 = incoming.Prev != null ? incoming.Prev.Time : incoming.Cur.Time;
                double cur = System.Threading.Volatile.Read(ref _presentT);
                bool behindStall = !double.IsNaN(cur) && t0 - cur > 0.5;
                if ((_showOwner != null && newOwn != null && !ReferenceEquals(_showOwner, newOwn))
                    || double.IsNaN(cur) || cur >= t0 || behindStall)
                {
                    if (behindStall) { System.Threading.Volatile.Write(ref _presentT, t0); _presentMono = MonoNow(); }
                    CommitDrawPair(incoming, a, b);
                }
            }
            finally { FftSeaDrive.UnpinRender(); }
            return _showPair;
        }

        internal static float FracFor(FftSea.Pair p)
        {
            if (p == null || p.Cur == null) return 1f;
            double t0 = p.Prev != null ? p.Prev.Time : p.Cur.Time;
            double t1 = p.Cur.Time;
            double span = t1 > t0 ? t1 - t0 : (FftSeaDrive.TargetMs / 1000.0);
            if (span < 1e-4) span = 1e-4;
            double f = (System.Threading.Volatile.Read(ref _presentT) - t0) / span;
            if (f < 0) f = 0;
            if (f > 2) f = 2;
            _liveFrac = (float)f;
            return _liveFrac;
        }

        /// <summary>Monotonic presentation time between Prev and Cur. Pair rollover keeps the old pair until _presentT reaches the new Prev.Time.</summary>
        internal static float LiveFftFrac(FftSea.Pair p, double simTime)
        {
            TickPresent(simTime);
            return FracFor(SelectDrawPair(p));
        }

        /// <summary>One draw's constants: a body (mode 0, its screen grid) or a group of far lake patches (mode 1, b null).</summary>
        internal static void FillCb(float[] Cb, GpuFrame f, GpuBody b, Vector3D rel, int mode, int cols, int rows, int first)
        {
            FillCb(Cb, f, b, rel, mode, cols, rows, first, null, 0f, false, false);
        }

        internal static void FillCb(float[] Cb, GpuFrame f, GpuBody b, Vector3D rel, int mode, int cols, int rows, int first, FftSea.Pair selectedPair, float selectedFrac, bool fftEnabled)
        {
            FillCb(Cb, f, b, rel, mode, cols, rows, first, selectedPair, selectedFrac, fftEnabled, false);
        }

        internal static void FillCb(float[] Cb, GpuFrame f, GpuBody b, Vector3D rel, int mode, int cols, int rows, int first, FftSea.Pair selectedPair, float selectedFrac, bool fftEnabled, bool fftHold)
        {
            Array.Clear(Cb, 0, HeadFloats);   // the Wave 4D tail (GpuWave4.Bind*) is packed before the draws and must survive into the upload
            double presentTime = !double.IsNaN(_presentT) && Math.Abs(_presentT - f.Time) <= 0.5 ? _presentT : f.Time;
            double dtPresent = Math.Max(-0.25, Math.Min(0.25, presentTime - f.Time));
            double wt = presentTime % 4096.0;
            if (wt < 0.0) wt += 4096.0;
            float wrappedTime = (float)wt;
            Put(Cb, 0, (float)rel.X, (float)rel.Y, (float)rel.Z, b != null ? (float)b.Level : 0f);
            Put(Cb, 4, mode, cols, rows, first);
            var m = f.Man;
            Put(Cb, 24, m != null ? m.MaskW : 0, m != null ? m.MaskH : 0, m != null ? m.LakeW : 0, m != null ? m.LakeH : 0);
            if (b != null)
            {
                if (b.Tile != null)
                {
                    Put(Cb, 8, b.Up.X, b.Up.Y, b.Up.Z, b.R0);
                    Put(Cb, E1At, b.E1.X, b.E1.Y, b.E1.Z, b.Cell);
                    Put(Cb, E1At + 4, b.E2.X, b.E2.Y, b.E2.Z, b.N);
                }
                Put(Cb, 20, b.CamX, b.CamY, b.FarDepth, b.Waves && b.Tile != null ? 1 : 0);
                Put(Cb, 28, b.Bd0.X, b.Bd0.Y, b.Bd0.Z, b.Bd0.W);
                Put(Cb, 32, b.Bd1.X, b.Bd1.Y, b.Bd1.Z, b.Bd1.W);
                Put(Cb, 36, b.Phase, f.CellAngle, b.Id, wrappedTime);
                int n = Math.Min(b.WaveCount, GpuShader.MaxWaves * GpuShader.WaveSets), W3 = GpuShader.MaxWaves * GpuShader.WaveSets * 4;
                Array.Copy(b.A, 0, Cb, 40, 4 * n);
                if (Math.Abs(dtPresent) > 1e-6)
                    for (int i = 0; i < n; i++)
                    {
                        double ph = b.A[4 * i + 3] - (double)b.B[4 * i + 1] * dtPresent;
                        ph %= 2.0 * Math.PI;
                        if (ph < 0.0) ph += 2.0 * Math.PI;
                        Cb[40 + 4 * i + 3] = (float)ph;
                    }
                Array.Copy(b.B, 0, Cb, 40 + W3, 4 * n);
                Array.Copy(b.C, 0, Cb, 40 + 2 * W3, 4 * n);
                Cb[40 + 3 * W3] = n;
            }
            if (mode == 5 && f.WakeLake != null && f.WakeLake.Sheet != null && f.WakeLake.Sheet.Grid != null)
            {
                var grid = f.WakeLake.Sheet.Grid;
                Put(Cb, 8, (float)grid.Up.X, (float)grid.Up.Y, (float)grid.Up.Z, (float)grid.R0);
                Put(Cb, E1At, (float)grid.E1.X, (float)grid.E1.Y, (float)grid.E1.Z, (float)grid.Cell);
                Put(Cb, E1At + 4, (float)grid.E2.X, (float)grid.E2.Y, (float)grid.E2.Z, grid.N);
                var camera = f.WakeLake.Plane(f.Eye);
                Put(Cb, 20, (float)camera.X, (float)camera.Y, 0f, 1f);
            }
            if (b == null) Put(Cb, 36, 0, f.CellAngle, 0, wrappedTime);
            int ro = 40 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets * 4 + 4;
            var R = f.Region;
            if (R != null)
            {
                Put(Cb, ro, (float)R.Up.X, (float)R.Up.Y, (float)R.Up.Z, (float)R.R0);
                Put(Cb, ro + 4, (float)R.E1.X, (float)R.E1.Y, (float)R.E1.Z, (float)R.Side);
                Put(Cb, ro + 8, (float)R.E2.X, (float)R.E2.Y, (float)R.E2.Z, f.SeaAside ? 1f : 0f);
            }
            if (b != null) Put(Cb, ro + 12, b.Storm.X, b.Storm.Y, b.Storm.Z, b.Storm.W);
            // 2026-10-23 the Fourier sea: per cascade the camera's plane point modulo its length (in double here: exact), its length, its
            // shortest wave; then on, the time's place between the pair's two fields, the frame's time past the newer one's, cascade 0's cell
            var fftPair = fftEnabled ? selectedPair : null;
            if (b != null && fftPair != null && fftPair.Cur != null)
            {
                var F = fftPair.Cur;
                for (int c = 0; c < FftField.Cascades; c++)
                {
                    double Lc = F.L[c];
                    double mx = b.FftCamX - Math.Floor(b.FftCamX / Lc) * Lc, my = b.FftCamY - Math.Floor(b.FftCamY / Lc) * Lc;
                    Put(Cb, ro + 16 + 4 * c, (float)mx, (float)my, F.L[c], F.LambdaMin[c]);
                }
                float past = fftHold ? 0f : (float)(f.Time - F.Time);
                Put(Cb, ro + 28, 1, selectedFrac, past, F.L[0] / FftField.N);
                Put(Cb, ro + 36, 4 * F.Rms, F.PeakLambda > 0 ? (float)(2 * Math.PI / F.PeakLambda) : 0, (float)FftSea.ShoreGamma, F.PeakLambda > 0 ? 1 : 0);
            }
            else
            {
                Put(Cb, ro + 28, 0, 0, 0, 0);
                Put(Cb, ro + 36, 0, 0, 0, 0);
            }
            // 2026-10-26 stage B part 2: Hydro's blocks by depth in its region (t49): a block's side (m), blocks a side, on
            if (R != null && f.Own != null) Put(Cb, ro + 40, (float)f.Own.BlockM, f.Own.NB, 1, 0);
            if (mode == 5)
                Cb[ro + 43] = 1f + GpuWave4.SwashPhase01(f.Time, GpuWave4.ShoreWaveOmega) * (float)(2 * Math.PI);
            else if (b != null && b.Lake != null && b.Lake.Liquid == Liquids.WaterKind)
                Cb[ro + 43] = 1f + GpuWave4.SwashPhase01(f.Time, GpuWave4.ShoreWaveOmega) * (float)(2 * Math.PI);
            // 2026-10-31 the water's type (WaterOptics): the river segments are river water; a body its own, set by GpuWater
            // v0.2.23: when the camera is off-body (b.EyeDepth <= -1e5) but physically above b.Level, pack -1000 m so HW_EyeUnder
            // stays strictly topside even on grazing horizon rings extended by DiscMinHeight (and abs(-1000) >> 0.45 keeps meniscus off).
            float packedEyeDepth = b != null
                ? (b.EyeDepth <= -1e5f && rel.LengthSquared() > b.Level * b.Level ? -1000f : b.EyeDepth)
                : f.EyeDepth;
            Put(Cb, ro + 44, mode == 2 ? 1f + WaterOptics.ShaderCode(WaterType.River, false) : mode == 5 ? 1f + WaterOptics.ShaderCode(WaterType.CoolOpen, true) : b != null ? 1f + b.Optic : 0f, packedEyeDepth, f.CloudCov, f.AtmoStrength);
            // 2026-11-09 the river mouths near the eye (GpuMouths): count, then the mouths, then their headings
            int mn = f.Mouths != null ? Math.Min(f.Mouths.Length, GpuMouths.Max) : 0;
            // 0.1.3 the spare lanes of HW_MouthN (no cbuffer size change): z 1 = the global coast field (t110) is ready for this body, w = the fine shore atlas's samples a cell side (0: none)
            Put(Cb, ro + 48, mn, b != null && b.FftScale > 0f ? b.FftScale : 1f, b != null && b.CoastOn ? 1f : 0f, b != null ? b.FineSub : 0f);
            for (int i = 0; i < mn; i++) { var q = f.Mouths[i]; Put(Cb, ro + 52 + 4 * i, q.X, q.Y, q.Z, q.W); var a = f.MouthAx[i]; Put(Cb, ro + 52 + 4 * GpuMouths.Max + 4 * i, a.X, a.Y, a.Z, a.W); }
            // 2026-10-23 HW_Pass: drawn before the atmosphere (GpuWater.BeforeAtmosphere), writing the depth the atmosphere reads
            Put(Cb, ro + 32, PrePass ? 1 : 0, PrePass ? PreNear : 0, mode == 3 && b != null ? b.DiscS0 : 0, mode == 3 && b != null ? (b.DiscAll > 0 ? b.DiscAll : DiscSectors) : 0);
        }

        /// <summary>2026-10-23: set by GpuWater while it draws before the atmosphere; the range (m) it writes short of near the
        /// camera: the game's ATMOSPHERE_DISTANCE_MIN (AtmosphereCommon.hlsli, 1000 m) less a metre.</summary>
        internal static bool PrePass;
        internal const float PreNear = 999f;

        // ---- 2026-10-23 THE GRAVITY GRID (GpuShader mode 3): rings round the camera's foot -- the axis of gravity through the eye --
        // from DiscR0 out to the body's horizon, DiscSectors at fixed angles round it (the shader's HW_Frame(foot)). Owner: "we need
        // to tie the water to gravity instead of the camera view to avoid this stepping" (the screen grid's horizon stepped).
        /// <summary>2026-10-23: vertices of a grid of cols x rows cells drawn as one triangle strip (GpuShader HW_StripIJ).</summary>
        internal static int StripVertices(int cols, int rows) { return rows * (2 * (cols + 1) + 2); }

        internal const int DiscSectors = 256;                 // the horizon's polygon: a sagitta of R (pi/256)^2/2 -- 3.5 m at 47 km
        internal const float DiscOver = 1.3f;                 // GpuShader HW_DISC_OVER: the shader's outer ring is HW_Draw.w x this
        internal const double DiscR0 = 0.3;                   // GpuShader HW_DISC_R0
        // 2026-12-26 THE SEA'S OWN MESH. At 1.049 and 256 a cell was 2.5 m at 50 m and 5 m at 100: the chop had no shape there, only a painted
        // slope, and the horizon was a 256-gon. For the Fourier sea under a low eye (the bodies' other discs stay as they were).
        internal const int FineSectors = 512;
        internal const double FineEyeHeight = 400.0;
        const double FineG0 = 0.0129, FineG1 = 0.040, FineJ0 = 379, FineJr = 40;
        /// <summary>GpuShader HW_FineRing: ring j's radius (m).</summary>
        internal static double FineRing(double j)
        {
            double a = Math.Min(j, FineJ0), b = Math.Max(0, Math.Min(FineJr, j - FineJ0)), c = Math.Max(0, j - FineJ0 - FineJr);
            return DiscR0 * Math.Exp(FineG0 * a + FineG0 * b + (FineG1 - FineG0) * b * b / (2 * FineJr) + FineG1 * c);
        }
        /// <summary>The rings that reach radius r x the shader's HW_DISC_OVER.</summary>
        internal static int FineRings(double r) { int n = 16; while (n < 1000 && FineRing(n - 1) < r * DiscOver) n++; return n + 1; }
        internal const double DiscGrowth = 1.049;             // ring to ring: twice the arc between sectors (2 pi / 256), CHOSEN
        internal const double WakeDiscGrowth = 1.025;        // match the existing sector spacing near a ship wake
        internal const double DiscUnder = 4000;               // under the level: the surface seen from below out to this (m), CHOSEN
        internal const double DiscMinHeight = 16.0;           // waterline height floor (m): keeps ~1.4-1.5 km reach at D -> level+ so grazing/3P cameras never collapse rOut to 0/NaN

        /// <summary>The disc for a body at level (m from the centre) whose centre is rel from the eye: the outer ring's arc from the
        /// foot (m, the horizon's), the rings, and the window of sectors the view needs (first, how many; all of them when the
        /// nadir is in view or the window would be most of the circle). Pure: test/GpuCheck and the render kit use it as is.</summary>
        internal static void Disc(Vector3D rel, double level, MatrixD view, double tanY, double aspect, out float rOut, out int rings, out int s0, out int drawn) { int all; Disc(rel, level, view, tanY, aspect, false, out rOut, out rings, out s0, out drawn, out all); }

        /// <summary>fine: the sea's denser mesh, taken while the eye is within FineEyeHeight of the surface. all: the sectors of the whole circle.</summary>
        internal static void Disc(Vector3D rel, double level, MatrixD view, double tanY, double aspect, bool fine, out float rOut, out int rings, out int s0, out int drawn, out int all)
        {
            double D = rel.Length();
            double safeLevel = Math.Max(level, 1.0);
            double th = D > level
                ? Math.Acos(Math.Min(1.0, level / Math.Max(D, level + DiscMinHeight)))
                : Math.Min(Math.PI * 0.99, DiscUnder / safeLevel);
            rOut = (float)Math.Max(2.0 * DiscR0, level * th);
            fine = fine && Math.Abs(D - level) < FineEyeHeight;
            all = fine ? FineSectors : DiscSectors;
            rings = fine ? FineRings(rOut) : DiscRingCount(rOut);
            var foot = D > 1e-9 ? -rel / D : Vector3D.Up;                                 // up at the eye: gravity's axis
            Vector3D a = Math.Abs(foot.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);   // GpuShader HW_Frame
            var t1 = Vector3D.Normalize(Vector3D.Cross(foot, a)); var t2 = Vector3D.Cross(foot, t1);
            Vector3D fwd = view.Forward, up = view.Up, right = view.Right;
            double tanX = tanY * aspect;
            // the nadir in view: every sector
            var nad = -foot; double zf = Vector3D.Dot(nad, fwd);
            if (zf > 0 && Math.Abs(Vector3D.Dot(nad, right)) / zf <= tanX * 1.15 && Math.Abs(Vector3D.Dot(nad, up)) / zf <= tanY * 1.15) { s0 = 0; drawn = all; return; }
            // else the azimuths of the frustum's edges, round the forward one
            double phiF = Math.Atan2(Vector3D.Dot(fwd, t2), Vector3D.Dot(fwd, t1));
            if (Math.Abs(Vector3D.Dot(fwd, foot)) > 0.999) { s0 = 0; drawn = all; return; }
            double lo = 0, hi = 0; const int E = 16;
            for (int e = 0; e < 4 * E; e++)
            {
                double u = (e % E) / (double)E * 2 - 1; int side = e / E;
                double x = side == 0 ? u : side == 1 ? 1 : side == 2 ? -u : -1, y = side == 0 ? -1 : side == 1 ? u : side == 2 ? 1 : -u;
                var d = fwd + right * (x * tanX * 1.15) + up * (y * tanY * 1.15);
                double px = Vector3D.Dot(d, t1), py = Vector3D.Dot(d, t2);
                if (px * px + py * py < 1e-12) { s0 = 0; drawn = all; return; }
                double dphi = Math.Atan2(py, px) - phiF;
                while (dphi > Math.PI) dphi -= 2 * Math.PI; while (dphi < -Math.PI) dphi += 2 * Math.PI;
                lo = Math.Min(lo, dphi); hi = Math.Max(hi, dphi);
            }
            double margin = 12 * Math.PI / 180;                                          // CHOSEN: waves' sideways reach, a frame's turn
            lo -= margin; hi += margin;
            if (hi - lo > 1.6 * Math.PI) { s0 = 0; drawn = all; return; }
            double step = 2 * Math.PI / all;
            int first = (int)Math.Floor((phiF + lo) / step), last = (int)Math.Ceiling((phiF + hi) / step);
            drawn = Math.Min(all, last - first + 1);
            s0 = ((first % all) + all) % all;
        }

        internal static int DiscRingCount(float radius, bool wake = false)
        {
            double growth = wake ? WakeDiscGrowth : DiscGrowth;
            int rings = (int)Math.Ceiling(Math.Log(Math.Max(radius, 2 * DiscR0) / DiscR0) / Math.Log(growth)) + 1;
            return Math.Max(16, Math.Min(400, rings));
        }


        /// <summary>v0.2.4: test whether a lake's bounding sphere (tile centre + radius) is inside a generous 1.25x frustum.
        /// Pure, game-free. relTileCentre = lake centre relative to eye; tileRadius = bounding sphere radius;
        /// view = camera WorldMatrix (Forward/Right/Up rows, matching GpuData.Disc); tanY = tan(fovY/2); aspect = width/height.</summary>
        internal static bool LakeInFrustum(Vector3D relTileCentre, double tileRadius, MatrixD view, double tanY, double aspect)
        {
            double tx = tanY * aspect * 1.25;
            double ty = tanY * 1.25;
            double z = Vector3D.Dot(relTileCentre, view.Forward);
            if (z + tileRadius < 0.0) return false;
            if (Math.Abs(Vector3D.Dot(relTileCentre, view.Right)) - tx * z > tileRadius * Math.Sqrt(1.0 + tx * tx)) return false;
            if (Math.Abs(Vector3D.Dot(relTileCentre, view.Up)) - ty * z > tileRadius * Math.Sqrt(1.0 + ty * ty)) return false;
            return true;
        }
        static void Put(float[] Cb, int o, float x, float y, float z, float w) { Cb[o] = x; Cb[o + 1] = y; Cb[o + 2] = z; Cb[o + 3] = w; }

    }
}
