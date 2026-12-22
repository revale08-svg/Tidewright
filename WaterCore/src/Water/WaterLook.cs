// WHAT A PIECE OF WATER LOOKS LIKE FROM WHERE YOU STAND. Game-free.
//
// The surface is drawn as small triangles (MovingSurface), each with ONE colour -- the engine's
// triangle billboards take one colour per triangle, and their own reflection is fixed at 4 % of the
// environment probe (Content\Shaders\Lighting\EnvAmbient.hlsli, AmbientSpecularBillboard: sample *
// f0, f0 = 0.04 at the call site in Transparent\Billboards.hlsl). Real water goes near-mirror at
// grazing angles, so the reflection is computed here, per triangle, in the units the billboard
// shader expects: its colour is multiplied by the light at the vertex (sun x shadow + ambient), so a
// colour here is a REFLECTANCE -- 1 is a white sheet facing the sun.
//
// What is in a triangle's colour, all physics with its source:
//   Fresnel     exact for unpolarised light at an air/water boundary, n = 1.333; from below, total
//               internal reflection beyond the critical angle asin(1/1.333) = 48.6 deg.
//   Sky         Preetham, Shirley & Smits 1999 (Perez distribution, coefficients as in E. Bruneton's
//               clear-sky-models/preetham.cc, read 2026-10-15), turbidity 2.5, as luminance relative to
//               a white surface under 100 klux of sun (CHOSEN illuminance), in colour (CIE xyY -> sRGB).
//   Sun glitter the sun reflected by the facets a triangle is too big to show: a Beckmann distribution
//               whose slope variance is what the wave bands do not draw plus Cox & Munk's capillaries.
//   The water   remote-sensing reflectance Rrs = 0.0949 u + 0.0794 u^2, u = bb / (a + bb) (Lee et al.
//               1996, as quoted in Roesler's lecture notes), x pi. a = this lake's extinction less its
//               particle scattering; bb = pure water (Morel 1974 via Lee's IOP lecture: 0.0020, 0.0008,
//               0.0004 /m at 450/550/650) + particles 0.06 /m x 0.019 (Petzold's backscatter ratio,
//               inside Lee's 0.005-0.05). Deep clear lake water comes out a dark blue-green.
//   See-through how much of the bed comes through: light down to it and back up the view,
//               exp(-k (d / cos(sun in water) + d / cos(view in water))), k = 0.12 /m (green).
using System;
using VRageMath;

namespace HopelessWater
{
    internal static class WaterLook
    {
        internal const double N = 1.333, Turbidity = 2.5, SunLux = 100000.0, K = 0.12;
        internal static readonly Vector3D Extinction = new Vector3D(0.40, 0.12, 0.11);      // per m, R G B (WaterMaterials.LakeExtinction)
        internal static readonly Vector3D WaterBb = new Vector3D(0.0004, 0.0008, 0.0020);    // per m, R G B
        internal const double ParticleB = 0.06, ParticleRatio = 0.019;
        internal static readonly double CriticalCos = Math.Cos(Math.Asin(1.0 / N));

        /// <summary>Fresnel reflectance for unpolarised light; cosI = cos of the angle to the normal on
        /// the incident side, n1 -> n2.</summary>
        internal static double Fresnel(double cosI, double n1, double n2)
        {
            cosI = Math.Max(0, Math.Min(1, cosI));
            double sinT = n1 / n2 * Math.Sqrt(Math.Max(0, 1 - cosI * cosI));
            if (sinT >= 1) return 1;                                   // total internal reflection
            double cosT = Math.Sqrt(1 - sinT * sinT);
            double rs = (n1 * cosI - n2 * cosT) / (n1 * cosI + n2 * cosT);
            double rp = (n1 * cosT - n2 * cosI) / (n1 * cosT + n2 * cosI);
            return 0.5 * (rs * rs + rp * rp);
        }

        /// <summary>The colour of deep water seen from above, as a reflectance (R, G, B).</summary>
        internal static Vector3D Body()
        {
            var r = new Vector3D();
            for (int c = 0; c < 3; c++)
            {
                double ext = c == 0 ? Extinction.X : c == 1 ? Extinction.Y : Extinction.Z;
                double bbw = c == 0 ? WaterBb.X : c == 1 ? WaterBb.Y : WaterBb.Z;
                double a = Math.Max(0.005, ext - ParticleB);
                double bb = bbw + ParticleB * ParticleRatio;
                double u = bb / (a + bb);
                double rrs = 0.0949 * u + 0.0794 * u * u;
                double v = Math.PI * rrs;
                if (c == 0) r.X = v; else if (c == 1) r.Y = v; else r.Z = v;
            }
            return r;
        }

        // ------------------------------------------------------------------ the sky (Preetham 1999)

        static double Perez(double cosTheta, double gamma, double A, double B, double C, double D, double E)
        {
            cosTheta = Math.Max(0.01, cosTheta);
            double cg = Math.Cos(gamma);
            return (1 + A * Math.Exp(B / cosTheta)) * (1 + C * Math.Exp(D * gamma) + E * cg * cg);
        }

        /// <summary>The clear sky toward unit 'dir' (above the horizon of 'up'), sun toward 'sun', as an
        /// sRGB-linear reflectance-equivalent: pi L / E_sun.</summary>
        internal static Vector3D Sky(Vector3D dir, Vector3D sun, Vector3D up)
        {
            double T = Turbidity;
            double cosT = Math.Max(0.01, Vector3D.Dot(dir, up));
            double sunCos = Math.Max(-1, Math.Min(1, Vector3D.Dot(sun, up)));
            double ts = Math.Acos(Math.Max(0.0, sunCos));                        // sun zenith angle
            double gamma = Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(dir, sun))));
            double chi = (4.0 / 9.0 - T / 120.0) * (Math.PI - 2 * ts);
            double Yz = Math.Max(0.0, (4.0453 * T - 4.9710) * Math.Tan(chi) - 0.2155 * T + 2.4192);   // kcd/m2
            double t2 = ts * ts, t3 = t2 * ts, T2 = T * T;
            double xz = (0.00166 * t3 - 0.00375 * t2 + 0.00209 * ts) * T2 + (-0.02903 * t3 + 0.06377 * t2 - 0.03202 * ts + 0.00394) * T + (0.11693 * t3 - 0.21196 * t2 + 0.06052 * ts + 0.25886);
            double yz = (0.00275 * t3 - 0.00610 * t2 + 0.00317 * ts) * T2 + (-0.04214 * t3 + 0.08970 * t2 - 0.04153 * ts + 0.00516) * T + (0.15346 * t3 - 0.26756 * t2 + 0.06670 * ts + 0.26688);
            double Y = Yz * Perez(cosT, gamma, 0.1787 * T - 1.4630, -0.3554 * T + 0.4275, -0.0227 * T + 5.3251, 0.1206 * T - 2.5771, -0.0670 * T + 0.3703)
                          / Perez(1, ts, 0.1787 * T - 1.4630, -0.3554 * T + 0.4275, -0.0227 * T + 5.3251, 0.1206 * T - 2.5771, -0.0670 * T + 0.3703);
            double x = xz * Perez(cosT, gamma, -0.0193 * T - 0.2592, -0.0665 * T + 0.0008, -0.0004 * T + 0.2125, -0.0641 * T - 0.8989, -0.0033 * T + 0.0452)
                          / Perez(1, ts, -0.0193 * T - 0.2592, -0.0665 * T + 0.0008, -0.0004 * T + 0.2125, -0.0641 * T - 0.8989, -0.0033 * T + 0.0452);
            double y = yz * Perez(cosT, gamma, -0.0167 * T - 0.2608, -0.0950 * T + 0.0092, -0.0079 * T + 0.2102, -0.0441 * T - 1.6537, -0.0109 * T + 0.0529)
                          / Perez(1, ts, -0.0167 * T - 0.2608, -0.0950 * T + 0.0092, -0.0079 * T + 0.2102, -0.0441 * T - 1.6537, -0.0109 * T + 0.0529);
            // Night: the sun below the horizon leaves only a dim sky.
            double day = Math.Max(0, Math.Min(1, (sunCos + 0.1) / 0.2));
            double lum = Math.PI * Y * 1000.0 / SunLux * day;          // kcd -> cd, over E_sun
            return XyYToRgb(x, y, lum);
        }

        /// <summary>CIE xyY to linear sRGB (D65 matrix).</summary>
        internal static Vector3D XyYToRgb(double x, double y, double Y)
        {
            if (y <= 1e-6) return Vector3D.Zero;
            double X = x / y * Y, Z = (1 - x - y) / y * Y;
            double r = 3.2406 * X - 1.5372 * Y - 0.4986 * Z;
            double g = -0.9689 * X + 1.8758 * Y + 0.0415 * Z;
            double b = 0.0557 * X - 0.2040 * Y + 1.0570 * Z;
            return new Vector3D(Math.Max(0, r), Math.Max(0, g), Math.Max(0, b));
        }

        // ------------------------------------------------------------------ one triangle

        /// <summary>
        /// The premultiplied colour (rgb) and coverage (a) of one triangle.
        /// n: the water's normal there (pointing up, out of the water); v: unit from the triangle to the eye;
        /// up: the lake's up; sun: unit toward the sun; depth: metres of water under it to the bed;
        /// slopeVar: mean square slope too small for the triangle to show (sun glitter width);
        /// sky: the sky toward a direction (may be a table).
        /// </summary>
        internal static Vector4 Shade(Vector3D n, Vector3D v, Vector3D up, Vector3D sun, double depth, double slopeVar, Func<Vector3D, Vector3D> sky, Vector3D body)
        {
            double nv = Vector3D.Dot(n, v);
            bool below = Vector3D.Dot(v, up) < 0;          // the eye is under the water
            if (!below)
            {
                if (nv < 0.02) nv = 0.02;
                double F = Fresnel(nv, 1.0, N);
                Vector3D r = 2 * nv * n - v;                // the reflected ray
                if (Vector3D.Dot(r, up) < 0.02) r = Vector3D.Normalize(r - up * (Vector3D.Dot(r, up) - 0.02));
                Vector3D refl = sky(r);
                // Sun glitter: Beckmann over the unresolved slopes, Cook-Torrance as reflectance-equivalent.
                double glint = 0;
                double nl = Vector3D.Dot(n, sun);
                if (nl > 0 && Vector3D.Dot(sun, up) > 0)
                {
                    Vector3D h = Vector3D.Normalize(sun + v);
                    double nh = Math.Max(1e-3, Vector3D.Dot(n, h));
                    double t2 = (1 - nh * nh) / (nh * nh);
                    double D = Math.Exp(-t2 / slopeVar) / (Math.PI * slopeVar * nh * nh * nh * nh);
                    double Fh = Fresnel(Vector3D.Dot(v, h), 1.0, N);
                    glint = Math.Min(60.0, Math.PI * D * Fh / (4 * nv));
                }
                // Through the surface: the bed fades with the light's path down and back up.
                double sinT = Math.Sqrt(Math.Max(0, 1 - nv * nv)) / N, cosV = Math.Sqrt(1 - sinT * sinT);
                double sunUp = Math.Max(0.05, Vector3D.Dot(sun, up));
                double sinS = Math.Sqrt(Math.Max(0, 1 - sunUp * sunUp)) / N, cosS = Math.Sqrt(1 - sinS * sinS);
                double through = depth <= 0 ? 1 : Math.Exp(-K * (depth / cosS + depth / cosV));
                double opaque = 1 - through;
                Vector3D c = F * refl + new Vector3D(glint) + (1 - F) * opaque * body;     // the glint carries its own Fresnel
                double a = F + (1 - F) * opaque;
                return new Vector4((float)c.X, (float)c.Y, (float)c.Z, (float)Math.Min(1, a));
            }
            else
            {
                // From below: inside Snell's window the sky shows through (the surface is nearly clear);
                // outside it the surface is a mirror of the water under it.
                double cosU = Math.Max(0, -nv);             // angle on the water side
                double F = Fresnel(cosU, N, 1.0);
                Vector3D c = F * body * 2.0;
                return new Vector4((float)c.X, (float)c.Y, (float)c.Z, (float)F);
            }
        }

        /// <summary>A sky lookup table over the upper hemisphere, rebuilt when the sun moves.</summary>
        internal sealed class SkyTable
        {
            const int Az = 32, El = 12;
            readonly Vector3D[] _c = new Vector3D[Az * El];
            Vector3D _sun = new Vector3D(9), _up, _e1, _e2;
            public int Builds;

            public void Update(Vector3D sun, Vector3D up, Vector3D e1)
            {
                if (Vector3D.Dot(sun, _sun) > 0.99999 && Vector3D.Dot(up, _up) > 0.99999) return;
                _sun = sun; _up = up; _e1 = Vector3D.Normalize(e1 - up * Vector3D.Dot(e1, up)); _e2 = Vector3D.Cross(up, _e1);
                for (int j = 0; j < El; j++)
                    for (int i = 0; i < Az; i++)
                    {
                        double el = (j + 0.5) / El * Math.PI / 2, az = i * 2 * Math.PI / Az;
                        var d = up * Math.Sin(el) + (_e1 * Math.Cos(az) + _e2 * Math.Sin(az)) * Math.Cos(el);
                        _c[i + Az * j] = Sky(d, sun, up);
                    }
                Builds++;
            }

            public Vector3D At(Vector3D d)
            {
                double s = Math.Max(0, Math.Min(1, Vector3D.Dot(d, _up)));
                double el = Math.Asin(s) / (Math.PI / 2) * El - 0.5;
                double az = Math.Atan2(Vector3D.Dot(d, _e2), Vector3D.Dot(d, _e1)); if (az < 0) az += 2 * Math.PI;
                double fa = az / (2 * Math.PI) * Az;
                int i0 = (int)Math.Floor(fa), j0 = (int)Math.Floor(el);
                double ta = fa - i0, te = el - j0;
                i0 = ((i0 % Az) + Az) % Az; int i1 = (i0 + 1) % Az;
                int ja = Math.Max(0, Math.Min(El - 1, j0)), jb = Math.Max(0, Math.Min(El - 1, j0 + 1));
                Vector3D a = _c[i0 + Az * ja] * (1 - ta) + _c[i1 + Az * ja] * ta;
                Vector3D b = _c[i0 + Az * jb] * (1 - ta) + _c[i1 + Az * jb] * ta;
                return a * (1 - Math.Max(0, Math.Min(1, te))) + b * Math.Max(0, Math.Min(1, te));
            }
        }
    }
}
