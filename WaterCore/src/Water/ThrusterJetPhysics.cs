// Jet-impingement model credited to ToothlessOneX (Hopeless Engineering, JetFoam.cs, 2026-11-17),
// Pope (2000), Thring & Newby (1953), Poreh, Tsuei & Cermak (1967), Beltaos (1976),
// and Monahan & O'Muircheartaigh (1980).
using System;

namespace HopelessWater
{
    internal struct JetStampParams
    {
        public double HalfLength, HalfWidth, DownRangeShift, Depth, Whitecap, Wake, OutwashSpeed, Kappa;
    }

    internal static class ThrusterJetPhysics
    {
        internal static double ExhaustSpeed(bool isHydrogen, double thrustN, double nozzleDiameterM, double rhoAir = 1.225)
        {
            if (isHydrogen) return 3600.0;
            double r0 = Math.Max(0.1, 0.5 * nozzleDiameterM);
            return Math.Sqrt(Math.Max(0.0, thrustN) / (Math.Max(0.05, rhoAir) * Math.PI * r0 * r0));
        }

        internal static double CentreSpeed(double thrustN, double distanceM, double exhaustSpeedMs, double rhoAir = 1.225)
        {
            return Math.Min(Math.Max(0.0, exhaustSpeedMs), 2.0 * 5.8 * Math.Sqrt(Math.Max(0.0, thrustN) / (Math.PI * Math.Max(0.05, rhoAir))) / Math.Max(distanceM, 0.1));
        }

        internal static double WallSpeed(double rM, double widthM, double centreSpeedMs)
        {
            double d = Math.Max(widthM, 1e-3);
            return 1.03 * Math.Max(0.0, centreSpeedMs) * Math.Pow(Math.Max(rM, d) / d, -1.12);
        }

        internal static double WhitecapCover(double wallSpeedMs)
        {
            if (wallSpeedMs <= 0) return 0;
            double w = Math.Min(1.0, 3.84e-6 * Math.Pow(wallSpeedMs, 3.41));
            return w < 0.02 ? 0.0 : w;
        }

        internal static double I0(double x)
        {
            x = Math.Min(Math.Max(0.0, x), 24.0);
            double y = x * x * 0.25;
            double t = 1.0, s = 1.0;
            for (int n = 1; n <= 32; n++)
            {
                t *= y / (n * n);
                s += t;
                if (t < 1e-14 * s) break;
            }
            return s;
        }

        internal static double I1(double x)
        {
            x = Math.Min(Math.Max(0.0, x), 24.0);
            double y = x * x * 0.25;
            double t = 0.5 * x, s = t;
            for (int n = 1; n <= 32; n++)
            {
                t *= y / (n * (n + 1.0));
                s += t;
                if (t < 1e-14 * s) break;
            }
            return s;
        }

        internal static double ObliqueKappa(double cosBeta)
        {
            if (!(cosBeta >= 1e-3)) return 0;
            double target = Math.Min(0.96, Math.Max(0.0, cosBeta));
            double lo = 0, hi = 24;
            for (int i = 0; i < 22; i++)
            {
                double mid = (lo + hi) * 0.5;
                if (I1(mid) / I0(mid) < target) lo = mid; else hi = mid;
            }
            return (lo + hi) * 0.5;
        }

        internal static double AzimuthalShare(double kappa, double cosPhi)
        {
            if (kappa <= 1e-6) return 1.0;
            cosPhi = Math.Min(1.0, Math.Max(-1.0, cosPhi));
            double k = Math.Min(kappa, 20.0);
            return Math.Exp(k * cosPhi) / Math.Max(1.0, I0(k));
        }

        internal static double AzimuthalGain(double kappa, double cosPhi)
        {
            return Math.Sqrt(Math.Max(0.0, AzimuthalShare(kappa, cosPhi)));
        }

        internal static JetStampParams EvaluateStamp(bool isHydrogen, double thrustN, double nozzleDiameterM, double distanceM,
            double cosTheta, double cosBeta, bool nearHull, int gridThrusterCount, double rhoAir, double rhoWater, double gravity)
        {
            double d0 = Math.Max(0.25, nozzleDiameterM);
            double z = Math.Max(0.1, distanceM);
            double s = Math.Max(0.5 * d0, 0.094 * z);
            double d = 2.0 * s;
            double uj = ExhaustSpeed(isHydrogen, thrustN, d0, rhoAir);
            double uc = CentreSpeed(thrustN, z, uj, rhoAir);
            double um = WallSpeed(d, d, uc);
            double kappa = ObliqueKappa(cosBeta);
            double gDown = Math.Min(2.6, AzimuthalGain(kappa, 1.0));
            double ratio = z / (50.0 * d0);
            double spent = 1.0 / (1.0 + ratio * ratio);
            double ct = Math.Max(0.1, Math.Min(1.0, cosTheta));
            double p0 = Math.Max(0.0, thrustN) * ct / (Math.PI * s * s) * spent;
            int tc = Math.Max(1, gridThrusterCount);
            double jetLimit = nearHull ? Math.Min(0.08, 0.24 / tc) : 5.0;
            double depth = Math.Min(jetLimit, p0 / (Math.Max(100.0, rhoWater) * Math.Max(0.1, gravity)));
            double halfW = 1.5 * s;
            double halfL = halfW * (1.0 + 0.55 * (gDown - 1.0));
            double shift = (halfL - halfW) * 0.65;
            double outwash = um * gDown;
            double cover = WhitecapCover(outwash);
            double whitecap = cover * (nearHull ? 0.25 : 3.2);
            double wake = whitecap * 0.06;
            if (double.IsNaN(halfL) || double.IsInfinity(halfL)) halfL = 0;
            if (double.IsNaN(halfW) || double.IsInfinity(halfW)) halfW = 0;
            if (double.IsNaN(shift) || double.IsInfinity(shift)) shift = 0;
            if (double.IsNaN(depth) || double.IsInfinity(depth)) depth = 0;
            if (double.IsNaN(whitecap) || double.IsInfinity(whitecap)) whitecap = 0;
            if (double.IsNaN(wake) || double.IsInfinity(wake)) wake = 0;
            if (double.IsNaN(outwash) || double.IsInfinity(outwash)) outwash = 0;
            if (double.IsNaN(kappa) || double.IsInfinity(kappa)) kappa = 0;
            return new JetStampParams
            {
                HalfLength = Math.Max(0, halfL), HalfWidth = Math.Max(0, halfW), DownRangeShift = Math.Max(0, shift),
                Depth = Math.Max(0, depth), Whitecap = Math.Max(0, whitecap), Wake = Math.Max(0, wake),
                OutwashSpeed = Math.Max(0, outwash), Kappa = Math.Max(0, kappa)
            };
        }
    }
}
