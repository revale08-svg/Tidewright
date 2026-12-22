// THE MOVING SURFACE, ON THE CPU. The same wave function the water shader draws (shaders/Waves.hlsli),
// so that anything that needs to know where the surface is -- a swimmer, a floating block, the probe --
// reads the surface the player sees. The table below must match HW_WAVE in Waves.hlsli exactly;
// test/SheetCheck reads both files and fails if they differ.
using System;
using VRageMath;

namespace HopelessWater
{
    internal static class WaveModel
    {
        internal const int Waves = 8, Swell = 3;

        // wavelength (m), steepness (k*A), direction offset from the wind (rad), phase (rad)
        internal static readonly double[,] Table =
        {
            { 23.0,  0.050,  0.00, 0.0 },
            { 14.7,  0.045,  0.55, 1.7 },
            {  9.3,  0.040, -0.48, 4.1 },
            {  5.9,  0.035,  1.05, 2.6 },
            {  3.8,  0.030, -1.10, 0.9 },
            {  2.4,  0.028,  0.30, 5.3 },
            {  1.55, 0.024, -0.70, 3.3 },
            {  0.98, 0.020,  1.40, 1.2 },
        };

        /// <summary>Height above the still level and its gradient in the lake plane, at plane point (x, y)
        /// metres and time t seconds. Waves first..last; no distance fade (that is a drawing concern).</summary>
        internal static double Height(double x, double y, double t, double amp, double g, double wind, int first, int last, out double gx, out double gy)
        {
            double h = 0; gx = 0; gy = 0;
            for (int i = Math.Max(0, first); i <= Math.Min(Waves - 1, last); i++)
            {
                double k = 2 * Math.PI / Table[i, 0];
                double omega = Math.Sqrt(Math.Max(g, 0.1) * k);
                double a = amp * Table[i, 1] / k;
                double ang = wind + Table[i, 2];
                double dx = Math.Cos(ang), dy = Math.Sin(ang);
                double ph = k * (dx * x + dy * y) - omega * t + Table[i, 3];
                double s = Math.Sin(ph), c = Math.Cos(ph);
                h += a * s;
                gx += a * k * c * dx; gy += a * k * c * dy;
            }
            return h;
        }

        /// <summary>
        /// The wind over a lake, as an angle in the lake's own east/north plane (radians from E1). A smooth
        /// field over the planet (two slow waves, about 20 km and 13 km across), so a lake keeps its wind
        /// when its centre moves by a few cells between sessions -- 0.3.0 hashed the centre instead, and the
        /// owner's same lake read 213 degrees one session and 312 the next (its ice floor came out 1107.77 vs
        /// 1107.90 m, so the discovered centre had moved; by how much was not logged -- it is now).
        /// </summary>
        internal static double WindFor(Vector3D up, double radius)
        {
            up = Vector3D.Normalize(up);
            double k1 = 2 * Math.PI * radius / 20000.0, k2 = 2 * Math.PI * radius / 13000.0;
            double a = Vector3D.Dot(up, new Vector3D(0.6, 0.8, 0.0)), b = Vector3D.Dot(up, new Vector3D(0.0, 0.6, -0.8));
            return 0.9 * Math.Sin(k1 * a) + 0.7 * Math.Sin(k2 * b + 1.3) + Math.PI * 0.25;
        }

        /// <summary>The largest height the swell (the waves that move the mesh) can reach.</summary>
        internal static double MaxSwell(double amp)
        {
            double m = 0;
            for (int i = 0; i < Swell; i++) m += amp * Table[i, 1] / (2 * Math.PI / Table[i, 0]);
            return m;
        }
    }
}
