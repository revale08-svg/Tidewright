// THE WATER'S EFFECTS (0.9.0): Revale's visual5 for Hopeless Water (RevaleVisualSupport.cs, 2026-10-18), ported to
// Hydro's water. Nothing here touches the simulation or reads voxels; it reads Hydro's columns (WaterAt) and the
// near-water mesh Hydro already built this frame.
//
//   - receiver caustics: two triangles just past the near plane in the AdditiveBottom pass, which binds the
//     scene's depth; the shader rebuilds each lit opaque surface under the water from it and adds a soft,
//     animated, depth-faded caustic light (HW_ReceiverCaustics). Underwater, sun up, at most 22 m down.
//   - spray: one pool of 32 short-lived droplets, from a body moving through the water (motion-gated: an idle
//     swimmer makes none) and from steep crests of the near-water mesh within 24 m.
//   - wake froth: at most 12 patches of 3 x 3 points on the water's surface behind a moving body, expanding and
//     fading over 1.8 s, re-sampled about 15 times a second, dry corners left out.
//   - underwater wash: a blue-green wash over the view, eased in between 3 and 68 cm under, dimmer at night;
//     0.10.0 (Revale's visual8/9): stronger (about 38% near the surface toward 48% deep, x immersion), darker, with
//     the glow of sunlight scattered forward around the sun's apparent (refracted) direction (Henyey-Greenstein in
//     the shader; its strength rides in Reflectivity, the water's up in the sprite's normal).
//   - 0.10.0 suspended particulates (Revale's visual9, UnderwaterModel.cs): world-anchored soft dots within 7 m in
//     front of the eye, lit by the daylight left at their own depth, brighter toward the sun (marker -4.5).
//   - sun shafts are drawn by VolumeLook through Sprite (soft Gaussian beams, AdditiveBottom, depth-tested).
//   0.14.0, REVALE'S VISUAL14-43 (Hopeless Water visual43, 2026-10-21):
//   - the caustics reach a 50 m bed from a camera up to 60 m down (visual35), their sun and eye paths scaled by
//     /hydro attenuation (DirectLoss), and the dominant swell's local phase, bearing, wavenumber and height ride in their
//     billboard (visual36/37: the "carrier"; Hydro's from its own swell's peak component) so they move and focus with it;
//   - the underwater veil (visual33/34): a turquoise-to-blue-to-navy wash by depth, the eye's depth in Reflectivity so the
//     shader fogs the Snell boundary and the water path to distant terrain; the forward-scattered glow lobe is gone; a real
//     bolt above lights it briefly (at most once every 35 s);
//   - crest spray is off by default (visual42: randomly born white quads read as flashing caps); /hydro visualdebug spray;
//   - the particulates' light uses DirectLoss too; /hydro scatter (ScatteredLight) sets the fog's brightness.
//
// Markers the shader reads (AlphaCutout): -9 caustics, -7 wash, -6 shaft, -4.5 particulates, -4 spray, -3.5 wake froth. They are
// drawn only by Hydro's own shader patch: if Hopeless Water drew Hydro's water instead, its shader would take
// every marker under -0.5 for water, so nothing here is drawn unless Hydro owns the pixels.
//
// Each effect keeps a ladder of why it did not draw (the probe rule: every rejection has a counter), and the
// renderer's own queue is read back by BillboardProbe (what the engine received, by marker).
using System;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class Effects
    {
        internal static string MaterialName { get { return Brand.Prefix + "_Effects"; } }
        static MyStringId _mat, _froth;
        static bool _requested, _frothRequested, _causticsNoted;
        internal static string Fault;
        internal const float MarkCaustics = -9f, MarkWash = -7f, MarkShaft = -6f, MarkHelmet = -5.5f, MarkMote = -4.5f, MarkRain = -4.1f, MarkSpray = -4f, MarkWake = -3.5f;
        // 0.10.0, Revale's run settings (Hydro chat: immersion 0..2, motes 0..3, glow 0..1; they last the plugin run)
        internal static float Immersion = 1f;      // the underwater treatment's strength; 0 = the plain 0.9 fog, no wash, no motes
        internal static float MoteGain = 1f;        // particulate brightness/opacity
        // 0.14.0, Revale's visual31 (his /water attenuation and scatter; CHOSEN artistic controls, not a spectral model):
        internal static double DirectLoss = .8;     // the sun's and the eye path's extinction x this (0.2..2)
        internal static double ScatteredLight = 1.25;   // the underwater fog's brightness x this (0..2)
        internal static bool CrestSprayEnabled;     // visual42: off; /hydro visualdebug spray turns it back on for a comparison

        // the ladders
        internal static long CausticFrames, CausticSent, CausticDry, CausticShallow, CausticDeep, CausticSunLow, CausticNotReady;
        internal static long DropsSwimmer, DropsCrest, WakesBorn, WashFrames, WakesNoTexture, MoteFrames;
        internal static long GpuSent, QuadsHeld;   // QuadsHeld: frames the CPU quads were held back (no shader of Hydro's to round them)   // 2026-11-11 the swimmer's frames given to the GPU's particles instead
        internal static int LastDrops, LastWakeTris, LastSprites, LastShafts, LastMotes;

        /// <summary>The effects are drawn only by Hydro's own shader patch (see the header).</summary>
        internal static bool Ours { get { return Pixels.Active && Pixels.Shared && Fault == null; } }

        internal static bool Ready()
        {
            if (!Ours) return false;
            if (!_requested) { _mat = MyStringId.GetOrCompute(MaterialName); RenderHook.RequestTransparent(MaterialName, MakeMaterial); _requested = true; }
            return RenderHook.TransparentReady(MaterialName);
        }

        /// <summary>The wake's froth material: Revale's sea-foam texture (visual6), soft-particle scale 1.</summary>
        static bool FrothReady()
        {
            if (!Ours || Look.FoamPath == null) return false;
            if (!_frothRequested) { _froth = MyStringId.GetOrCompute(Look.FrothMaterialName); RenderHook.RequestTransparent(Look.FrothMaterialName, () => Make(Look.FrothMaterialName, Look.FoamPath)); _frothRequested = true; }
            return RenderHook.TransparentReady(Look.FrothMaterialName);
        }

        static MyTransparentMaterial MakeMaterial() { return Make(MaterialName, "Textures\\Particles\\WhiteBlock.dds"); }

        static MyTransparentMaterial Make(string name, string texture)
        {
            return new MyTransparentMaterial(MyStringId.GetOrCompute(name), MyTransparentMaterialTextureType.FileTexture,
                texture, texture,
                1f, false, false, Vector4.One, Vector4.Zero, Vector4.Zero, Vector4.One,
                false, false, useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f,
                alphaSaturation: 1f, reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }


        internal static void BeginFrame() { LastSprites = 0; LastShafts = 0; }

        /// <summary>Once a frame, from HydroSession.Draw, after the water is drawn.</summary>
        internal static void Draw(Region R)
        {
            if (Fault != null) return;
            try
            {
                var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                if (cam == null || R == null) return;
                Caustics(R, cam);
                SprayAndWakes(cam);
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("water effects: OFF for this run -- " + ex); }
        }

        // ------------------------------------------------------------------ caustics

        static void Caustics(Region R, VRage.ModAPI.IMyCamera cam)
        {
            CausticFrames++;
            Vector3D eye = cam.Position;
            var s = HydroSession.WaterAt(eye);
            if (!s.Hit) { CausticDry++; return; }
            if (s.Depth <= .05) { CausticShallow++; return; }
            // 0.14.0 (visual35): the receiver shader decides from each opaque pixel's depth whether sunlight still reaches it;
            // the camera's depth alone must not suppress a lit bed.
            if (s.Depth >= 60) { CausticDeep++; return; }
            Vector3 up = (Vector3)s.Up;
            if (Vector3.Dot(up, MySector.DirectionToSunNormalized) <= .08f) { CausticSunLow++; return; }
            if (!Ready()) { CausticNotReady++; return; }
            var wm = cam.WorldMatrix;
            double plane = Math.Max(.10, cam.NearPlaneDistance * 1.2);
            double hy = plane * Math.Tan(cam.FovWithZoom * .5) * 1.05;
            double aspect = cam.ViewportSize.Y > 0 ? cam.ViewportSize.X / cam.ViewportSize.Y : 16.0 / 9.0;
            Vector3D r = wm.Right * (hy * aspect), u = wm.Up * hy, c = eye + wm.Forward * plane;
            float code = Look.PhaseCode((Vector3)R.Up);
            float bearing, phase, waveK, waveAmp;
            Carrier(R, eye, code, out bearing, out phase, out waveK, out waveAmp);
            CausticTri(c - r - u, c + r - u, c + r + u, up, (float)s.Depth, code, bearing, phase, waveK, waveAmp);
            CausticTri(c - r - u, c + r + u, c - r + u, up, (float)s.Depth, code, bearing, phase, waveK, waveAmp);
            CausticSent++;
            if (!_causticsNoted) { _causticsNoted = true; Log.Line("water effects: receiver caustics submitted (2 AdditiveBottom triangles, 60 m view, the swell's carrier) -- submitted, not yet seen"); }
        }

        /// <summary>0.14.0 (Revale's visual36/37 carrier, Hydro's swell): the swell's peak component (Swell index 1, period Tp) at
        /// the eye -- its phase there, its heading in the phase frame (HW_Frame of the region's up), wavenumber and height
        /// (Swell.Unit x the column's Hs). Revale's shader takes the surface as amp sin(phase); Hydro's swell is amp cos(ph), so
        /// the phase sent is ph + pi/2. No swell: all zero, and the caustics keep their still, neutral pattern.</summary>
        internal static void Carrier(Region R, Vector3D eye, float phaseCode, out float bearing, out float phase, out float waveK, out float waveAmp)
        {
            bearing = phase = waveK = waveAmp = 0;
            var sw = HydroWeather.Swell; var hs = HydroWeather.Field.Hs;
            if (HydroWeather.Off || sw == null || !sw.On || hs == null) return;
            double gxp, gyp, gh;
            if (!R.ToGrid(eye, out gxp, out gyp, out gh)) return;
            int ci = (int)Math.Floor(gxp), cj = (int)Math.Floor(gyp);
            if (ci < 0 || cj < 0 || ci >= R.N || cj >= R.N || hs.Length != R.N * R.N) return;
            int cc = ci + R.N * cj;                       // as SwellAt indexes the field
            if (!(hs[cc] > 0)) return;
            const int i = 1;
            double px = gxp * R.Dx, py = gyp * R.Dx;      // the swell's plane metres (SwellAt: (i + 0.5) x Dx at a column's middle)
            double ph = sw.Kx[i] * px + sw.Ky[i] * py - sw.Om[i] * HydroWeather.Now + Swell.Phase0[i];
            Vector3 dirWorld = (Vector3)(R.E1 * sw.Kx[i] + R.E2 * sw.Ky[i]);
            Vector3 t1, t2; Look.Frame(Look.PhaseUp(phaseCode), out t1, out t2);
            bearing = (float)Math.Atan2(Vector3.Dot(dirWorld, t2), Vector3.Dot(dirWorld, t1));
            double k = Math.Sqrt(sw.Kx[i] * sw.Kx[i] + sw.Ky[i] * sw.Ky[i]);
            phase = (float)(ph + Math.PI / 2 - 2 * Math.PI * Math.Floor((ph + Math.PI / 2) / (2 * Math.PI)));
            waveK = (float)k;
            waveAmp = (float)(Swell.Unit * hs[cc]);
        }

        static void CausticTri(Vector3D a, Vector3D b, Vector3D c, Vector3 up, float depth, float phaseFrame, float bearing, float phase, float waveK, float waveAmp)
        {
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.Position0 = a; bb.Position1 = b; bb.Position2 = c; bb.Position3 = a;
            bb.UV0 = bb.UV1 = bb.UV2 = new Vector2(waveK, 0);
            bb.Normal0 = up;
            // 0.14.0: Revale's visual43 caustic billboard, field for field: the direct-light control, the carrier's bearing and
            // phase, the eye's depth; the phase frame in Reflectivity; the carrier's height in SoftParticleDistanceScale.
            bb.Color = new Vector4((float)DirectLoss, bearing, phase, depth);
            bb.AlphaCutout = MarkCaustics;
            bb.Reflectivity = phaseFrame;
            bb.SoftParticleDistanceScale = waveAmp;
            bb.BlendType = MyBillboard.BlendTypeEnum.AdditiveBottom;
            bb.Material = _mat; bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1; bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
            bb.DistanceSquared = .0625f;
            MyRenderProxy.AddBillboard(bb);
            LastSprites++;
        }

        // ------------------------------------------------------------------ sprites

        internal static void Sprite(Vector3D centre, Vector3D right, Vector3D up, Vector4 color, bool shaft, float marker = 0, float pattern = 0, Vector3? normal = null)
        {
            if (!Ready()) return;
            SpriteTri(centre - right - up, centre + right - up, centre + right + up, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), color, shaft, marker, pattern, normal);
            SpriteTri(centre - right - up, centre + right + up, centre - right + up, new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 1), color, shaft, marker, pattern, normal);
            if (shaft) LastShafts++;
        }

        static float SpriteSoft = 1f;
        static void SpriteTri(Vector3D a, Vector3D b, Vector3D c, Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector4 color, bool shaft, float marker, float pattern = 0, Vector3? normal = null)
        {
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.Position0 = a; bb.Position1 = b; bb.Position2 = c; bb.Position3 = a;
            bb.UV0 = uv0; bb.UV1 = uv1; bb.UV2 = uv2; bb.Normal0 = normal ?? Vector3.Up;   // 0.10.0: the wash carries the water's up here
            bb.Color = color; bb.AlphaCutout = marker != 0 ? marker : (shaft ? MarkShaft : MarkSpray); bb.Reflectivity = pattern;   // the wake's crop seed (visual6)
            bb.BlendType = shaft ? MyBillboard.BlendTypeEnum.AdditiveBottom : MyBillboard.BlendTypeEnum.Standard;
            bb.Material = marker == MarkWake ? _froth : _mat; bb.ColorIntensity = 1; bb.CustomViewProjection = -1; bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom; bb.SoftParticleDistanceScale = SpriteSoft;   // 2026-10-31: 1, or the particles' water look (UnderParticles.LookCode)
            var cam = MyAPIGateway.Session.Camera;
            bb.DistanceSquared = (float)Vector3D.DistanceSquared((a + b + c) / 3, cam.Position);
            MyRenderProxy.AddBillboard(bb);
            LastSprites++;
        }

        // ------------------------------------------------------------------ wakes

        sealed class Wake
        {
            internal Vector3D Centre, Right, Forward;
            internal readonly Vector3D[] Vertices = new Vector3D[9];
            internal readonly bool[] Wet = new bool[9];
            internal float Life, Total, Pattern;
            internal double NextSample;
        }
        internal const int MaxWakes = 12, MaxDrops = 32;
        static readonly Wake[] _wakes = MakeWakes();
        static Wake[] MakeWakes() { var a = new Wake[MaxWakes]; for (int i = 0; i < a.Length; i++) a[i] = new Wake(); return a; }
        static int _wakeSerial;
        static double _nextWake;

        static void BirthWake(Vector3D pos, Vector3D up, Vector3D direction, double time)
        {
            if (time < _nextWake) return;
            _nextWake = time + .18;
            var w = _wakes[_wakeSerial++ % _wakes.Length];
            w.Centre = pos; w.Right = Vector3D.Normalize(Vector3D.Cross(up, direction));
            w.Forward = Vector3D.Cross(w.Right, up); w.Pattern = (_wakeSerial * 73) % 251 + 1; w.Life = w.Total = 1.8f; w.NextSample = 0;
            WakesBorn++;
        }

        static void DrawWakes(double time, double dt, Vector3D eye)
        {
            LastWakeTris = 0;
            if (!FrothReady()) { if (Look.FoamPath == null) WakesNoTexture++; return; }
            foreach (var w in _wakes)
            {
                if (w.Life <= 0) continue;
                w.Life -= (float)dt;
                if (Vector3D.DistanceSquared(w.Centre, eye) > 1600) continue;
                float age = w.Total - w.Life, radius = .38f + age * .26f;
                if (time >= w.NextSample)
                {
                    w.NextSample = time + .066;
                    for (int j = 0; j < 9; j++)
                    {
                        var p = w.Centre + w.Right * ((j % 3 - 1) * radius) + w.Forward * ((j / 3 - 1) * radius * 1.4);
                        var water = HydroSession.WaterAt(p);
                        w.Wet[j] = water.Hit;
                        w.Vertices[j] = water.Hit ? p + water.Up * (water.Depth + .018) : p;
                    }
                }
                var up = Vector3D.Cross(w.Forward, w.Right);
                float light = .18f + 1.2f * Math.Max(0, Vector3.Dot((Vector3)up, MySector.DirectionToSunNormalized));
                float fade = Math.Min(1, age / .12f) * Math.Max(0, w.Life / w.Total);
                var color = new Vector4(light, light, light, .88f * fade);
                for (int j = 0; j < 2; j++)
                    for (int i = 0; i < 2; i++)
                    {
                        int a = i + j * 3, b = a + 1, c = a + 4, d = a + 3;
                        if (!w.Wet[a] || !w.Wet[b] || !w.Wet[c] || !w.Wet[d]) continue;
                    if (HopelessWater.GridWaterMask.IntersectsFoamPatch(w.Vertices[a], w.Vertices[b], w.Vertices[c], w.Vertices[d])) continue;
                        var ua = new Vector2(i * .5f, j * .5f); var ub = ua + new Vector2(.5f, 0);
                        var uc = ua + new Vector2(.5f, .5f); var ud = ua + new Vector2(0, .5f);
                        SpriteTri(w.Vertices[a], w.Vertices[b], w.Vertices[c], ua, ub, uc, color, false, MarkWake, w.Pattern);
                        SpriteTri(w.Vertices[a], w.Vertices[c], w.Vertices[d], ua, uc, ud, color, false, MarkWake, w.Pattern);
                        LastWakeTris += 2;
                    }
            }
        }

        /// <summary>How strong the underwater wash is at a camera depth (game-free; NearCheck/EffectsCheck read it).</summary>
        internal static float UnderwaterBlend(bool hit, double depth)
        {
            // 0.10.0, Revale's visual8: eased in over 3-68 cm, about 38% near the surface rising toward 48% deep, x immersion
            // (capped at 60%); was 22% over 3-48 cm.
            if (!hit || depth <= .03) return 0;
            float b = (float)Math.Min(1, (depth - .03) / .65);
            float density = .38f + .10f * (1 - (float)Math.Exp(-Math.Max(0, depth - 1) / 12));
            return Math.Min(.60f, density * Immersion) * b * b * (3 - 2 * b);
        }

        static double _nextUnderwaterFlash, _underwaterFlashEnd;
        static float _underwaterFlashStrength;
        static void UnderwaterWash(VRage.ModAPI.IMyCamera cam)
        {
            if (HopelessWater.GridWaterMask.Contains(cam.Position)) return;
            var water = HydroSession.WaterAt(cam.Position);
            if (HopelessWorlds.DryRoom.Easing) water.Depth = HopelessWorlds.DryRoom.Level;
            if (!water.Hit) return;
            float alpha = UnderwaterBlend(water.Hit, water.Depth);
            if (Math.Abs(water.Depth) < 0.45)
                alpha = Math.Max(alpha, (float)(0.06 * (1.0 - Math.Abs(water.Depth) / 0.45) * Immersion));
            if (alpha <= 0) return;
            float day = .18f + .82f * Math.Max(0, Vector3.Dot((Vector3)water.Up, MySector.DirectionToSunNormalized));
            double plane = Math.Max(.1, cam.NearPlaneDistance * 1.2), half = plane * Math.Tan(cam.FovWithZoom * .5) * 1.03;
            double aspect = cam.ViewportSize.X / Math.Max(1, cam.ViewportSize.Y);
            var wm = cam.WorldMatrix;
            var up = water.Up.LengthSquared() > .25 ? Vector3D.Normalize(water.Up) : Vector3D.Zero;
            // 0.14.0, Revale's visual31/34: an exploration-led palette -- luminous turquoise near the surface, blue at diving
            // depth, then a restrained navy in the deep; smooth transitions keep the waterline and vertical travel free of bands.
            float middle = Math.Max(0, Math.Min(1, ((float)water.Depth - 2f) / 12f));
            float deep = Math.Max(0, Math.Min(1, ((float)water.Depth - 20f) / 35f));
            var tint = Vector3.Lerp(new Vector3(.012f, .10f, .13f), new Vector3(.008f, .045f, .105f), middle);
            tint = Vector3.Lerp(tint, new Vector3(.003f, .016f, .055f), deep) * day;
            // A bolt above lights the water column as a brief cool, scattered flash, synchronized to the game's own bolt list.
            float flash = LightningLight.Find(cam.Position, HydroSession.Time);
            double now = HydroSession.Time;
            if (flash > 0 && now >= _nextUnderwaterFlash)
            {
                _underwaterFlashStrength = Math.Min(1f, (float)Math.Floor(flash / 1048576f) / 7f);
                _underwaterFlashEnd = now + .16;
                _nextUnderwaterFlash = now + 35;
            }
            if (now < _underwaterFlashEnd)
                tint += new Vector3(.12f, .18f, .24f) * _underwaterFlashStrength * (float)Math.Min(1, (_underwaterFlashEnd - now) / .12);
            // The veil (HW_VisualSprite, marker -7): the eye's depth in Reflectivity, the water's up in the sprite normal.
            Sprite(cam.Position + wm.Forward * plane, wm.Right * (half * aspect), wm.Up * half,
                new Vector4(tint, alpha), false, MarkWash, (float)Math.Min(10000, water.Depth), (Vector3)up);
            WashFrames++;
        }

        // Suspended particulates (Revale's visual9, UnderwaterModel): world-anchored soft dots, lit by what is left of
        // the daylight at their own depth. Marker -4.5 selects the round-dot shape (HW_VisualSprite).
        // 2026-10-31: the particulates, and the flecks and the breath, are made on the GPU now (worlds/UnderParticles; BillboardWater.hlsli
        // HW_UnderParticles; owner: "It should only be on the gpu because that is where the shaders live"). Revale's world-anchored field
        // and its rules are kept in the shader; the game thread only sends the one full-screen sprite carrying the frame's constants
        // (it placed and sent ~180 sprites a frame here before). LastMotes is now 1 while that sprite is sent.
        static void UnderwaterMotes(VRage.ModAPI.IMyCamera cam)
        {
            LastMotes = 0;
            if (Immersion <= 0 || !UnderParticles.Any(MoteGain) || !Ready() ||
                HopelessWater.GridWaterMask.Contains(cam.Position)) return;   // 2026-10-31: also for the GPU shafts alone
            var water = HydroSession.WaterAt(cam.Position);
            if (HopelessWorlds.DryRoom.Easing) water.Depth = HopelessWorlds.DryRoom.Level;
            bool camIn = water.Hit && water.Depth >= .25 && water.Up.LengthSquared() >= .25;
            var o = WaterOptics.FrameOpticsOrDefault();
            UnderParticles.LookCode = 1f;
            if (!camIn)
            {
                // 2026-10-31 THIRD PERSON ABOVE THE WATER (owner: "everything needs to work in 3rd person as well"): the body's water,
                // seen from over it -- the eye's signed depth goes negative and the water's own look rides in the sprites (UnderParticles)
                var c0 = MySession.Static == null ? null : MySession.Static.LocalCharacter;
                if (c0 == null || c0.IsDead || c0.Parent != null) return;
                Vector3D bp = c0.WorldMatrix.Translation + c0.WorldMatrix.Up * UnderParticles.BodyMid;
                if (HopelessWater.GridWaterMask.Contains(bp) || Vector3D.DistanceSquared(bp, cam.Position) > 60 * 60) return;
                var bw = HydroSession.WaterAt(bp);
                if (!bw.Hit || bw.Depth < .05 || bw.Up.LengthSquared() < .25 || bw.Liquid != 0) return;
                double eyeS = UnderParticles.SignedEyeDepth(cam.Position, bp, bw.Depth, bw.Up);
                if (eyeS >= .25) return;                                  // the camera is in this water after all (its own sample missed)
                o = HydroSession.OpticsAt(bp, bw);
                Vector3D sunD = (Vector3D)Sandbox.Game.World.MySector.DirectionToSunNormalized;
                UnderParticles.LookCode = UnderParticles.AboveLook(o, bw.Depth, Vector3D.Dot(sunD, Vector3D.Normalize(bw.Up)),
                    HydroSession.SectorSunIntensity() ?? (float)WaterOptics.DefaultSun, ScatteredLight, DirectLoss);
                water = bw; water.Depth = eyeS;
                UnderParticles.AboveFrames++;
            }
            long t0 = UnderParticles.Begin();
            double speed = 0, headDepth = -1; bool standing = false, sealedSuit = false;
            Vector3D? body = null; Vector3D visor = Vector3D.Zero, pack = Vector3D.Zero;   // 2026-10-31: the body's anchors, not the camera's
            var ch = MySession.Static == null ? null : MySession.Static.LocalCharacter;
            if (ch != null && !ch.IsDead && ch.Parent == null)
            {
                if (ch.Physics != null)
                {
                    speed = ((Vector3D)ch.Physics.LinearVelocity - water.Current).Length();
                    standing = ch.Physics.CharacterProxy != null && ch.Physics.CharacterProxy.Supported;
                }
                sealedSuit = ch.OxygenComponent != null && ch.OxygenComponent.HelmetEnabled;
                MatrixD head = ch.GetHeadMatrix(true, true, false, false, false), cw = ch.WorldMatrix;
                var hs = HydroSession.WaterAt(head.Translation);
                headDepth = hs.Hit ? hs.Depth : -1;
                if (HopelessWorlds.DryRoom.Easing) headDepth = HopelessWorlds.DryRoom.Level;
                visor = head.Translation + head.Backward * UnderParticles.MouthBack + head.Down * UnderParticles.MouthDown;   // the mouth (measured)
                body = cw.Translation + cw.Up * UnderParticles.BodyMid;
            }
            Vector4 color; Vector3 normal; Vector2 uv; float refl;
            if (ch != null && ch.Physics != null) UnderParticles.BodyVelocity = (Vector3D)ch.Physics.LinearVelocity;   // 2026-10-31 stage 2: the entry burst
            if (ch != null && !ch.IsDead && ch.Parent == null) { UnderParticles.JetThrust = ch.JetpackComp != null ? ch.JetpackComp.FinalThrust.Length() : 0; UnderParticles.JetThrustMax = Math.Max(UnderParticles.JetThrustMax, UnderParticles.JetThrust); UnderParticles.JetRunning = ch.JetpackRunning && ch.JetpackComp != null && ch.JetpackComp.FinalThrust.LengthSquared() > 1f;   /* 2026-10-31: only while it pushes gas -- Running alone is just switched on (it stays on while swimming; the log showed the stream on at 0.08 m/s) */ UnderParticles.JetPack = ch.WorldMatrix.Translation + ch.WorldMatrix.Up * 1.32 + ch.WorldMatrix.Backward * 0.26; }   // stage 3: the pack (Revale's place)
            if (ch != null && !ch.IsDead && ch.Parent == null && ch.CurrentWeapon != null && ch.CurrentWeapon.IsShooting)   // stage 4: a hand tool at work
            {
                var gun = ch.CurrentWeapon;
                var weld = gun as Sandbox.Game.Weapons.MyWelder; var grind = gun as Sandbox.Game.Weapons.MyAngleGrinder; var drill = gun as Sandbox.Game.Weapons.MyHandDrill;
                if (weld != null && weld.HasHitBlock) { UnderParticles.ToolKind = 1; UnderParticles.ToolAt = weld.GetMuzzlePosition(); }
                else if (grind != null && grind.HasHitBlock) { UnderParticles.ToolKind = 2; UnderParticles.ToolAt = grind.GetMuzzlePosition(); }
                else if (drill != null && drill.IsDrillingAnObject) { UnderParticles.ToolKind = 3; UnderParticles.ToolAt = drill.GetMuzzlePosition(); }
            }
            UnderParticles.Constants(cam.Position, water.Up, water.Depth, water.Current, HydroSession.Time, o, MoteGain, speed, standing, sealedSuit, headDepth,
                                     out color, out normal, out uv, out refl, body, visor, pack);
            SpriteSoft = UnderParticles.LookCode;   // 2026-10-31: the water's look for every particle sprite below (1: the frame's fog)
            double plane = Math.Max(.1, cam.NearPlaneDistance * 1.15), half = plane * Math.Tan(cam.FovWithZoom * .5) * 1.03;   // in front of the wash
            double aspect = cam.ViewportSize.X / Math.Max(1, cam.ViewportSize.Y);
            var wm = cam.WorldMatrix;
            Vector3D centre = cam.Position + wm.Forward * plane, right = wm.Right * (half * aspect), upS = wm.Up * half;
            SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, uv, uv, uv, color, false, UnderParticles.Marker, refl, normal);
            SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, uv, uv, uv, color, false, UnderParticles.Marker, refl, normal);
            if (UnderParticles.ShaftsOn && camIn)
            {
                SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, uv, uv, uv, color, true, UnderParticles.ShaftMarker, refl, normal);
                SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, uv, uv, uv, color, true, UnderParticles.ShaftMarker, refl, normal);
            }
            LastMotes = 1; MoteFrames++;
            Vector4 bc; Vector2 buv; float brefl;
            if (UnderParticles.BodyConstants(cam.Position, water.Up, water.Depth, out bc, out buv, out brefl))
            {
                SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, buv, buv, buv, bc, false, UnderParticles.BodyMarker, brefl, normal);
                SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, buv, buv, buv, bc, false, UnderParticles.BodyMarker, brefl, normal);
                LastMotes = 2;
            }
            for (int ei = 0; ei < UnderParticles.EventCount; ei++)
            {
                Vector4 ec; Vector2 euv; float erefl; Vector3 en;
                if (!UnderParticles.EventConstants(ei, cam.Position, water.Up, water.Depth, HydroSession.Time, out ec, out euv, out erefl, out en)) continue;
                SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, euv, euv, euv, ec, false, UnderParticles.EventMarker, erefl, en);
                SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, euv, euv, euv, ec, false, UnderParticles.EventMarker, erefl, en);
            }

            {   // stage 4: the welder's arc lights the water -- the tool's event again, through the additive path (UnderParticles.ArcMarker)
                Vector4 ac; Vector2 auv; float arefl; Vector3 an;
                if (UnderParticles.ArcBurning && UnderParticles.EventConstants(6, cam.Position, water.Up, water.Depth, HydroSession.Time, out ac, out auv, out arefl, out an))
                {
                    SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, auv, auv, auv, ac, true, UnderParticles.ArcMarker, arefl, an);
                    SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, auv, auv, auv, ac, true, UnderParticles.ArcMarker, arefl, an);
                }
            }
            SpriteSoft = 1f;
            UnderParticles.End(t0, o, color, uv, HydroSession.Time);
        }

        // ------------------------------------------------------------------ spray

        struct Drop { internal Vector3D Pos, Velocity, Up; internal float Life, Total, Size; }
        static readonly Drop[] _drops = new Drop[MaxDrops];
        static double _sprayTime, _nextSpray, _nextCrest;
        static int _serial, _crestCursor;

        /// <summary>Crest spray from the near water's finest level (Revale: "reuse already computed vertices"): every
        /// 0.12 s at most 24 of its corners are looked at and at most two droplets born, from a corner within 24 m
        /// of the camera, on water at least 12 cm deep, standing 2.5 cm or more over its four neighbours and
        /// steep (slope squared over 0.035). No new water queries.</summary>
        internal static void CrestSpray(Region R, SurfaceMesh m, Vector3D eye)
        {
            double time = HydroSession.Time;
            if (!CrestSprayEnabled) return;                  // 0.14.0 (Revale's visual42): off unless asked for
            if (Fault != null || m == null || m.Ci1 < m.Ci0 || !Ready() || time < _nextCrest) return;
            _nextCrest = time + .12;
            int M = m.M, s = m.Stride, n = M * M, born = 0;
            for (int k = 0; k < 24 && born < 2; k++)
            {
                _crestCursor = (_crestCursor + 137) % n;
                int v = _crestCursor, ci = v % M, cj = v / M;
                if (ci <= m.Ci0 || cj <= m.Cj0 || ci >= m.Ci1 || cj >= m.Cj1) continue;
                if (m.Kind[v] != SurfaceMesh.Real || m.Depth[v] < .12f) continue;
                int[] nb = { v - 1, v + 1, v - M, v + M }; double mean = 0; bool all = true;
                foreach (int q in nb) { if (m.Kind[q] != SurfaceMesh.Real) { all = false; break; } mean += m.H[q]; }
                if (!all) continue;
                double height = m.H[v] - mean / 4;
                double slope2 = m.Gx[v] * m.Gx[v] + m.Gy[v] * m.Gy[v];
                if (height < .025 || slope2 < .035) continue;
                int ck = ci * s + (R.N + 1) * cj * s; Vector3D dir = R.CornerDir[ck];
                Vector3D pos = R.CornerPoint(ck, m.H[v]);   // 2026-11-10 ring mode
                if (Vector3D.DistanceSquared(pos, eye) > 24 * 24 || Vector3D.Dot(eye - pos, dir) < 0) continue;
                Vector3D slope = R.E1 * m.Gx[v] + R.E2 * m.Gy[v];
                int j = _serial++ % _drops.Length;
                _drops[j] = new Drop { Pos = pos + dir * .025, Up = dir, Velocity = dir * 1.6 + slope * 2, Life = .65f, Total = .65f, Size = .085f };
                born++; DropsCrest++;
            }
        }

        static void SprayAndWakes(VRage.ModAPI.IMyCamera cam)
        {
            if (!Ready()) return;
            double time = HydroSession.Time;
            if (time < _sprayTime) { Array.Clear(_drops, 0, _drops.Length); foreach (var wk in _wakes) wk.Life = 0; _nextWake = _nextSpray = _nextCrest = 0; }
            double dt = Math.Max(0, Math.Min(.05, time - _sprayTime)); _sprayTime = time;
            UnderwaterWash(cam);
            UnderwaterMotes(cam);
            // 2026-11-11 the Overlord saw BOXES fly up from Hydro's water: these drops and froth patches are plain quads that only Hydro's own
            // shader patch turns round (markers -4 / -3.5). When Waters' GPU program draws Hydro's water (GpuHydro, mode 5) nothing turns
            // them, so they are never drawn then; the GPU's diffuse particles (GpuDiffuseFx) take the swimmer instead (below).
            bool cpuLook = !HopelessWater.GpuDiffuseFx.Take && HopelessWater.GpuWater.HydroDrawn == 0;
            if (!cpuLook) { foreach (var wk in _wakes) wk.Life = 0; Array.Clear(_drops, 0, _drops.Length); QuadsHeld++; }
            else DrawWakes(time, dt, cam.Position);
            var ch = MyAPIGateway.Session.Player == null ? null : MyAPIGateway.Session.Player.Character;
            if (ch != null && ch.Physics != null && time >= _nextSpray)
            {
                _nextSpray = time + .065;
                var pos = ch.GetPosition(); var w = HydroSession.WaterAt(pos);
                if (w.Hit && HopelessWater.GridWaterMask.ExcludesCharacter(pos, w.Up, w.Depth)) w.Hit = false;
                // Through the water: Hydro's water moves, so a body carried by a river makes no wake of its own.
                var vel = (Vector3D)ch.Physics.LinearVelocity - (w.Hit ? w.Current : Vector3D.Zero);
                var lateral = w.Hit ? vel - w.Up * Vector3D.Dot(vel, w.Up) : Vector3D.Zero;
                double speed = lateral.Length();
                bool near = Vector3D.DistanceSquared(pos, cam.Position) < 1600;
                // 2026-11-11 (the Overlord: "use the new particles"): the GPU's diffuse particles take the swimmer's spray and froth
                // (HopelessWater.GpuDiffuseFx, D_BSpawn: [I12]'s potentials from its speed through the water, Watson's spread at the bow;
                // the froth is the foam they leave on the water, carried by its current). The CPU drops and patches below stand down.
                if (HopelessWater.GpuDiffuseFx.Take)
                {
                    if (w.Hit && w.Depth > 0 && w.Depth < 1.75 && speed > 1e-3)
                        HopelessWater.GpuDiffuseFx.Body(ch.EntityId, pos + w.Up * w.Depth + lateral / speed * 0.3, w.Centre, HopelessWater.GpuDiffuseFx.PlaneDepth, w.Current, lateral, 0.22);   // the torso's waterline (Water's GpuWakeSources: 0.6 x 0.44 m)
                    near = false; GpuSent++;
                }
                if (!cpuLook) near = false;
                if (w.Hit && w.Depth > .15 && w.Depth < 2 && speed > .25 && near)
                    BirthWake(pos + w.Up * w.Depth, w.Up, lateral / speed, time);
                if (w.Hit && w.Depth > .15 && w.Depth < 2 && speed > .8 && near)
                {
                    for (int k = 0; k < 2; k++)
                    {
                        int j = _serial++ % _drops.Length;
                        double a = _serial * 2.399963;
                        var side = ch.WorldMatrix.Right * Math.Cos(a) + ch.WorldMatrix.Forward * Math.Sin(a);
                        _drops[j] = new Drop { Pos = pos + w.Up * (w.Depth + .025) + side * .25,
                            Velocity = lateral * .22 + side * .9 + w.Up * (1.8 + .4 * Math.Sin(a)), Up = w.Up,
                            Life = .8f, Total = .8f, Size = .12f + (_serial % 4) * .025f };
                        DropsSwimmer++;
                    }
                }
            }
            int alive = 0;
            for (int j = 0; j < _drops.Length; j++)
            {
                if (_drops[j].Life <= 0) continue;
                var d = _drops[j]; d.Life -= (float)dt; d.Velocity -= d.Up * (9.81 * dt); d.Pos += d.Velocity * dt; _drops[j] = d;
                if (d.Life <= 0 || HopelessWater.GridWaterMask.Contains(d.Pos)) continue;
                alive++;
                float fade = Math.Max(0, Math.Min(1, d.Life / .18f)) * Math.Min(1, (d.Total - d.Life) / .06f);
                float daylight = Math.Max(0, Vector3.Dot((Vector3)d.Up, MySector.DirectionToSunNormalized));   // planetary up, never the camera's
                float light = .16f + 1.15f * daylight;
                Sprite(d.Pos, cam.WorldMatrix.Right * d.Size, cam.WorldMatrix.Up * (d.Size * 1.5), new Vector4(light, light, light, .95f * fade), false);
            }
            LastDrops = alive;
        }

        internal static string Status()
        {
            if (Fault != null) return "effects OFF (" + Fault + ")";
            if (!Ours) return "effects: not drawn (" + (Pixels.Owner == "Hopeless Water" ? "Hopeless Water draws the pixels and does not know them" : "the water shader is not active") + ")";
            return "effects: caustics sent " + CausticSent + " of " + CausticFrames + " frames (not: " + CausticDry + " above water / no column, " + CausticShallow + " under 5 cm, " + CausticDeep + " over 60 m, "
                 + CausticSunLow + " sun low, " + CausticNotReady + " material not ready); spray " + LastDrops + " in the air (born " + DropsSwimmer + " by a body, " + DropsCrest + " from crests); wakes born " + WakesBorn
                 + " (" + LastWakeTris + " triangles now); wash " + WashFrames + " frames; particulates " + LastMotes + " now (" + MoteFrames + " frames); shafts " + LastShafts + " now; " + LastSprites + " effect triangles this frame"
                 + "; immersion " + Immersion.ToString("0.##") + ", motes " + MoteGain.ToString("0.##") + ", attenuation " + DirectLoss.ToString("0.##") + ", scatter " + ScatteredLight.ToString("0.##")
                 + ", crest spray " + (CrestSprayEnabled ? "on" : "off") + ", visualdebug " + Look.DebugMask + ", swimmer frames to the GPU particles " + GpuSent + ", CPU quads held back " + QuadsHeld;
        }
    }
}
