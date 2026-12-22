// 2026-11-07 A BETTER BC7 BLOCK ENCODER for the iceberg ice (owner: "as highly detailed and high quality"). LakeIce.Bc7Block uses mode 6 only:
// one line through the 4 channels of a 4x4 block. A normal map's X and Y vary independently, so one line cannot hold them: the berg normals
// read back at 29-34 dB (MEASURED, texture2ddecoder). This tries, per block, and keeps the smallest error:
//   mode 6 (RGBA 7.7.7.7 + p-bits, 4-bit indices), endpoints refined by least squares on the chosen indices (2 passes);
//   mode 5 with each of the 4 rotations (BC7 spec: the rotation swaps alpha with R, G or B after decoding): the swapped channel gets its own
//   line and its own 2-bit indices (8-bit endpoints), the other three share a line (7-bit endpoints, 2-bit indices).
// Bit layouts from the BC7 format specification (Microsoft, "BC7 Format", Direct3D 11 docs: mode 5 = 6 mode bits, 2 rotation, 6 x 7 colour,
// 2 x 8 alpha, 31 + 31 index bits; mode 6 = 7 mode bits, 8 x 7 endpoints, 2 p-bits, 63 index bits). LakeIce keeps its encoder (its shipped
// files are not changed by this).
using System;

namespace HopelessWater
{
    internal static class Bc7Hq
    {
        static readonly int[] W4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };
        static readonly int[] W2 = { 0, 21, 43, 64 };
        internal static long LastMode5, LastMode6;      // blocks that took each mode (probe)

        internal static void Block(byte[] px, byte[] outBuf, int at)
        {
            var o6 = new byte[16]; long e6 = Mode6(px, o6);
            long best = e6; byte[] bestOut = o6; bool m5 = false;
            for (int rot = 0; rot < 4; rot++)
            {
                var o5 = new byte[16]; long e5 = Mode5(px, rot, o5);
                if (e5 < best) { best = e5; bestOut = o5; m5 = true; }
            }
            if (m5) System.Threading.Interlocked.Increment(ref LastMode5); else System.Threading.Interlocked.Increment(ref LastMode6);
            Array.Copy(bestOut, 0, outBuf, at, 16);
        }

        // ---------------------------------------------------------------- shared
        static void Axis(double[][] v, int nc, out double[] mean, out double[] ax)
        {
            mean = new double[nc]; for (int p = 0; p < 16; p++) for (int c = 0; c < nc; c++) mean[c] += v[p][c] / 16.0;
            var cov = new double[nc, nc];
            for (int p = 0; p < 16; p++) for (int a = 0; a < nc; a++) for (int b = 0; b < nc; b++) cov[a, b] += (v[p][a] - mean[a]) * (v[p][b] - mean[b]);
            ax = new double[nc]; for (int c = 0; c < nc; c++) ax[c] = 1;
            for (int it = 0; it < 10; it++)
            {
                var nx = new double[nc]; for (int a = 0; a < nc; a++) for (int b = 0; b < nc; b++) nx[a] += cov[a, b] * ax[b];
                double l = 0; for (int c = 0; c < nc; c++) l += nx[c] * nx[c]; l = Math.Sqrt(l); if (l < 1e-9) break;
                for (int c = 0; c < nc; c++) ax[c] = nx[c] / l;
            }
        }
        sealed class Bits { ulong lo, hi; int bit; public void Put(ulong v, int nb) { for (int b = 0; b < nb; b++) { ulong one = (v >> b) & 1; if (bit < 64) lo |= one << bit; else hi |= one << (bit - 64); bit++; } } public void Write(byte[] o) { for (int b = 0; b < 8; b++) { o[b] = (byte)(lo >> (8 * b)); o[8 + b] = (byte)(hi >> (8 * b)); } } }

        // ---------------------------------------------------------------- mode 6
        static int Q7p(double v, int p) { int q = (int)Math.Round((Math.Max(0, Math.Min(255, v)) - p) / 2.0); q = Math.Max(0, Math.Min(127, q)); return (q << 1) | p; }
        static long Mode6(byte[] px, byte[] outBuf)
        {
            var v = new double[16][]; for (int p = 0; p < 16; p++) v[p] = new double[] { px[4 * p], px[4 * p + 1], px[4 * p + 2], px[4 * p + 3] };
            double[] mean, ax; Axis(v, 4, out mean, out ax);
            double tmin = 1e9, tmax = -1e9;
            for (int p = 0; p < 16; p++) { double t = 0; for (int c = 0; c < 4; c++) t += (v[p][c] - mean[c]) * ax[c]; tmin = Math.Min(tmin, t); tmax = Math.Max(tmax, t); }
            var lo = new double[4]; var hi = new double[4]; for (int c = 0; c < 4; c++) { lo[c] = mean[c] + ax[c] * tmin; hi[c] = mean[c] + ax[c] * tmax; }
            long best = long.MaxValue; int[] bE0 = new int[4], bE1 = new int[4], bIdx = new int[16]; int bp0 = 0, bp1 = 0;
            for (int pass = 0; pass < 3; pass++)
            {
                for (int p0 = 0; p0 < 2; p0++) for (int p1 = 0; p1 < 2; p1++)
                {
                    var e0 = new int[4]; var e1 = new int[4]; for (int c = 0; c < 4; c++) { e0[c] = Q7p(lo[c], p0); e1[c] = Q7p(hi[c], p1); }
                    var idx = new int[16]; long err = 0;
                    for (int p = 0; p < 16; p++)
                    {
                        long be = long.MaxValue; int bi = 0;
                        for (int k = 0; k < 16; k++) { long e = 0; for (int c = 0; c < 4; c++) { int q = ((64 - W4[k]) * e0[c] + W4[k] * e1[c] + 32) >> 6; int d = q - px[4 * p + c]; e += d * d; } if (e < be) { be = e; bi = k; } }
                        idx[p] = bi; err += be;
                    }
                    if (err < best) { best = err; Array.Copy(e0, bE0, 4); Array.Copy(e1, bE1, 4); Array.Copy(idx, bIdx, 16); bp0 = p0; bp1 = p1; }
                }
                // least squares on the best indices: per channel, x = (1-w) lo + w hi
                double a11 = 0, a12 = 0, a22 = 0; var b1 = new double[4]; var b2 = new double[4];
                for (int p = 0; p < 16; p++) { double w = W4[bIdx[p]] / 64.0; a11 += (1 - w) * (1 - w); a12 += (1 - w) * w; a22 += w * w; for (int c = 0; c < 4; c++) { b1[c] += (1 - w) * v[p][c]; b2[c] += w * v[p][c]; } }
                double det = a11 * a22 - a12 * a12; if (Math.Abs(det) < 1e-9) break;
                for (int c = 0; c < 4; c++) { lo[c] = (a22 * b1[c] - a12 * b2[c]) / det; hi[c] = (a11 * b2[c] - a12 * b1[c]) / det; }
            }
            if (bIdx[0] >= 8) { var t = bE0; bE0 = bE1; bE1 = t; int tp = bp0; bp0 = bp1; bp1 = tp; for (int p = 0; p < 16; p++) bIdx[p] = 15 - bIdx[p]; }
            var bits = new Bits(); bits.Put(1UL << 6, 7);
            for (int c = 0; c < 4; c++) { bits.Put((ulong)(bE0[c] >> 1), 7); bits.Put((ulong)(bE1[c] >> 1), 7); }
            bits.Put((ulong)bp0, 1); bits.Put((ulong)bp1, 1);
            bits.Put((ulong)bIdx[0], 3); for (int p = 1; p < 16; p++) bits.Put((ulong)bIdx[p], 4);
            bits.Write(outBuf); return best;
        }

        // ---------------------------------------------------------------- mode 5 (rotation: 0 none, 1 A<->R, 2 A<->G, 3 A<->B)
        static int Unq7(int q) { return (q << 1) | (q >> 6); }
        static long Mode5(byte[] px, int rot, byte[] outBuf)
        {
            var s = new int[16][];
            for (int p = 0; p < 16; p++)
            {
                var q = new[] { (int)px[4 * p], px[4 * p + 1], px[4 * p + 2], px[4 * p + 3] };
                if (rot > 0) { int t = q[3]; q[3] = q[rot - 1]; q[rot - 1] = t; }
                s[p] = q;
            }
            // colour: three channels on one line, 7-bit endpoints (no p-bit), 2-bit indices
            var v = new double[16][]; for (int p = 0; p < 16; p++) v[p] = new double[] { s[p][0], s[p][1], s[p][2] };
            double[] mean, ax; Axis(v, 3, out mean, out ax);
            double tmin = 1e9, tmax = -1e9;
            for (int p = 0; p < 16; p++) { double t = 0; for (int c = 0; c < 3; c++) t += (v[p][c] - mean[c]) * ax[c]; tmin = Math.Min(tmin, t); tmax = Math.Max(tmax, t); }
            var lo = new double[3]; var hi = new double[3]; for (int c = 0; c < 3; c++) { lo[c] = mean[c] + ax[c] * tmin; hi[c] = mean[c] + ax[c] * tmax; }
            int[] e0 = new int[3], e1 = new int[3], ci = new int[16]; long ce = 0;
            for (int pass = 0; pass < 3; pass++)
            {
                for (int c = 0; c < 3; c++) { e0[c] = Math.Max(0, Math.Min(127, (int)Math.Round(lo[c] / 255.0 * 127))); e1[c] = Math.Max(0, Math.Min(127, (int)Math.Round(hi[c] / 255.0 * 127))); }
                ce = 0;
                for (int p = 0; p < 16; p++)
                {
                    long be = long.MaxValue; int bi = 0;
                    for (int k = 0; k < 4; k++) { long e = 0; for (int c = 0; c < 3; c++) { int q = ((64 - W2[k]) * Unq7(e0[c]) + W2[k] * Unq7(e1[c]) + 32) >> 6; int d = q - s[p][c]; e += d * d; } if (e < be) { be = e; bi = k; } }
                    ci[p] = bi; ce += be;
                }
                double a11 = 0, a12 = 0, a22 = 0; var b1 = new double[3]; var b2 = new double[3];
                for (int p = 0; p < 16; p++) { double w = W2[ci[p]] / 64.0; a11 += (1 - w) * (1 - w); a12 += (1 - w) * w; a22 += w * w; for (int c = 0; c < 3; c++) { b1[c] += (1 - w) * v[p][c]; b2[c] += w * v[p][c]; } }
                double det = a11 * a22 - a12 * a12; if (Math.Abs(det) < 1e-9) break;
                if (pass < 2) for (int c = 0; c < 3; c++) { lo[c] = (a22 * b1[c] - a12 * b2[c]) / det; hi[c] = (a11 * b2[c] - a12 * b1[c]) / det; }
            }
            // alpha: its own line, 8-bit endpoints, 2-bit indices
            int amin = 255, amax = 0; for (int p = 0; p < 16; p++) { amin = Math.Min(amin, s[p][3]); amax = Math.Max(amax, s[p][3]); }
            int a0 = amin, a1 = amax; var ai = new int[16]; long ae = long.MaxValue;
            for (int tr = 0; tr < 3; tr++)
            {
                int t0 = Math.Max(0, Math.Min(255, amin + (tr == 1 ? 2 : 0))), t1 = Math.Max(0, Math.Min(255, amax - (tr == 2 ? 2 : 0)));
                var ix = new int[16]; long err = 0;
                for (int p = 0; p < 16; p++) { long be = long.MaxValue; int bi = 0; for (int k = 0; k < 4; k++) { int q = ((64 - W2[k]) * t0 + W2[k] * t1 + 32) >> 6; long d = q - s[p][3]; if (d * d < be) { be = d * d; bi = k; } } ix[p] = bi; err += be; }
                if (err < ae) { ae = err; a0 = t0; a1 = t1; Array.Copy(ix, ai, 16); }
            }
            // anchors: index 0 of each set must have its top bit clear
            if (ci[0] >= 2) { var t = e0; e0 = e1; e1 = t; for (int p = 0; p < 16; p++) ci[p] = 3 - ci[p]; }
            if (ai[0] >= 2) { int t = a0; a0 = a1; a1 = t; for (int p = 0; p < 16; p++) ai[p] = 3 - ai[p]; }
            var bits = new Bits(); bits.Put(1UL << 5, 6); bits.Put((ulong)rot, 2);
            for (int c = 0; c < 3; c++) { bits.Put((ulong)e0[c], 7); bits.Put((ulong)e1[c], 7); }
            bits.Put((ulong)a0, 8); bits.Put((ulong)a1, 8);
            bits.Put((ulong)ci[0], 1); for (int p = 1; p < 16; p++) bits.Put((ulong)ci[p], 2);
            bits.Put((ulong)ai[0], 1); for (int p = 1; p < 16; p++) bits.Put((ulong)ai[p], 2);
            bits.Write(outBuf); return ce + ae;
        }
    }
}
