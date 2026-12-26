// An approximate distance-to-real-shore phase field for the dominant wave trains.
// Cell-boundary edges of an ocean tile are not shore: only wet/dry neighbours seed it.
using System;

namespace HopelessWater
{
    internal sealed class ShoreWaveField
    {
        readonly int n;
        readonly double cell;
        readonly float[] distance;
        readonly float[] smoothDist;
        readonly float[] dirX;
        readonly float[] dirY;
        readonly float[] arrive;
        internal bool HasShore { get; private set; }
        internal int N { get { return n; } }
        internal double Cell { get { return cell; } }

        internal ShoreWaveField(SheetLake lake)
        {
            n = lake.Grid.N; cell = lake.Grid.Cell;
            distance = new float[n * n];
            smoothDist = new float[n * n];
            dirX = new float[n * n];
            dirY = new float[n * n];
            var wet = lake.Wet;
            for (int i = 0; i < distance.Length; i++) distance[i] = float.PositiveInfinity;
            if (wet == null || wet.Length != distance.Length) return;
            for (int y = 1; y < n - 1; y++) for (int x = 1; x < n - 1; x++)
            {
                int i = x + n * y;
                if (!wet[i]) continue;
                if (wet[i - 1] && wet[i + 1] && wet[i - n] && wet[i + n]) continue;
                distance[i] = 0; HasShore = true;
            }
            if (!HasShore) return;
            // Eight-neighbour chamfer distance, two linear passes. This is built once
            // per lake, not per frame or per surface vertex.
            const float diagonal = 1.41421356f;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int i = x + n * y;
                if (!wet[i]) continue;
                if (x > 0) Take(i, i - 1, 1);
                if (y > 0) { Take(i, i - n, 1); if (x > 0) Take(i, i - n - 1, diagonal); if (x + 1 < n) Take(i, i - n + 1, diagonal); }
            }
            for (int y = n - 1; y >= 0; y--) for (int x = n - 1; x >= 0; x--)
            {
                int i = x + n * y;
                if (!wet[i]) continue;
                if (x + 1 < n) Take(i, i + 1, 1);
                if (y + 1 < n) { Take(i, i + n, 1); if (x > 0) Take(i, i + n - 1, diagonal); if (x + 1 < n) Take(i, i + n + 1, diagonal); }
            }
            for (int i = 0; i < distance.Length; i++) if (!float.IsInfinity(distance[i])) distance[i] *= (float)cell;
            // The cubic interpolant needs two dry samples at a bank. Keep dry
            // terrain at one negative cell so a wet crest never reads infinity.
            for (int i = 0; i < distance.Length; i++) if (!wet[i]) distance[i] = -(float)cell;

            // Track 1 (EasyWaterscape CoastMaker + Fluid Flux 2.0): 2-pass 3x3 tight-bay smoothing blur
            // built once per tile swap (0 per-frame cost), then extract unit shore-inward normal (-grad smoothDist).
            BuildSmoothedField(wet);
            arrive = BuildArrival(wet, lake.Ground, lake.Level);
        }

        void BuildSmoothedField(bool[] wet)
        {
            int len = n * n;
            var tmp = new float[len];
            Array.Copy(distance, smoothDist, len);
            for (int pass = 0; pass < 2; pass++)
            {
                float[] src = pass == 0 ? smoothDist : tmp;
                float[] dst = pass == 0 ? tmp : smoothDist;
                for (int y = 0; y < n; y++)
                {
                    int ym = y > 0 ? y - 1 : y;
                    int yp = y + 1 < n ? y + 1 : y;
                    int row = y * n, rowM = ym * n, rowP = yp * n;
                    for (int x = 0; x < n; x++)
                    {
                        int i = row + x;
                        float c = src[i];
                        if (float.IsInfinity(c) || float.IsNaN(c)) { dst[i] = c; continue; }
                        int xm = x > 0 ? x - 1 : x;
                        int xp = x + 1 < n ? x + 1 : x;
                        float acc = 0f, wsum = 0f;
                        AccumSmooth(src[rowM + xm], 1f, ref acc, ref wsum);
                        AccumSmooth(src[rowM + x], 2f, ref acc, ref wsum);
                        AccumSmooth(src[rowM + xp], 1f, ref acc, ref wsum);
                        AccumSmooth(src[row + xm], 2f, ref acc, ref wsum);
                        AccumSmooth(c, 4f, ref acc, ref wsum);
                        AccumSmooth(src[row + xp], 2f, ref acc, ref wsum);
                        AccumSmooth(src[rowP + xm], 1f, ref acc, ref wsum);
                        AccumSmooth(src[rowP + x], 2f, ref acc, ref wsum);
                        AccumSmooth(src[rowP + xp], 1f, ref acc, ref wsum);
                        float v = wsum > 0f ? acc / wsum : c;
                        // Preserve wet/dry sign boundary so smoothed bays curve smoothly without shifting shoreline polarity.
                        if (wet[i] && v < 0f) v = 0f;
                        else if (!wet[i] && v > 0f) v = 0f;
                        dst[i] = v;
                    }
                }
            }
            float inv2c = cell > 1e-4 ? (float)(0.5 / cell) : 0.5f;
            for (int y = 0; y < n; y++)
            {
                int ym = y > 0 ? y - 1 : y;
                int yp = y + 1 < n ? y + 1 : y;
                int row = y * n, rowM = ym * n, rowP = yp * n;
                for (int x = 0; x < n; x++)
                {
                    int i = row + x;
                    float c = smoothDist[i];
                    if (float.IsInfinity(c) || float.IsNaN(c)) continue;
                    int xm = x > 0 ? x - 1 : x;
                    int xp = x + 1 < n ? x + 1 : x;
                    float l = smoothDist[row + xm], r = smoothDist[row + xp];
                    float d = smoothDist[rowM + x], u = smoothDist[rowP + x];
                    if (float.IsInfinity(l) || float.IsInfinity(r) || float.IsInfinity(d) || float.IsInfinity(u)) continue;
                    // Gradient of smoothDist points offshore; negate to point SHORE-INWARD (toward land).
                    float gx = -(r - l) * inv2c;
                    float gy = -(u - d) * inv2c;
                    float lenSq = gx * gx + gy * gy;
                    if (lenSq > 1e-6f)
                    {
                        float inv = 1f / (float)Math.Sqrt(lenSq);
                        dirX[i] = gx * inv;
                        dirY[i] = gy * inv;
                    }
                }
            }
        }

        /// <summary>2026-12-26 The shore waves' clock face: the signed distance to the waterline (m, positive at sea), smooth below a cell. The waves
        /// were timed by the depth under each point; on a beach of two in a hundred 30 cm of bed error moved a crest 17 m, and at the edge of a finely
        /// sampled cell the crest stood cut off square beside a hole. Seeds are the waterline's own crossings between the cells' heights, the rest is
        /// |grad D| = 1 by fast sweeping (Zhao 2005): crests are parallel to the shore and evenly spaced whatever the sand does under them.</summary>
        float[] BuildArrival(bool[] wet, float[] ground, float level)
        {
            const float Far = 1e6f;
            int len = n * n; float cs = (float)cell;
            var u = new float[len]; var seed = new bool[len];
            bool heights = ground != null && ground.Length == len;
            for (int i = 0; i < len; i++) u[i] = Far;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int i = x + n * y;
                float a = Rise(wet, ground, heights, level, i), dx = Far, dy = Far;
                if (x > 0 && wet[i - 1] != wet[i]) dx = Math.Min(dx, cs * a / (a + Rise(wet, ground, heights, level, i - 1)));
                if (x + 1 < n && wet[i + 1] != wet[i]) dx = Math.Min(dx, cs * a / (a + Rise(wet, ground, heights, level, i + 1)));
                if (y > 0 && wet[i - n] != wet[i]) dy = Math.Min(dy, cs * a / (a + Rise(wet, ground, heights, level, i - n)));
                if (y + 1 < n && wet[i + n] != wet[i]) dy = Math.Min(dy, cs * a / (a + Rise(wet, ground, heights, level, i + n)));
                if (dx >= Far && dy >= Far) continue;
                seed[i] = true;
                u[i] = dx >= Far ? dy : dy >= Far ? dx : dx * dy / (float)Math.Sqrt(Math.Max(dx * dx + dy * dy, 1e-6f));
            }
            for (int pass = 0; pass < 8; pass++)
            {
                bool rx = (pass & 1) != 0, ry = (pass & 2) != 0;
                for (int yy = 0; yy < n; yy++) for (int xx = 0; xx < n; xx++)
                {
                    int x = rx ? n - 1 - xx : xx, y = ry ? n - 1 - yy : yy, i = x + n * y;
                    if (seed[i]) continue;
                    float a = Math.Min(x > 0 ? u[i - 1] : Far, x + 1 < n ? u[i + 1] : Far);
                    float b = Math.Min(y > 0 ? u[i - n] : Far, y + 1 < n ? u[i + n] : Far);
                    float v = Math.Abs(a - b) >= cs ? Math.Min(a, b) + cs : 0.5f * (a + b + (float)Math.Sqrt(Math.Max(0f, 2f * cs * cs - (a - b) * (a - b))));
                    if (v < u[i]) u[i] = v;
                }
            }
            for (int i = 0; i < len; i++) u[i] = wet[i] ? Math.Min(u[i], 2000f) : -Math.Min(u[i], 2000f);
            var o = new float[len];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)                                                    // a bay's corner is rounded, a straight shore untouched
            {
                int xm = x > 0 ? x - 1 : x, xp = x + 1 < n ? x + 1 : x, r = y * n, rm = y > 0 ? r - n : r, rp = y + 1 < n ? r + n : r;
                o[x + r] = (u[rm + xm] + u[rm + xp] + u[rp + xm] + u[rp + xp] + 2f * (u[rm + x] + u[rp + x] + u[r + xm] + u[r + xp]) + 4f * u[r + x]) / 16f;
            }
            return o;
        }

        static float Rise(bool[] wet, float[] ground, bool heights, float level, int i)
        {
            if (!heights) return 1f;
            float d = wet[i] ? level - ground[i] : ground[i] - level;
            return float.IsNaN(d) ? 0.05f : Math.Max(0.05f, Math.Min(6f, d));
        }

        internal const float ArriveBias = 64f;     // GpuShader HW_ShoreFieldAt: A = distance + this, never under 1 (0: no map)

        static void AccumSmooth(float v, float w, ref float acc, ref float wsum)
        {
            if (float.IsInfinity(v) || float.IsNaN(v)) return;
            acc += v * w;
            wsum += w;
        }

        /// <summary>Zero-alloc bilinear query of the 2-pass smoothed shore distance (m) and unit shore-inward direction
        /// in tile E1/E2 coordinates. Used by cliff-spray probes and unit tests.</summary>
        internal bool SampleSmoothed(double x, double y, out float distM, out float inX, out float inY)
        {
            distM = 0f; inX = 0f; inY = 0f;
            if (!HasShore || n < 2 || cell <= 0) return false;
            double u = x / cell - 0.5, v = y / cell - 0.5;
            int ix = (int)Math.Floor(u), iy = (int)Math.Floor(v);
            if (ix < 0 || iy < 0 || ix >= n - 1 || iy >= n - 1) return false;
            float fx = (float)(u - ix), fy = (float)(v - iy);
            int i00 = ix + n * iy, i10 = i00 + 1, i01 = i00 + n, i11 = i01 + 1;
            float d00 = smoothDist[i00], d10 = smoothDist[i10], d01 = smoothDist[i01], d11 = smoothDist[i11];
            if (float.IsInfinity(d00) || float.IsInfinity(d10) || float.IsInfinity(d01) || float.IsInfinity(d11)) return false;
            float d0 = d00 + (d10 - d00) * fx;
            float d1 = d01 + (d11 - d01) * fx;
            distM = d0 + (d1 - d0) * fy;
            float gx0 = dirX[i00] + (dirX[i10] - dirX[i00]) * fx;
            float gx1 = dirX[i01] + (dirX[i11] - dirX[i01]) * fx;
            float gy0 = dirY[i00] + (dirY[i10] - dirY[i00]) * fx;
            float gy1 = dirY[i01] + (dirY[i11] - dirY[i01]) * fx;
            float gx = gx0 + (gx1 - gx0) * fy;
            float gy = gy0 + (gy1 - gy0) * fy;
            float lenSq = gx * gx + gy * gy;
            if (lenSq > 1e-6f)
            {
                float inv = 1f / (float)Math.Sqrt(lenSq);
                inX = gx * inv; inY = gy * inv;
                return true;
            }
            return false;
        }

        /// <summary>Pack (smoothDistM, shoreInwardX, shoreInwardY, valid) into R16G16B16A16_Float bytes, the last the arrival distance + ArriveBias, once per tile build
        /// for zero-runtime-cost GPU upload on disjoint RevRenderBus slot t113. Pure managed IEEE-754 half encoder (Torch-safe).</summary>
        internal byte[] PackGpuShoreBytes()
        {
            if (!HasShore || n <= 0) return null;
            int len = n * n;
            var halfs = new ushort[len * 4];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int i = x + n * y, o = i * 4;
                float sd = smoothDist[i];
                if (float.IsInfinity(sd) || float.IsNaN(sd)) sd = 4096f;
                halfs[o] = FftSea.ToHalf(sd < -512f ? -512f : (sd > 4096f ? 4096f : sd));
                // toward the land, by the arrival distance: known on both sides of the waterline
                float gx = arrive[i - (x > 0 ? 1 : 0)] - arrive[i + (x + 1 < n ? 1 : 0)], gy = arrive[i - (y > 0 ? n : 0)] - arrive[i + (y + 1 < n ? n : 0)];
                float len2 = gx * gx + gy * gy, inv = len2 > 1e-6f ? 1f / (float)Math.Sqrt(len2) : 0f;
                halfs[o + 1] = FftSea.ToHalf(gx * inv);
                halfs[o + 2] = FftSea.ToHalf(gy * inv);
                halfs[o + 3] = FftSea.ToHalf(Math.Max(1f, Math.Min(2000f, arrive[i] + ArriveBias)));
            }
            var bytes = new byte[halfs.Length * 2];
            Buffer.BlockCopy(halfs, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        /// <summary>Zero-alloc, carry-safe IEEE-754 half-float conversion (delegates to FftSea.ToHalf).</summary>
        internal static ushort FloatToHalf(float value)
        {
            return FftSea.ToHalf(value);
        }

        void Take(int target, int from, float step)
        {
            float d = distance[from] + step;
            if (d < distance[target]) distance[target] = d;
        }

        // x/y are lake-plane metres measured from the grid corner. The gradient
        // points offshore; its negative is the direction in which a crest approaches.
        internal bool Sample(double x, double y, out double d, out double dx, out double dy)
        {
            d = dx = dy = 0;
            if (!HasShore) return false;
            double u = x / cell - .5, v = y / cell - .5;
            int ix = (int)Math.Floor(u), iy = (int)Math.Floor(v);
            if (ix < 0 || iy < 0 || ix >= n - 1 || iy >= n - 1) return false;
            double fx = u - ix, fy = v - iy;
            double r0, r1, r2, r3, x0, x1, x2, x3;
            if (!CubicRow(ix, iy - 1, fx, out r0, out x0)
                || !CubicRow(ix, iy, fx, out r1, out x1)
                || !CubicRow(ix, iy + 1, fx, out r2, out x2)
                || !CubicRow(ix, iy + 2, fx, out r3, out x3)) return false;
            double rowDy;
            Cubic(r0, r1, r2, r3, fy, out d, out rowDy);
            double unused;
            Cubic(x0, x1, x2, x3, fy, out dx, out unused);
            dx /= cell; dy = rowDy / cell;
            return dx * dx + dy * dy > .01;
        }

        bool CubicRow(int ix, int iy, double t, out double value, out double derivative)
        {
            int sy = Math.Max(0, Math.Min(n - 1, iy)) * n;
            double p0 = distance[sy + Math.Max(0, ix - 1)];
            double p1 = distance[sy + ix];
            double p2 = distance[sy + ix + 1];
            double p3 = distance[sy + Math.Min(n - 1, ix + 2)];
            value = derivative = 0;
            if (double.IsInfinity(p0) || double.IsInfinity(p1) || double.IsInfinity(p2) || double.IsInfinity(p3)) return false;
            Cubic(p0, p1, p2, p3, t, out value, out derivative);
            return true;
        }

        // C1 interpolation removes cell-edge jumps in the analytic normals.
        // Bilinear height was continuous, but its slope changed at each 32 m
        // shore-field cell and exposed the water triangles as facets.
        static void Cubic(double p0, double p1, double p2, double p3, double t,
            out double value, out double derivative)
        {
            double a = p2 - p0;
            double b = 2 * p0 - 5 * p1 + 4 * p2 - p3;
            double c = 3 * (p1 - p2) + p3 - p0;
            value = p1 + .5 * t * (a + t * (b + t * c));
            derivative = .5 * (a + 2 * t * b + 3 * t * t * c);
        }
    }
}
