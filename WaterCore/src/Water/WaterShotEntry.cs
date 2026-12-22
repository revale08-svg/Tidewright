using System;
using VRageMath;

namespace HopelessWater
{
    internal struct ShotImpact
    {
        public double CraterDepth;
        public double CraterRadius;
        public double WhitecapRate;
        public double WakeCover;
        public double SplashSpeed;
        public double SplashRadius;
    }

    internal static class WaterShotEntry
    {
        /// <summary>
        /// Keen SE 1.211 MyProjectiles.GetProjectile / OnProjectileAdded / OnProjectileRemoving pass
        /// (reference.Origin, reference.Position) into MyProjectileInfo(index, position, origin, ...),
        /// swapping Position and Origin. When the bullet has moved, the true current position lies
        /// forward along velocity from the muzzle origin (Dot(currentPos - muzzleOrigin, velocity) > 0).
        /// Defaults to the SE 1.211 swapped order when displacement is near zero so both 1.211 and any
        /// future Keen fix resolve cleanly.
        /// </summary>
        internal static void ResolveProjectileEndpoints(Vector3D infoPosition, Vector3D infoOrigin, Vector3D velocity,
            out Vector3D currentPos, out Vector3D muzzleOrigin)
        {
            double dotForward = Vector3D.Dot(infoPosition - infoOrigin, velocity);
            if (dotForward > 1e-4)
            {
                currentPos = infoPosition;
                muzzleOrigin = infoOrigin;
            }
            else
            {
                currentPos = infoOrigin;
                muzzleOrigin = infoPosition;
            }
        }

        internal static bool TryCrossSurface(Vector3D currentPos, Vector3D velocity, double dt, Vector3D planetCentre,
            double surfaceRadius, out Vector3D hitPos, out Vector3D hitUp, out double downwardSpeed)
        {
            hitPos = Vector3D.Zero;
            hitUp = Vector3D.Zero;
            downwardSpeed = 0;
            if (!(dt > 0 && dt <= 0.25)) return false;
            double velSq = velocity.LengthSquared();
            if (!(velSq >= 1.0 && !double.IsInfinity(velSq))) return false;
            return TryCrossSurfaceSegment(currentPos - velocity * dt, currentPos, velocity, planetCentre, surfaceRadius,
                out hitPos, out hitUp, out downwardSpeed);
        }

        internal static bool TryCrossSurfaceSegment(Vector3D prevPos, Vector3D currentPos, Vector3D velocity,
            Vector3D planetCentre, double surfaceRadius, out Vector3D hitPos, out Vector3D hitUp, out double downwardSpeed)
        {
            hitPos = Vector3D.Zero;
            hitUp = Vector3D.Zero;
            downwardSpeed = 0;
            if (!(surfaceRadius > 1.0 && !double.IsInfinity(surfaceRadius))) return false;
            double velSq = velocity.LengthSquared();
            if (!(velSq >= 1.0 && !double.IsInfinity(velSq))) return false;
            Vector3D seg = currentPos - prevPos;
            double a = seg.LengthSquared();
            if (!(a > 1e-12 && !double.IsInfinity(a))) return false;
            Vector3D ocPrev = prevPos - planetCentre;
            Vector3D ocCur = currentPos - planetCentre;
            double rSq = surfaceRadius * surfaceRadius;
            double prevSq = ocPrev.LengthSquared();
            double curSq = ocCur.LengthSquared();
            if (!(prevSq > rSq && !double.IsInfinity(prevSq)) || !(curSq <= rSq)) return false;
            double b = 2.0 * Vector3D.Dot(ocPrev, seg);
            double c = prevSq - rSq;
            double t = double.NaN;
            double disc = b * b - 4.0 * a * c;
            if (disc >= 0)
            {
                double root = Math.Sqrt(disc);
                double q = b < 0 ? -0.5 * (b - root) : -0.5 * (b + root);
                double t1 = Math.Abs(q) > 1e-12 ? c / q : double.NaN;
                double t2 = Math.Abs(a) > 1e-12 ? q / a : double.NaN;
                if (t1 > 0 && t1 <= 1) t = t1;
                else if (t2 > 0 && t2 <= 1) t = t2;
            }
            if (double.IsNaN(t))
            {
                double denom = Math.Sqrt(prevSq) - Math.Sqrt(curSq);
                t = denom > 1e-12 ? Math.Max(0.0, Math.Min(1.0, (Math.Sqrt(prevSq) - surfaceRadius) / denom)) : 0.5;
            }
            hitPos = prevPos + seg * t;
            Vector3D radial = hitPos - planetCentre;
            double rLen = radial.Length();
            if (!(rLen >= 1e-6 && !double.IsInfinity(rLen))) { hitPos = Vector3D.Zero; return false; }
            hitUp = radial / rLen;
            downwardSpeed = -Vector3D.Dot(velocity, hitUp);
            return downwardSpeed >= 1.0 && !double.IsInfinity(downwardSpeed);
        }

        /// <summary>
        /// Calibrated 4-tier impact parameters for GpuWake (dt = 1/60 s single-frame whitecap burst,
        /// W_Shape cell scaling at Level 0 dx = 0.25 m and Level 1 dx = 1.0 m) and Splashes.Entry
        /// (ballistic GPU spray drops under quadratic air drag TerminalV = 9.09 m/s).
        /// </summary>
        internal static ShotImpact ComputeImpact(double totalSpeed, double downwardSpeed, bool isMissile,
            double massOrDamage, double explosionRadius)
        {
            double sp = totalSpeed > 1.0 && !double.IsInfinity(totalSpeed) ? totalSpeed : 1.0;
            double vd = downwardSpeed > 1.0 && !double.IsInfinity(downwardSpeed) ? downwardSpeed : 1.0;
            double md = massOrDamage > 0 && !double.IsInfinity(massOrDamage) ? massOrDamage : 0.0;
            double er = explosionRadius > 0 && !double.IsInfinity(explosionRadius) ? explosionRadius : 0.0;
            if (isMissile)
            {
                // Light non-explosive pyrotechnics (vanilla Flare / Firework: 1 kg, 0 explosion damage).
                if (md > 0 && md < 10.0 && er <= 0.0)
                {
                    return new ShotImpact
                    {
                        CraterRadius = 0.45,
                        CraterDepth = 0.25,
                        WhitecapRate = 22.0,
                        WakeCover = 0.05,
                        SplashSpeed = Math.Min(12.0, 6.0 + vd * 0.04),
                        SplashRadius = 0.25,
                    };
                }
                // Tier 4: Heavy artillery (>=700 kg), torpedoes (explRadius >= 5 m), or railgun slugs (>= 900 m/s).
                bool heavyOrdnance = md >= 700.0 || er >= 5.0 || sp >= 900.0;
                if (heavyOrdnance)
                {
                    double massFactor = Math.Min(1.0, Math.Sqrt(Math.Max(md, 400.0) / 2000.0));
                    double blastFactor = Math.Min(1.0, er / 12.0);
                    double tier = Math.Max(massFactor, blastFactor);
                    return new ShotImpact
                    {
                        CraterRadius = Math.Min(3.4, 2.2 + 1.0 * tier + Math.Min(0.3, sp * 0.00015)),
                        CraterDepth = Math.Min(2.4, 1.55 + 0.70 * tier + Math.Min(0.25, vd * 0.00025)),
                        WhitecapRate = Math.Min(90.0, 68.0 + 20.0 * tier),
                        WakeCover = Math.Min(0.80, 0.55 + 0.25 * tier),
                        SplashSpeed = Math.Min(34.0, 26.0 + 6.0 * tier + Math.Min(2.0, vd * 0.003)),
                        SplashRadius = Math.Min(2.5, 1.65 + 0.75 * tier),
                    };
                }
                // Tier 3: Rockets (Missile/MissileHoming, 45 kg, 3-4 m blast) and Assault Cannon (300 kg, 500 m/s).
                double medFactor = Math.Min(1.0, Math.Max(md / 400.0, er / 4.5));
                return new ShotImpact
                {
                    CraterRadius = Math.Min(2.2, 1.55 + 0.55 * medFactor + Math.Min(0.15, sp * 0.0003)),
                    CraterDepth = Math.Min(1.65, 1.05 + 0.45 * medFactor + Math.Min(0.20, vd * 0.0005)),
                    WhitecapRate = Math.Min(72.0, 52.0 + 18.0 * medFactor),
                    WakeCover = Math.Min(0.60, 0.35 + 0.20 * medFactor),
                    SplashSpeed = Math.Min(28.0, 21.0 + 5.0 * medFactor + Math.Min(2.5, vd * 0.008)),
                    SplashRadius = Math.Min(1.6, 1.05 + 0.45 * medFactor),
                };
            }
            // Tier 2: Autocannon / heavy high-speed rounds (MassDamage >= 300 or explosive projectile).
            if (md >= 300.0 || er >= 0.8)
            {
                return new ShotImpact
                {
                    CraterRadius = Math.Min(1.30, 0.95 + Math.Min(0.25, sp * 0.0003)),
                    CraterDepth = Math.Min(1.10, 0.75 + Math.Min(0.30, vd * 0.0005)),
                    WhitecapRate = 52.0,
                    WakeCover = 0.25,
                    SplashSpeed = Math.Min(23.0, 17.5 + Math.Min(5.0, vd * 0.007)),
                    SplashRadius = Math.Min(0.85, 0.65 + Math.Min(0.15, er * 0.15)),
                };
            }
            // Tier 1: Small arms (Pistol, Rifle, Interior Turret, Gatling).
            double lightFactor = Math.Min(1.0, md / 250.0);
            return new ShotImpact
            {
                CraterRadius = Math.Min(0.80, 0.55 + 0.15 * lightFactor + Math.Min(0.10, sp * 0.00012)),
                CraterDepth = Math.Min(0.60, 0.38 + 0.12 * lightFactor + Math.Min(0.10, vd * 0.00015)),
                WhitecapRate = 30.0 + 10.0 * lightFactor,
                WakeCover = 0.08,
                SplashSpeed = Math.Min(17.5, 11.5 + 2.5 * lightFactor + Math.Min(3.5, vd * 0.005)),
                SplashRadius = Math.Min(0.45, 0.30 + 0.10 * lightFactor),
            };
        }

        internal static void ComputeImpact(double totalSpeed, double downwardSpeed, bool isMissile,
            out double craterDepth, out double craterRadius, out double splashSpeed, out double splashRadius)
        {
            var impact = ComputeImpact(totalSpeed, downwardSpeed, isMissile, isMissile ? 45.0 : 100.0, isMissile ? 3.5 : 0.0);
            craterDepth = impact.CraterDepth;
            craterRadius = impact.CraterRadius;
            splashSpeed = impact.SplashSpeed;
            splashRadius = impact.SplashRadius;
        }

        /// <summary>
        /// Computes a water-column detonation plume and shockwave crater when an explosive missile/shell/torpedo
        /// detonates in shallow water or right above the water surface (e.g. on a ship's hull or beach seabed).
        /// </summary>
        internal static bool TryComputeExplosionImpact(Vector3D blastPos, double explosionRadius, Vector3D planetCentre,
            double surfaceRadius, out Vector3D surfacePos, out Vector3D hitUp, out ShotImpact impact)
        {
            surfacePos = Vector3D.Zero;
            hitUp = Vector3D.Zero;
            impact = default(ShotImpact);
            if (!(explosionRadius >= 1.5 && !double.IsInfinity(explosionRadius))) return false;
            if (!(surfaceRadius > 1.0 && !double.IsInfinity(surfaceRadius))) return false;
            Vector3D rel = blastPos - planetCentre;
            double rLen = rel.Length();
            if (!(rLen >= 1.0 && !double.IsInfinity(rLen))) return false;
            double depthBelow = surfaceRadius - rLen; // positive underwater, negative in air
            double maxSubmergedDepth = Math.Max(8.0, explosionRadius * 3.5);
            double maxAirHeight = Math.Max(2.5, explosionRadius * 1.15);
            if (depthBelow > maxSubmergedDepth || depthBelow < -maxAirHeight) return false;
            double frac = depthBelow >= 0 ? depthBelow / maxSubmergedDepth : (-depthBelow) / maxAirHeight;
            double atten = Math.Max(0.0, 1.0 - frac * frac);
            if (atten <= 0.05) return false;
            hitUp = rel / rLen;
            surfacePos = planetCentre + hitUp * surfaceRadius;
            double rootAtten = Math.Sqrt(atten);
            impact = new ShotImpact
            {
                CraterRadius = Math.Min(5.0, (1.5 + explosionRadius * 0.45) * (0.65 + 0.35 * atten)),
                CraterDepth = Math.Min(2.8, (1.15 + explosionRadius * 0.28) * atten),
                WhitecapRate = Math.Min(95.0, (60.0 + explosionRadius * 3.5) * atten),
                WakeCover = Math.Min(0.85, 0.70 * atten),
                SplashSpeed = Math.Min(35.0, (19.0 + explosionRadius * 2.2) * rootAtten),
                SplashRadius = Math.Min(3.0, (0.95 + explosionRadius * 0.28) * rootAtten),
            };
            return true;
        }
    }
}
