// /water probe -- THE CONTROL, AND THE THING UNDER TEST, SIDE BY SIDE.
//
// Two 4 m boxes ten metres in front of the camera, built and sent exactly the way lake chunks are:
//   LEFT   the control: Brand.ControlMaterial -- the game's own textures, AquariumGlass's numbers
//   RIGHT  the water:   Brand.WaterMaterial   -- our own textures, our numbers
// Read the result with your eyes:
//   both glassy             the runtime-model -> GLASS -> transparent pass route works, textures too
//   left glassy, right not  the route works; our textures or numbers are wrong
//   neither shows           the route itself fails -- the log says how far the messages got
//   pink/magenta            a texture the renderer could not load (the engine's error colour)
// And since 0.3.0 a third thing: a 12 m square of water 2 m below eye level ahead, drawn by OUR water
// shader (ShaderBridge) with its own frame -- it should move (waves), show the ground under it through
// the water, and reflect the sky. If the shader is off it is drawn as glass, and the log says why.
// The log records what was sent and, two seconds later, whether the renderer's thread saw it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox.ModAPI;
using VRageMath;

namespace HopelessWater
{
    internal static class Probe
    {
        static readonly List<uint> _ids = new List<uint>();
        static readonly Stopwatch _since = new Stopwatch();
        static int _seenBefore;
        static bool _reported;
        internal const int LifeSeconds = 180;

        internal static string Start()
        {
            Stop();
            if (!RenderBridge.Ready) return "probe not sent -- " + RenderBridge.Status();
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            if (cam == null) return "probe not sent -- no camera";
            MatrixD wm = cam.WorldMatrix;
            Vector3D ahead = wm.Translation + wm.Forward * 10.0;
            _seenBefore = RenderBridge.ModelsSeen;
            string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
            var box = Box(4f, (Vector3)wm.Right, (Vector3)wm.Up);
            uint a = RenderBridge.Show(Brand.ModelPrefix + "probe/control/" + tag, box, Brand.ControlMaterial, ahead - wm.Right * 3.0);
            uint b = RenderBridge.Show(Brand.ModelPrefix + "probe/water/" + tag, box, Brand.WaterMaterial, ahead + wm.Right * 3.0);
            _ids.Add(a); _ids.Add(b);
            // The water-shader plate: level with the planet's horizon here, so it is a lake in miniature.
            Vector3D up = -Vector3D.Normalize(Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(ahead));
            if (!(up.LengthSquared() > 0.5)) up = wm.Up;
            Vector3D east = Vector3D.Normalize(Vector3D.Cross(up, wm.Forward));
            if (!(east.LengthSquared() > 0.5)) east = wm.Right;
            Vector3D plateAt = ahead + wm.Forward * 4.0 - up * 2.0;
            double g = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(plateAt).Length();
            // Drawn by the water shader when it is in use; otherwise with the lakes' glass look.
            string plateMat = Brand.WaterMaterial;
            if (ShaderBridge.InUse) plateMat = WaterSurfaces.Register("probe", plateAt, up, east, SheetLakes.LakeAmplitude * 3, g > 0.1 ? g : 9.81, 0.6).Material;
            var plate = Plate(12f, 48, (Vector3)east, (Vector3)up);
            uint c = RenderBridge.Show(Brand.ModelPrefix + "probe/plate/" + tag, plate, plateMat, plateAt);
            _ids.Add(c);
            _since.Restart(); _reported = false;
            Log.Line("probe: sent control (render id " + a + ") and water (render id " + b + ") at " + Fmt(ahead) + "; box " + box.Positions.Count + " vertices, " + box.Indices.Count / 3 + " triangles");
            return "probe: two 4 m boxes 10 m ahead -- LEFT is the control (game textures), RIGHT is the water material -- and a 12 m square of water below them drawn by the water shader (it should move). They go away in " + LifeSeconds + " s or with " + Brand.Command + " probe off.";
        }

        internal static void Tick()
        {
            if (!_since.IsRunning) return;
            if (!_reported && _since.ElapsedMilliseconds > 2000)
            {
                _reported = true;
                int seen = RenderBridge.ModelsSeen - _seenBefore;
                string s = "probe: the render thread saw " + seen + " of 3 probe models; " + RenderBridge.Status() + "; " + ShaderBridge.Status();
                Log.Line(s); Plugin.Say(s);
            }
            if (_since.ElapsedMilliseconds > LifeSeconds * 1000L) Stop();
        }

        internal static void Stop()
        {
            foreach (var id in _ids) RenderBridge.Hide(id);
            WaterSurfaces.Forget("probe");
            if (_ids.Count > 0) Log.Line("probe: removed");
            _ids.Clear();
            _since.Reset();
        }

        /// <summary>A flat square of n x n quads centred on the origin, both windings (the transparent pass
        /// culls back faces), normals up.</summary>
        internal static MeshData Plate(float size, int n, Vector3 east, Vector3 up)
        {
            var m = new MeshData();
            east = Vector3.Normalize(east); up = Vector3.Normalize(up);
            Vector3 north = Vector3.Cross(up, east);
            float step = size / n, h = size * 0.5f;
            for (int y = 0; y <= n; y++) for (int x = 0; x <= n; x++)
            {
                var p = east * (x * step - h) + north * (y * step - h);
                m.Positions.Add(p); m.Normals.Add(up); m.Tangents.Add(east);
                m.UV.Add(new Vector2((float)x / n, (float)y / n));
                m.Box.Include(p);
            }
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int a = x + (n + 1) * y, b = a + 1, c = a + n + 2, d = a + n + 1;
                m.Indices.Add(a); m.Indices.Add(b); m.Indices.Add(c);
                m.Indices.Add(a); m.Indices.Add(c); m.Indices.Add(d);
                m.Indices.Add(a); m.Indices.Add(c); m.Indices.Add(b);
                m.Indices.Add(a); m.Indices.Add(d); m.Indices.Add(c);
                m.Quads++;
            }
            return m;
        }

        /// <summary>A box centred on the origin, faces flat-shaded, aligned to the camera so it is seen square on.</summary>
        internal static MeshData Box(float size, Vector3 right, Vector3 up)
        {
            var m = new MeshData();
            right = Vector3.Normalize(right); up = Vector3.Normalize(up);
            Vector3 fwd = Vector3.Cross(up, right);
            var axes = new[] { right, -right, up, -up, fwd, -fwd };
            float h = size * 0.5f;
            foreach (var n in axes)
            {
                Vector3 t = Math.Abs(Vector3.Dot(n, up)) > 0.5f ? right : up;
                Vector3 bt = Vector3.Cross(n, t);
                int b0 = m.Positions.Count;
                var c = n * h;
                m.Positions.Add(c - t * h - bt * h); m.Positions.Add(c + t * h - bt * h);
                m.Positions.Add(c + t * h + bt * h); m.Positions.Add(c - t * h + bt * h);
                for (int k = 0; k < 4; k++) { m.Normals.Add(n); m.Tangents.Add(t); }
                m.UV.Add(new Vector2(0, 0)); m.UV.Add(new Vector2(1, 0)); m.UV.Add(new Vector2(1, 1)); m.UV.Add(new Vector2(0, 1));
                m.Indices.Add(b0); m.Indices.Add(b0 + 1); m.Indices.Add(b0 + 2);
                m.Indices.Add(b0); m.Indices.Add(b0 + 2); m.Indices.Add(b0 + 3);
                m.Quads++;
            }
            foreach (var p in m.Positions) m.Box.Include(p);
            return m;
        }

        static string Fmt(Vector3D v) { return "(" + v.X.ToString("0.0") + ", " + v.Y.ToString("0.0") + ", " + v.Z.ToString("0.0") + ")"; }
    }
}
