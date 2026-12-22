// Wave-aware underwater frame published for sibling plugins (RevaleWeather, RevRenderEngine).
// AppDomain slot is a preallocated double[12] (BCL only). Lock is string.Intern(Key).
using System;
using System.Diagnostics;
using VRageMath;

namespace HopelessWorlds
{
    internal static class UnderwaterState
    {
        internal const string Key = "HopelessWorlds.Underwater/1";
        internal const string SkyKey = "RevaleWeather.SkyState/1";
        internal const string SurfacePrecipKey = "RevaleWeather.SurfacePrecip/1";
        internal static readonly Vector3 SigmaCoast = new Vector3(0.45f, 0.12f, 0.08f);
        internal static readonly Vector3 SigmaDeep = new Vector3(0.40f, 0.06f, 0.02f);
        internal static readonly Vector3 SigmaEutrophic = new Vector3(0.36f, 0.22f, 0.18f);
        static readonly double[] Slot = new double[12];
        static readonly object UnderLock = string.Intern(Key);
        static readonly object SkyLock = string.Intern(SkyKey);
        static readonly object PrecipLock = string.Intern(SurfacePrecipKey);
        static bool _registered;
        static long _planetEntityId;
        static Vector3D _eyePos;
        static bool _hasEyePos;
        static bool _inDryRoom;
        static bool _activeFog;

        internal static double Smoothstep(double a, double b, double x)
        {
            if (b <= a) return x >= b ? 1 : 0;
            double t = x <= a ? 0 : x >= b ? 1 : (x - a) / (b - a);
            return t * t * (3 - 2 * t);
        }

        static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }

        internal static Vector3 OrdinarySigma(double depthM)
        {
            float w = (float)Smoothstep(12.0, 60.0, depthM);
            return Vector3.Lerp(SigmaCoast, SigmaDeep, w);
        }

        internal static bool TryReadSky(out double cloud, out double fog, out double sunVis)
        {
            cloud = 0; fog = 0; sunVis = 1;
            try
            {
                lock (SkyLock)
                {
                    var sky = AppDomain.CurrentDomain.GetData(SkyKey) as double[];
                    if (sky == null || sky.Length < 4) return false;
                    if (!Finite(sky[0]) || !Finite(sky[1]) || !Finite(sky[2]) || !Finite(sky[3])) return false;
                    double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                    double age = now - sky[0];
                    if (age < 0 || age > 1.5) return false;
                    cloud = sky[1] < 0 ? 0 : sky[1] > 1 ? 1 : sky[1];
                    fog = sky[2] < 0 ? 0 : sky[2] > 1 ? 1 : sky[2];
                    sunVis = sky[3] < 0 ? 0 : sky[3] > 1 ? 1 : sky[3];
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        internal static void ReadSky(out double cloud, out double fog, out double sunVis)
        {
            TryReadSky(out cloud, out fog, out sunVis);
        }

        /// <summary>RevaleWeather surface rain 0..1. Slot is double[4]: t, rain01, reserved, liquidFlag. Stale outside 0..1.5 s; rain is sky[1] only when sky[3] exceeds 0.5.</summary>
        internal static bool TryReadSurfaceRain(out double rain01)
        {
            rain01 = 0;
            try
            {
                lock (PrecipLock)
                {
                    var sky = AppDomain.CurrentDomain.GetData(SurfacePrecipKey) as double[];
                    if (sky == null || sky.Length < 4) return false;
                    if (!Finite(sky[0]) || !Finite(sky[1]) || !Finite(sky[3])) return false;
                    double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                    double age = now - sky[0];
                    if (age < 0 || age > 1.5) return false;
                    if (sky[3] <= 0.5) return false;
                    rain01 = sky[1] < 0 ? 0 : sky[1] > 1 ? 1 : sky[1];
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        internal static void Publish(double signedEyeDepthM, double ampM, double surfaceRadiusM, long planetEntityId, Vector3 underHue, Vector3 sigma, bool inDryRoom = false, Vector3D? eyePos = null, bool activeFog = false)
        {
            double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            double immerse = Smoothstep(-0.15, 0.35, signedEyeDepthM);
            lock (UnderLock)
            {
                if (!_registered)
                {
                    AppDomain.CurrentDomain.SetData(Key, Slot);
                    _registered = true;
                }
                Slot[0] = now;
                Slot[1] = signedEyeDepthM;
                Slot[2] = ampM < 0 ? 0 : ampM;
                Slot[3] = immerse;
                Slot[4] = surfaceRadiusM;
                Slot[5] = planetEntityId;
                Slot[6] = underHue.X;
                Slot[7] = underHue.Y;
                Slot[8] = underHue.Z;
                Slot[9] = sigma.X;
                Slot[10] = sigma.Y;
                Slot[11] = sigma.Z;
                _planetEntityId = planetEntityId;
                _inDryRoom = inDryRoom;
                _activeFog = activeFog;
                if (eyePos.HasValue)
                {
                    _eyePos = eyePos.Value;
                    _hasEyePos = true;
                }
                else
                {
                    _eyePos = Vector3D.Zero;
                    _hasEyePos = false;
                }
            }
        }

        internal static void Clear()
        {
            lock (UnderLock)
            {
                Array.Clear(Slot, 0, Slot.Length);
                _planetEntityId = 0;
                _eyePos = Vector3D.Zero;
                _hasEyePos = false;
                _inDryRoom = false;
                _activeFog = false;
                if (!_registered)
                {
                    AppDomain.CurrentDomain.SetData(Key, Slot);
                    _registered = true;
                }
            }
        }

        /// <summary>Thread-safe, staleness-, exact-64-bit-planet-, and camera-position-checked read for same-process FarWater culling (PUL-126).
        /// Returns false if unpublished, stale (&gt; 1.5 s), non-finite, for a different planet, or &gt; 2 m from the published eye.
        /// Reports the least-attenuated channel min(sigmaR, sigmaG, sigmaB) so ultra-clear water is never over-culled.</summary>
        internal static bool TryReadLocalSubmerged(long planetEntityId, Vector3D eye, out double depthM, out bool inDryRoom, out double minSigma, out bool activeFog)
        {
            depthM = -1e3;
            inDryRoom = false;
            minSigma = 0.0;
            activeFog = false;
            if (planetEntityId == 0) return false;
            lock (UnderLock)
            {
                double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                double stamp = Slot[0];
                if (!Finite(stamp) || stamp <= 0.0) return false;
                double age = now - stamp;
                if (age < 0.0 || age > 1.5) return false;
                if (_planetEntityId != planetEntityId) return false;
                if (!_hasEyePos || !(Vector3D.DistanceSquared(eye, _eyePos) <= 4.0)) return false;
                if (!Finite(Slot[1]) || !Finite(Slot[9]) || !Finite(Slot[10]) || !Finite(Slot[11])) return false;
                depthM = Slot[1];
                inDryRoom = _inDryRoom;
                activeFog = _activeFog;
                minSigma = Math.Min(Slot[9], Math.Min(Slot[10], Slot[11]));
                if (minSigma < 0.0) minSigma = 0.0;
                return true;
            }
        }

        internal static double[] Peek() { return Slot; }
    }
}
