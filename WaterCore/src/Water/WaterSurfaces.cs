// EVERY LAKE'S SURFACE, AS THE SHADER NEEDS IT. Each lake gets its own transparent material (named
// Brand.WaterMaterial + "_" + key), because the water shader reads the lake's frame -- where it is,
// which way is up, which way the wind blows -- from that material's constants. The game thread
// registers a lake when it is built and forgets it when it is hidden; the render thread (ShaderBridge)
// writes the camera-relative numbers into the material right before each of the lake's tiles is drawn.
//
// The look (WaterMaterials.Water) is chosen once per lake; what moves (the lake origin relative to the
// camera) is rewritten per draw, with the draw's own camera, in doubles, so the waves are fixed to the
// planet and nothing large reaches the GPU as a float.
using System;
using System.Collections.Concurrent;
using VRage.Utils;
using VRageMath;

namespace HopelessWater
{
    internal sealed class WaterSurface
    {
        public string Material;
        public MyStringId MaterialId;
        public Vector3D Origin;      // world, on the still level at the lake's centre
        public Vector3 Up, E1;       // unit, world
        public float Amp, Gravity, Wind;
        public object Live;          // the renderer's MyTransparentMaterial, once it exists (render thread)
        public int Draws;                // draws with the water shader (render thread counts, SelfTest reads)
        public volatile int DebugView;   // 0 = water; 1..5 = the shader's diagnostic views (SelfTest)
    }

    internal static class WaterSurfaces
    {
        static readonly ConcurrentDictionary<MyStringId, WaterSurface> _byMaterial = new ConcurrentDictionary<MyStringId, WaterSurface>(MyStringId.Comparer);
        internal static int Count { get { return _byMaterial.Count; } }

        internal static string MaterialFor(string key) { return Brand.WaterMaterial + "_" + key; }

        internal static bool IsWaterMaterial(string name)
        {
            return name != null && name.StartsWith(Brand.WaterMaterial, StringComparison.Ordinal);
        }

        internal static WaterSurface Register(string key, Vector3D origin, Vector3D up, Vector3D e1, double amp, double gravity, double wind)
        {
            var s = new WaterSurface
            {
                Material = MaterialFor(key), Origin = origin,
                Up = (Vector3)Vector3D.Normalize(up), E1 = (Vector3)Vector3D.Normalize(e1),
                Amp = (float)amp, Gravity = (float)gravity, Wind = (float)wind,
            };
            s.MaterialId = MyStringId.GetOrCompute(s.Material);
            _byMaterial[s.MaterialId] = s;
            return s;
        }

        internal static void Forget(string key)
        {
            WaterSurface s; _byMaterial.TryRemove(MyStringId.GetOrCompute(MaterialFor(key)), out s);
        }

        internal static bool TryGet(MyStringId material, out WaterSurface s) { return _byMaterial.TryGetValue(material, out s); }

        internal static void Clear() { _byMaterial.Clear(); }
    }
}
