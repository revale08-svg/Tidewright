// THE WATER ANSWERS BACK: ripples and wakes around the player. Game-free. Carried over unchanged from Hopeless
// Water 0.6.3 (Ripples.cs) in Hydro 0.6.0 -- the owner: "we are missing the water reactions that we had to the player
// body within hopeless water. That was supposed to come over to hopeless hydro as well". In Hydro the field lies
// in the region's own plane, in metres from its corner (column x Dx), and is drawn by RipplePatch.
//
// A square of the lake around the player (Size cells of Cell metres, in the lake's own plane) carries
// a height field that obeys the damped wave equation
//     h_tt = c^2 lap(h) - Damp h_t
// stepped at the game's 60 Hz (explicit, stable while c dt / dx < 1/sqrt 2; here 0.06). c = 0.88 m/s is
// the deep-water phase speed of a 0.5 m wave, sqrt(g lambda / 2 pi) -- the size of the rings a body
// makes. The wave equation itself is non-dispersive, so it carries all sizes at that one speed: an
// approximation (CHOSEN), as is Damp = 0.5 /s, which lets a ring fade over a few seconds.
//
// Bodies push the water: Push(x, y, volume) adds that volume of water as a smooth bump over a radius,
// keeping the water's volume (what a body pushes down comes up around it). The field follows the
// player by whole cells, so what is already moving stays where it is on the lake.
using System;

namespace HopelessHydro
{
    internal sealed class Ripples
    {
        internal const int Size = 128;
        internal const double Cell = 0.25, Speed = 0.88, Damp = 0.5, Step = 1.0 / 60.0, MaxH = 0.35;
        double[] _h = new double[Size * Size], _old = new double[Size * Size], _new = new double[Size * Size];
        public int OriginX, OriginY;            // the field's corner, in whole cells of the lake plane
        public object Owner;                    // which lake it belongs to
        public long Pushes, Steps;

        public double X0 { get { return OriginX * Cell; } }
        public double Y0 { get { return OriginY * Cell; } }

        /// <summary>Keep (x, y) in the middle half of the field, moving it by whole cells.</summary>
        public void Follow(double x, double y)
        {
            int cx = (int)Math.Floor(x / Cell) - Size / 2, cy = (int)Math.Floor(y / Cell) - Size / 2;
            int dx = cx - OriginX, dy = cy - OriginY;
            if (Math.Abs(dx) < Size / 4 && Math.Abs(dy) < Size / 4) return;
            Shift(_h, dx, dy); Shift(_old, dx, dy);
            OriginX = cx; OriginY = cy;
        }

        public void Reset(double x, double y, object owner)
        {
            Array.Clear(_h, 0, _h.Length); Array.Clear(_old, 0, _old.Length);
            OriginX = (int)Math.Floor(x / Cell) - Size / 2; OriginY = (int)Math.Floor(y / Cell) - Size / 2;
            Owner = owner;
        }

        static void Shift(double[] a, int dx, int dy)
        {
            var b = new double[a.Length];
            for (int y = 0; y < Size; y++)
            {
                int sy = y + dy; if (sy < 0 || sy >= Size) continue;
                for (int x = 0; x < Size; x++) { int sx = x + dx; if (sx < 0 || sx >= Size) continue; b[x + Size * y] = a[sx + Size * sy]; }
            }
            Array.Copy(b, a, a.Length);
        }

        /// <summary>One 1/60 s step.</summary>
        public void Tick()
        {
            double r = Speed * Step / Cell, r2 = r * r, keep = 1 - Damp * Step;
            for (int y = 1; y < Size - 1; y++)
                for (int x = 1; x < Size - 1; x++)
                {
                    int i = x + Size * y;
                    double lap = _h[i - 1] + _h[i + 1] + _h[i - Size] + _h[i + Size] - 4 * _h[i];
                    double v = _h[i] + (_h[i] - _old[i]) * keep + r2 * lap;
                    _new[i] = v > MaxH ? MaxH : v < -MaxH ? -MaxH : v;
                }
            // The border absorbs (it is the edge of the field, not of the lake).
            for (int k = 0; k < Size; k++) { _new[k] = 0; _new[k + Size * (Size - 1)] = 0; _new[Size * k] = 0; _new[Size * k + Size - 1] = 0; }
            var t = _old; _old = _h; _h = _new; _new = t;
            Steps++;
        }

        /// <summary>Add 'volume' m3 of water (negative: take it away) as a smooth bump of radius 'radius'
        /// metres at (x, y). Pushing down at one place and up around it keeps the volume.</summary>
        public void Push(double x, double y, double radius, double volume)
        {
            radius = Math.Max(Cell, radius);
            double fx = (x - X0) / Cell, fy = (y - Y0) / Cell, rc = radius / Cell;
            int x0 = (int)Math.Floor(fx - rc), x1 = (int)Math.Ceiling(fx + rc), y0 = (int)Math.Floor(fy - rc), y1 = (int)Math.Ceiling(fy + rc);
            double sum = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int yy = Math.Max(1, y0); yy <= Math.Min(Size - 2, y1); yy++)
                    for (int xx = Math.Max(1, x0); xx <= Math.Min(Size - 2, x1); xx++)
                    {
                        double d = Math.Sqrt((xx - fx) * (xx - fx) + (yy - fy) * (yy - fy)) / rc;
                        if (d >= 1) continue;
                        double w = 0.5 * (1 + Math.Cos(Math.PI * d));
                        if (pass == 0) sum += w;
                        else { int i = xx + Size * yy; double dv = volume / (Cell * Cell) * w / sum; _h[i] += dv; _old[i] += dv; }   // displaced, not yet moving
                    }
                if (sum <= 0) return;
            }
            Pushes++;
        }

        /// <summary>Height and gradient at (x, y) metres in the lake plane; 0 outside the field.</summary>
        public double Height(double x, double y, out double gx, out double gy)
        {
            gx = 0; gy = 0;
            double fx = (x - X0) / Cell, fy = (y - Y0) / Cell;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            if (ix < 1 || iy < 1 || ix >= Size - 2 || iy >= Size - 2) return 0;
            double tx = fx - ix, ty = fy - iy;
            int i = ix + Size * iy;
            double a = _h[i], b = _h[i + 1], c = _h[i + Size], d = _h[i + Size + 1];
            gx = ((b - a) * (1 - ty) + (d - c) * ty) / Cell;
            gy = ((c - a) * (1 - tx) + (d - b) * tx) / Cell;
            return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
        }

        public double Volume() { double v = 0; foreach (var h in _h) v += h; return v * Cell * Cell; }
        public double Energy() { double e = 0; for (int i = 0; i < _h.Length; i++) { double d = _h[i] - _old[i]; e += _h[i] * _h[i] + d * d * 100; } return e; }
        public double Peak() { double p = 0; foreach (var h in _h) p = Math.Max(p, Math.Abs(h)); return p; }
    }
}
