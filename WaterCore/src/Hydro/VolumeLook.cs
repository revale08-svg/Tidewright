// UNDER THE SURFACE: sun shafts and bubbles in the water around the eye. Hopeless Water 0.6.3's VolumeLook
// (Revale's look pass, 2026-10-16), carried into Hopeless Hydro 0.3.1 for Hydro's own water: the water at
// the eye is HydroSession.WaterAt (the column under the eye), the time is the simulation's. As merged into
// Hopeless Water, with three changes: a fault is logged once and switches this off for the run instead of
// being swallowed every frame; the bubble material is added on the render thread (RenderBridge's queue)
// rather than from the game thread; and nothing is drawn until that material is ready.
//
// Shafts: 16 thin MissileGlare billboards along the sun's direction, additive, faint side-on and dimmer
// still looking along them (Revale chose the brightness in play). Not drawn with the sun under ~0.08 of up.
// Bubbles: one cell of the game's Atlas_F_01 (Bubbles01: 32 x 32 atlas, row 20, column 0), each born at a
// world position, rising and drifting on its own, re-born when it surfaces or falls 32 m behind; and from
// the jetpack (the pack is 1.32 m up and 0.26 m back from the character's feet) every 0.09 s it runs.
// Rejected in play and kept out (Revale's list): fish (no free mesh), stock bubble particles (die after a
// metre), bubbles rebuilt around the camera (they followed you), a wide second shaft billboard (discs).
using System;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class VolumeLook
    {
        const int Shafts = 16;
        const int Bubbles = 48;
        const int JetBubbles = 16;
        const float CellUV = 1f / 32f;
        const double Far = 32.0;

        struct Mote
        {
            public Vector3D Pos;
            public Vector3D Up;
            public Vector3D Drift;
            public double Speed;
            public double Left;
            public float Size;
            public bool On;
        }

        static MyStringId _bubble;
        static MyStringId _shaft;
        static bool _ids;
        static Mote[] _motes;
        static Mote[] _jets;
        static double _lastTime;
        static double _nextJet;
        internal static string Fault;
        internal static string BubbleMaterial { get { return Brand.Prefix + "_AquariumBubble"; } }

        internal static void Draw()
        {
            if (Fault != null) return;
            try
            {
                if (MyAPIGateway.Session == null || MyAPIGateway.Session.Camera == null)
                    return;
                IMyCamera camera = MyAPIGateway.Session.Camera;
                Vector3D eye = camera.Position;
                HydroSession.Sample sample = HydroSession.WaterAt(eye);
                if (HopelessWorlds.DryRoom.Easing) sample.Depth = HopelessWorlds.DryRoom.Level;
                if (!sample.Hit || sample.Depth < 0.2 || sample.Up.LengthSquared() < 0.25)
                    return;
                if (!EnsureSprites()) return;
                Vector3D up = Vector3D.Normalize(sample.Up);
                Vector3D look = camera.WorldMatrix.Forward;
                if (look.LengthSquared() < 1e-6)
                    look = up;
                else
                    look = Vector3D.Normalize(look);
                Vector3 sun3 = MySector.DirectionToSunNormalized;
                Vector3D sun = new Vector3D(sun3.X, sun3.Y, sun3.Z);
                if (sun.LengthSquared() < 1e-6)
                    sun = up;
                else
                    sun = Vector3D.Normalize(sun);
                double time = HydroSession.Time;
                Vector3D hint = Math.Abs(up.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);
                Vector3D side = Vector3D.Normalize(Vector3D.Cross(up, hint));
                Vector3D fwd = Vector3D.Cross(side, up);
                double dt = time - _lastTime;
                if (dt < 0.0 || dt > 0.25)
                    dt = 0.016;
                _lastTime = time;
                // 2026-10-31 STAGE 3 (owner: "It should only be on the gpu"): the 48 random bubbles round the eye and the 16 jetpack bubbles were
                // placed one by one here each frame; the water shader draws them now -- gas seeps from fixed vents on the bed (HW_Seeps) and the
                // jetpack's stream (HW_UnderEvent kind 3). BubblesAt / JetpackAt are kept for reference and not called.
                if (Effects.Ours) HelmetCone(eye, up, sample.Depth);     // 0.14.0 (Revale's visual33)
                float sunAbove = (float)Vector3D.Dot(sun, up);
                if (sunAbove < 0.08f)
                    return;
                // The side view in the playtest is the brightness to keep. Looking along
                // the ray stacks the additive cores, so that view is dimmed to match.
                float toward = (float)Math.Max(0.0, Vector3D.Dot(look, sun));
                if (Effects.Ours)
                {
                    // 0.9.0, Revale's visual3/4: dimmer looking along them, fading with depth and eased in under the first metre.
                    float gain = sunAbove * (1f - 0.45f * toward) * (float)Math.Exp(-sample.Depth * .065) * (float)Math.Min(1, (sample.Depth - .2) / .8);
                    // 2026-10-31: the water shader draws the shafts per pixel (HW_UnderShafts, from the particle sprite's constants; owner:
                    // "It should only be on the gpu"); these CPU billboards (49 a frame) stand down. Bubbles, jetpack bubbles and the helmet
                    // cone above stay. /hydro shafts off turns the GPU ones off; the CPU ones stay off.
                    // (Beams below is kept for reference and not called.)
                }
                else
                {
                    float gain = sunAbove * (1f - 0.62f * toward);
                    ShaftsAt(eye, up, sun, sample.Depth, time, gain);     // without Hydro's own shader: the 0.6.3 glare shafts
                }
            }
            catch (Exception ex)
            {
                Fault = ex.Message;
                Log.Line("under the surface (shafts and bubbles): switched OFF for this run -- " + ex);
            }
        }

        static bool EnsureSprites()
        {
            if (!_ids)
            {
                _bubble = MyStringId.GetOrCompute(BubbleMaterial);
                _shaft = MyStringId.GetOrCompute("MissileGlare");
                // Atlas_F_01 is 32 by 32. Bubbles01 starts at frame 640 (row 20). One cell, square.
                RenderHook.RequestTransparent(BubbleMaterial, () => Cell(_bubble, 0, 20));
                _ids = true;
            }
            return RenderHook.TransparentReady(BubbleMaterial);
        }

        static MyTransparentMaterial Cell(MyStringId id, int col, int row)
        {
            var mat = new MyTransparentMaterial(
                id, MyTransparentMaterialTextureType.FileTexture,
                "Textures\\Particles\\Atlas_F_01_ca.dds", "Textures\\Particles\\Atlas_F_01_ca.dds",
                1f, false, false,
                Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0.1f, gloss: 0.4f, glossTextureAdd: 0.55f, specularColorFactor: 1f);
            mat.UVOffset = new Vector2(col * CellUV, row * CellUV);
            mat.UVSize = new Vector2(CellUV, CellUV);
            return mat;
        }

        static void BubblesAt(Vector3D eye, Vector3D up, Vector3D side, Vector3D fwd, double depth, double dt)
        {
            if (_motes == null)
                _motes = new Mote[Bubbles];
            float bl = HopelessWorlds.UnderParticles.BubbleLight();   // 2026-10-31: as bright as the water's light, not white at night
            for (int i = 0; i < Bubbles; i++)
            {
                bool far = _motes[i].On && Vector3D.DistanceSquared(_motes[i].Pos, eye) > Far * Far;
                if (!_motes[i].On || _motes[i].Left <= 0.0 || far)
                    SpawnBubble(ref _motes[i], eye, up, side, fwd, depth, i * 3 + 11);
                else
                {
                    _motes[i].Pos += _motes[i].Up * (_motes[i].Speed * dt) + _motes[i].Drift * dt;
                    _motes[i].Left -= _motes[i].Speed * dt;
                }
                float fade = _motes[i].Left < 1.4 ? (float)(_motes[i].Left / 1.4) : 1f;
                if (fade < 0f)
                    fade = 0f;
                var color = new Vector4(bl, bl, bl, 0.42f * fade);
                MyTransparentGeometry.AddPointBillboard(_bubble, color, _motes[i].Pos, _motes[i].Size, 0f, -1, MyBillboard.BlendTypeEnum.Standard);
            }
        }

        static void SpawnBubble(ref Mote m, Vector3D eye, Vector3D up, Vector3D side, Vector3D fwd, double depth, int salt)
        {
            float a = Hash(salt);
            float b = Hash(salt + 17);
            float c = Hash(salt + 41);
            double column = Math.Min(Math.Max(depth - 0.4, 1.0), 14.0);
            double along = 0.4 + a * (column - 0.4);
            double ang = b * 6.28318;
            double ring = 2.5 + c * 14.0;
            Vector3D horiz = side * Math.Cos(ang) + fwd * Math.Sin(ang);
            Vector3D slide = Vector3D.Cross(up, horiz);
            if (slide.LengthSquared() > 1e-6)
                slide = Vector3D.Normalize(slide);
            m.Pos = eye + up * (depth - along) + horiz * ring;
            m.Up = up;
            m.Drift = slide * (0.12 + b * 0.28);
            m.Speed = 0.32 + b * 0.4;
            m.Left = along;
            m.Size = 0.028f + c * 0.02f;
            m.On = true;
        }

        static void JetpackAt(Vector3D eye, Vector3D up, double depth, double time, double dt)
        {
            if (_jets == null)
                _jets = new Mote[JetBubbles];
            for (int i = 0; i < JetBubbles; i++)
            {
                if (!_jets[i].On)
                    continue;
                _jets[i].Pos += _jets[i].Up * (_jets[i].Speed * dt) + _jets[i].Drift * dt;
                _jets[i].Left -= _jets[i].Speed * dt;
                if (_jets[i].Left <= 0.0)
                {
                    _jets[i].On = false;
                    continue;
                }
                float fade = _jets[i].Left < 1.2 ? (float)(_jets[i].Left / 1.2) : 1f;
                var color = new Vector4(1f, 1f, 1f, 0.4f * fade);
                MyTransparentGeometry.AddPointBillboard(_bubble, color, _jets[i].Pos, _jets[i].Size, 0f, -1, MyBillboard.BlendTypeEnum.Standard);
            }
            if (MyAPIGateway.Session.Player == null || time < _nextJet)
                return;
            IMyCharacter controlled = MyAPIGateway.Session.Player.Character;
            MyCharacter character = controlled as MyCharacter;
            if (character == null || !character.JetpackRunning)
                return;
            _nextJet = time + 0.09;
            int slot = 0;
            for (int i = 0; i < JetBubbles; i++)
            {
                if (!_jets[i].On)
                {
                    slot = i;
                    break;
                }
                if (_jets[i].Left < _jets[slot].Left)
                    slot = i;
            }
            MatrixD world = character.WorldMatrix;
            // The character matrix sits at the feet. The pack is on the upper back.
            Vector3D pack = world.Translation + world.Up * 1.32 + world.Backward * 0.26;
            double surface = Vector3D.Dot(eye - pack, up) + depth;
            if (surface < 0.3)
                surface = 0.3;
            float b = Hash(900 + slot * 5 + (int)(time * 10.0));
            _jets[slot].Pos = pack + world.Right * ((b - 0.5) * 0.12);
            _jets[slot].Up = up;
            _jets[slot].Drift = world.Backward * (0.25 + b * 0.2) + world.Right * ((b - 0.5) * 0.15);
            _jets[slot].Speed = 0.7 + b * 0.35;
            _jets[slot].Left = surface;
            _jets[slot].Size = 0.025f + b * 0.02f;
            _jets[slot].On = true;
        }

        /// <summary>Revale's visual3/4 shafts: soft Gaussian beams (HW_VisualSprite, AdditiveBottom, depth-tested against the
        /// scene) along the REFRACTED sunlight, on a world-anchored 6 m lattice faded at its edge as the camera moves -- no
        /// missile-glare core. 0.14.0, his visual32/33: a 5 x 5 neighbourhood (the 3 x 3 popped as the eye crossed a cell), a
        /// smooth 5-9 m edge, the nearest fading out before it crosses the near plane (it flashed as a white wedge), the beam's
        /// TOP at the surface (Sprite takes a centre and a half-length), 0.10 alpha and no time flicker.</summary>
        static void Beams(Vector3D eye, Vector3D up, Vector3D sun, double depth, double time, float gain)
        {
            // Snell refraction bends sunlight toward the water normal.
            double cosI = Math.Max(0, Vector3D.Dot(sun, up));
            Vector3D tangent = (sun - up * cosI) / 1.333;
            sun = tangent + up * Math.Sqrt(Math.Max(0, 1 - tangent.LengthSquared()));
            Vector3D hint = Math.Abs(Vector3D.Dot(sun, up)) < 0.9 ? up : (Math.Abs(sun.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0));
            Vector3D p1 = Vector3D.Normalize(Vector3D.Cross(sun, hint));
            Vector3D p2 = Vector3D.Cross(p1, sun);
            Vector3D surface = eye + up * depth;
            double denom = Vector3D.Dot(sun, up);
            for (int i = 0; i < Beams25; i++)
            {
                // 2026-10-31: 7 x 7 cells (was 5 x 5), so the farther shafts the clearer water now shows are there
                int cellX = (int)Math.Floor(Vector3D.Dot(eye, p1) / 6) + i % 7 - 3;
                int cellY = (int)Math.Floor(Vector3D.Dot(eye, p2) / 6) + i / 7 - 3;
                int seed = unchecked(cellX * 73 + cellY * 151);
                float a = Hash(seed), b = Hash(seed + 1), c = Hash(seed + 2);
                double x = (cellX + .5) * 6 + (a - .5) * 1.4;
                double y = (cellY + .5) * 6 + (b - .5) * 1.4;
                Vector3D through = p1 * x + p2 * y + sun * Vector3D.Dot(eye, sun);
                float distance = (float)Vector3D.Distance(through, eye);
                float edge = distance < 5f ? 1f : distance > 16f ? 0f : 1f - (distance - 5f) / 11f;   // 2026-10-31: 5-16 m (was 5-9 m)
                edge *= edge * (3f - 2f * edge);
                float near = Math.Max(0f, Math.Min(1f, (distance - 1.5f) / 1.5f));
                edge *= near * near * (3f - 2f * near);
                if (edge <= 0) continue;
                double tHit = Vector3D.Dot(surface - through, up) / denom;
                Vector3D atSurface = through + sun * tHit;
                float length = HopelessWorlds.WaterOptics.ShaftLength(depth, c);   // 2026-10-31: down past the eye (was 5-9 m)
                Vector3D origin = atSurface - sun * (length * .5f);
                Vector3D left = Vector3D.Cross(sun, eye - origin);
                if (left.LengthSquared() < 1e-4) left = p1;
                left = Vector3D.Normalize(left);
                float width = 0.65f + b * 0.7f;
                float alpha = HopelessWorlds.WaterOptics.ShaftAlpha(gain * edge, distance);   // 2026-10-31: ~30% of the fog's light (was 0.10)
                Effects.Sprite(origin, left * width, sun * (length * .5f), new Vector4(0.78f, 0.88f, 0.92f, alpha), true);
            }
        }
        const int Beams25 = 49;   // 2026-10-31: 7 x 7 (the name kept)

        /// <summary>0.14.0, Revale's visual33: a soft five-metre cone from the helmet lamp while submerged (marker -5.5), from the
        /// character's real lamp state and head -- not the camera's motion.</summary>
        static void HelmetCone(Vector3D eye, Vector3D up, double depth)
        {
            try
            {
                var character = MySession.Static == null ? null : MySession.Static.LocalCharacter;
                if (character == null || !character.LightEnabled || depth < .3) return;
                MatrixD head = character.GetHeadMatrix(true, true, false, false, false);
                Vector3D direction = head.Forward;
                if (direction.LengthSquared() < .5) return;
                direction.Normalize();
                Vector3D origin = head.Translation + direction * .18;
                Vector3D right = Vector3D.Cross(direction, eye - origin);
                if (right.LengthSquared() < .01) right = Vector3D.Cross(direction, up);
                if (right.LengthSquared() < .01) return;
                right.Normalize();
                const double length = 5.0;
                Vector3D centre = origin + direction * (length * .5);
                float daylight = (float)Math.Max(0, Vector3D.Dot(up, MySector.DirectionToSunNormalized));
                float alpha = .17f * (1f - .3f * daylight);
                Effects.Sprite(centre, right * 1.35, direction * (length * .5), new Vector4(.58f, .82f, .9f, alpha), true, Effects.MarkHelmet);
                HelmetFrames++;
            }
            catch (Exception ex) { if (!_helmetWarned) { _helmetWarned = true; Log.Line("underwater helmet cone unavailable: " + ex); } }
        }
        static bool _helmetWarned;
        internal static long HelmetFrames;


        static void ShaftsAt(Vector3D eye, Vector3D up, Vector3D sun, double depth, double time, float gain)
        {
            Vector3D hint = Math.Abs(Vector3D.Dot(sun, up)) < 0.9 ? up : (Math.Abs(sun.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0));
            Vector3D p1 = Vector3D.Normalize(Vector3D.Cross(sun, hint));
            Vector3D p2 = Vector3D.Cross(p1, sun);
            Vector3D surface = eye + up * depth;
            double denom = Vector3D.Dot(sun, up);
            for (int i = 0; i < Shafts; i++)
            {
                float a = Hash(200 + i * 3);
                float b = Hash(201 + i * 3);
                float c = Hash(202 + i * 3);
                double ang = a * 6.28318 + time * 0.04;
                double ring = 0.35 + b * 5.2;
                Vector3D through = eye + p1 * (Math.Cos(ang) * ring) + p2 * (Math.Sin(ang) * ring);
                double tHit = Vector3D.Dot(surface - through, up) / denom;
                Vector3D atSurface = through + sun * tHit;
                float length = 9f + c * 9f;
                float hang = length * (0.42f + a * 0.2f);
                Vector3D origin = atSurface - sun * hang;
                Vector3D toEye = eye - origin;
                Vector3D left = Vector3D.Cross(sun, toEye);
                if (left.LengthSquared() < 1e-4)
                    left = p1;
                left = Vector3D.Normalize(left);
                float width = 0.18f + b * 0.28f;
                float flicker = 0.86f + 0.14f * (float)Math.Sin(time * 0.55 + i * 1.7);
                float alpha = 0.045f * gain * flicker;
                var color = new Vector4(1f, 0.9f, 0.72f, alpha);
                MyTransparentGeometry.AddBillboardOriented(_shaft, color, origin, V3(left), V3(sun), width, length, Vector2.Zero, MyBillboard.BlendTypeEnum.AdditiveTop);
            }
        }

        static Vector3 V3(Vector3D v)
        {
            return new Vector3((float)v.X, (float)v.Y, (float)v.Z);
        }

        static float Hash(int i)
        {
            float n = (float)Math.Sin(i * 127.1) * 43758.55f;
            return n - (float)Math.Floor(n);
        }
    }
}
