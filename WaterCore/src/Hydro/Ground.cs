// THE GROUND UNDER EACH COLUMN, from the voxels the game actually holds. Game-free (tested in
// test/GroundCheck against a field with a known surface).
//
// A column is a ray from the planet's centre. Its bed is where that ray, coming down from above, first
// goes from open to solid: the game's voxel content crosses 127, MyVoxelConstants.VOXEL_ISO_LEVEL (read
// from VRage IL 2026-10-16; standing rule: probe at 127). The planet writes content as
// (byte)((clamp(-d / voxel, -1, 1) * 0.5 + 0.5) * 255) with d the distance ALONG THE NORMAL
// ((r - R - h) * normal.Z, MyPlanetShapeProvider.SignedDistanceLocal), so 127 is the surface itself. Content is sampled trilinearly between
// voxel centres every 0.25 m, and the crossing is found between the last open and first solid sample
// by linear interpolation. Water lies on the TOP surface only in this version: a cave below a column is
// not water's business yet, and a column whose top sample is already solid is under an overhang or
// above the read (Roofed).
using System;
using VRageMath;

namespace HopelessHydro
{
    internal sealed class VoxelBlock
    {
        public readonly int NX, NY, NZ;
        public readonly byte[] Content;     // x fastest, then y, then z
        public readonly Vector3D Origin;    // world position of voxel (0,0,0)'s centre

        public VoxelBlock(int nx, int ny, int nz, byte[] content, Vector3D origin)
        {
            NX = nx; NY = ny; NZ = nz; Content = content; Origin = origin;
        }

        /// <summary>Trilinear content at a world position; 0 (open) outside the block.</summary>
        public double Sample(Vector3D w)
        {
            double x = w.X - Origin.X, y = w.Y - Origin.Y, z = w.Z - Origin.Z;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y), z0 = (int)Math.Floor(z);
            if (x0 < 0 || y0 < 0 || z0 < 0 || x0 + 1 >= NX || y0 + 1 >= NY || z0 + 1 >= NZ) return double.NaN;
            double fx = x - x0, fy = y - y0, fz = z - z0;
            int i = x0 + NX * (y0 + NY * z0), sy = NX, sz = NX * NY;
            double c000 = Content[i], c100 = Content[i + 1], c010 = Content[i + sy], c110 = Content[i + 1 + sy];
            double c001 = Content[i + sz], c101 = Content[i + 1 + sz], c011 = Content[i + sy + sz], c111 = Content[i + 1 + sy + sz];
            double c00 = c000 + (c100 - c000) * fx, c10 = c010 + (c110 - c010) * fx;
            double c01 = c001 + (c101 - c001) * fx, c11 = c011 + (c111 - c011) * fx;
            double c0 = c00 + (c10 - c00) * fy, c1 = c01 + (c11 - c01) * fy;
            return c0 + (c1 - c0) * fz;
        }
    }

    internal static class Ground
    {
        internal const double Iso = 127, StepM = 0.25;

        internal enum Kind { Ground, Roofed, Bottomless, Outside }

        /// <summary>The radius (from centre) where the ray along unit dir first turns solid coming down
        /// from rHi, searched down to rLo.</summary>
        internal static double March(VoxelBlock b, Vector3D centre, Vector3D dir, double rHi, double rLo, out Kind kind)
        {
            double prevR = rHi, prev = b.Sample(centre + dir * rHi);
            if (double.IsNaN(prev)) { kind = Kind.Outside; return rHi; }
            if (prev >= Iso) { kind = Kind.Roofed; return rHi; }
            for (double r = rHi - StepM; r >= rLo; r -= StepM)
            {
                double s = b.Sample(centre + dir * r);
                if (double.IsNaN(s)) { kind = Kind.Outside; return r; }
                if (s >= Iso)
                {
                    // Bracketed between prevR (open) and r (solid). Narrow it by halving to 1/4096 of a step
                    // (0.06 mm), then interpolate: the crossing then no longer depends on where the 0.25 m
                    // steps happened to fall (measured 2026-10-16: up to 8 mm between two start heights).
                    double hiR = prevR, loR = r, hiV = prev, loV = s;
                    for (int it = 0; it < 12; it++)
                    {
                        double mid = 0.5 * (hiR + loR), m = b.Sample(centre + dir * mid);
                        if (m >= Iso) { loR = mid; loV = m; } else { hiR = mid; hiV = m; }
                    }
                    double t = (hiV - Iso) / (hiV - loV);      // 0 at hiR, 1 at loR
                    kind = Kind.Ground;
                    return hiR + (loR - hiR) * t;
                }
                prev = s; prevR = r;
            }
            kind = Kind.Bottomless;
            return rLo;
        }
    }
}
