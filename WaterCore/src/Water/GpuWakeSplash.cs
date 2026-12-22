// 2026-10-24 SPLASHES AND SPRAY from the interaction (the GPU water's bodies, grids and thrusters): the shared Hopeless Worlds
// splashes (worlds/Splashes.cs: the crown, the cavity's Worthington jet, the mist, spume spray past 8 m/s), fed by
// GpuWakeSources on the game thread and drawn each frame from GpuWater.Frame.
using System;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class GpuWakeSplash
    {
        internal static double Dt = 1 / 60.0;
        // 2026-11-11 the drops go to the GPU's diffuse particles when they are running (GpuDiffuseFx), the round billboards otherwise
        static void Hook() { if (Splashes.GpuDrop == null) { Splashes.GpuPlane = (a, u, r) => GpuDiffuseFx.Take ? GpuDiffuseFx.Plane(a, u, r) : -1; Splashes.GpuDrop = GpuDiffuseFx.Drop; } }
        /// <summary>A body of radius r came into the water at u m/s.</summary>
        internal static void Entry(Vector3D at, Vector3D up, double u, double r) { Hook(); Splashes.Entry(at, up, u, r, GpuWakeSources.G); }
        /// <summary>A thruster's jet meeting the water at 'at' (up: the surface's), its outwash speed uc (m/s), its width s (m).</summary>
        internal static void Jet(Vector3D at, Vector3D up, double uc, double s, double d0, Vector3D hdir = default(Vector3D), double cosBeta = 0) { Hook(); Splashes.Spray(at, up, uc, s, Dt, hdir, cosBeta); }
        /// <summary>Each frame, the game thread.</summary>
        internal static void Draw()
        {
            Hook();
            Splashes.Draw(GpuWakeSources.G, p => { var w = HydroLink.At(p); return w.Hit && !w.Frozen && w.Depth > 0; });   // 2026-10-28: drops land on ice, not water
        }
    }
}
