// THE WATER'S OWN TEXTURES, WRITTEN BY THE PLUGIN. Water is entirely ours: nothing the water draws
// with is borrowed from the game's content.
//
// The container shape is copied from files this machine's game is PROVEN to load, read off disk on
// 2026-10-14, not from the DDS spec: Content\Textures\Particles\WhiteBlock.dds and the ProceduralSystems
// mod's Textures\Water\ProcSysMethane.dds both carry flags 0x81007, DXT5, mip count 0, caps 0x1000,
// a 32-byte pixel format with FOURCC set. A texture the engine will not load renders as nothing
// with no error, so the shape that loads is matched rather than re-derived.
using System;
using System.IO;

namespace HopelessWater
{
    public static class Dds
    {
        public struct Rgba { public byte R, G, B, A; public Rgba(byte r, byte g, byte b, byte a) { R = r; G = g; B = b; A = a; } }

        /// <summary>A single-level DXT5 texture, w and h multiples of 4.</summary>
        public static byte[] Dxt5(int w, int h, Func<int, int, Rgba> pixel)
        {
            if (w % 4 != 0 || h % 4 != 0) throw new ArgumentException("DXT5 needs multiples of 4");
            int blocks = (w / 4) * (h / 4);
            var ms = new MemoryStream(128 + blocks * 16);
            var bw = new BinaryWriter(ms);
            bw.Write(0x20534444u);           // "DDS "
            bw.Write(124u);                  // header size
            bw.Write(0x81007u);              // CAPS|HEIGHT|WIDTH|PIXELFORMAT|LINEARSIZE -- as the files that load
            bw.Write((uint)h);
            bw.Write((uint)w);
            bw.Write((uint)(blocks * 16));   // linear size
            bw.Write(0u);                    // depth
            bw.Write(0u);                    // mip count: none, as the files that load
            for (int i = 0; i < 11; i++) bw.Write(0u);
            bw.Write(32u);                   // pixel format size
            bw.Write(0x4u);                  // FOURCC
            bw.Write(0x35545844u);           // "DXT5"
            bw.Write(32u);                   // RGB bit count, as ProcSysMethane.dds
            bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0u);
            bw.Write(0x1000u);               // caps: TEXTURE
            bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0u);

            var px = new Rgba[16];
            for (int by = 0; by < h; by += 4)
            for (int bx = 0; bx < w; bx += 4)
            {
                for (int j = 0; j < 4; j++)
                for (int i = 0; i < 4; i++)
                    px[j * 4 + i] = pixel(bx + i, by + j);
                WriteBlock(bw, px);
            }
            bw.Flush();
            return ms.ToArray();
        }

        static void WriteBlock(BinaryWriter bw, Rgba[] px)
        {
            // Alpha: 8-value mode (a0 > a1); constant blocks write index 0 everywhere.
            byte amax = 0, amin = 255;
            foreach (var p in px) { if (p.A > amax) amax = p.A; if (p.A < amin) amin = p.A; }
            bw.Write(amax); bw.Write(amin);
            ulong abits = 0;
            if (amax != amin)
            {
                var pal = new int[8];
                pal[0] = amax; pal[1] = amin;
                for (int k = 1; k <= 6; k++) pal[k + 1] = ((7 - k) * amax + k * amin) / 7;
                for (int i = 0; i < 16; i++)
                {
                    int best = 0, bd = int.MaxValue;
                    for (int k = 0; k < 8; k++) { int d = Math.Abs(pal[k] - px[i].A); if (d < bd) { bd = d; best = k; } }
                    abits |= (ulong)best << (3 * i);
                }
            }
            for (int k = 0; k < 6; k++) bw.Write((byte)(abits >> (8 * k)));

            // Colour: endpoints are the brightest and darkest pixel; 4-colour mode needs c0 > c1.
            int imax = 0, imin = 0, lmax = -1, lmin = int.MaxValue;
            for (int i = 0; i < 16; i++)
            {
                int l = px[i].R * 2 + px[i].G * 4 + px[i].B;
                if (l > lmax) { lmax = l; imax = i; }
                if (l < lmin) { lmin = l; imin = i; }
            }
            ushort c0 = To565(px[imax]), c1 = To565(px[imin]);
            uint cbits = 0;
            if (c0 == c1) { bw.Write(c0); bw.Write(c1); bw.Write(0u); return; }
            if (c0 < c1) { var t = c0; c0 = c1; c1 = t; }
            var pr = new int[4, 3];
            Unpack(c0, out pr[0, 0], out pr[0, 1], out pr[0, 2]);
            Unpack(c1, out pr[1, 0], out pr[1, 1], out pr[1, 2]);
            for (int ch = 0; ch < 3; ch++)
            {
                pr[2, ch] = (2 * pr[0, ch] + pr[1, ch]) / 3;
                pr[3, ch] = (pr[0, ch] + 2 * pr[1, ch]) / 3;
            }
            for (int i = 0; i < 16; i++)
            {
                int best = 0, bd = int.MaxValue;
                for (int k = 0; k < 4; k++)
                {
                    int dr = pr[k, 0] - px[i].R, dg = pr[k, 1] - px[i].G, db = pr[k, 2] - px[i].B;
                    int d = dr * dr + dg * dg + db * db;
                    if (d < bd) { bd = d; best = k; }
                }
                cbits |= (uint)best << (2 * i);
            }
            bw.Write(c0); bw.Write(c1); bw.Write(cbits);
        }

        static ushort To565(Rgba p) { return (ushort)(((p.R >> 3) << 11) | ((p.G >> 2) << 5) | (p.B >> 3)); }
        static void Unpack(ushort c, out int r, out int g, out int b)
        {
            r = (c >> 11) & 31; g = (c >> 5) & 63; b = c & 31;
            r = (r << 3) | (r >> 2); g = (g << 2) | (g >> 4); b = (b << 3) | (b >> 2);
        }
    }
}
