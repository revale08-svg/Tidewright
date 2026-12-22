// WHAT A SECTION READS OF THE PLANET: the installed ground, in metres relative to the radius (sea level 0), at a
// texel of a face. In game this is Keen's own loaded heightmap (MyHeightmapFace.GetValue, the same numbers the voxels
// are made from); offline (test/) it is the shipped PNGs, exported raw. One interface so the sections' processes run
// the same code in both places.
using System;

namespace HopelessWater.Model
{
    internal interface IGround
    {
        int Res { get; }
        double Radius { get; }
        /// <summary>Ground height (m, relative to the radius) at an integer texel; (x, y) may run a little off the face.</summary>
        double H(int f, int x, int y);
    }

    /// <summary>The heightmap's 16-bit values to metres: h = MinHill + v / 65535 x (MaxHill - MinHill), the planet's own
    /// HillParams x radius (Keen: GetValueForPositionInternal returns sample x m_heightRatio + m_minHillHeight).</summary>
    internal abstract class Ground16 : IGround
    {
        public int Res { get; protected set; }
        public double Radius { get; protected set; }
        public double MinHill, HeightRatio;
        protected abstract ushort Raw(int f, int x, int y);
        public double H(int f, int x, int y)
        {
            if (x < 0 || y < 0 || x >= Res || y >= Res) Cube.Wrap(ref f, ref x, ref y, Res);
            return MinHill + Raw(f, x, y) / 65535.0 * HeightRatio;
        }
    }
}
