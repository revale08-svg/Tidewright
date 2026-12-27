// IN THE WATER: FLOAT, SWIM, SINK, AND NOT BREATHE. The water (WaterBody) is handed to the game's own
// character code at the one place it takes outside motion in. Read out of Sandbox.Game (IL, 2026-10-15):
//
//   MyCharacter.Simulate -> UpdateMovement, on the game thread, once per 1/60 s step:
//     walking   MyCharacterProxy.StepSimulation(1/60) copies the proxy's private m_gravity into Havok's
//               character rigid body / proxy and runs Havok's character state machine. m_gravity was set
//               earlier in the frame by MyCharacter.UpdatePhysicalMovement (total gravity x
//               MyPerGameSettings.CharacterGravityMultiplier, capped at 100 m/s2).
//     jetpack   MyCharacterProxy.ApplyGravity(Physics.Gravity): velocity += gravity / 60.
//   MyCharacterJetpackComponent.UpdateFall turns the jetpack on (dampeners on) once the character has
//   been falling for 1 s -- a swimmer is "falling" (nothing under its feet), so in water it must not.
//   MyCharacterOxygenComponent.UpdateOxygen (server) sets the air the character breathes from
//   MyOxygenProviderSystem.GetOxygenInPoint(its position) -- the FEET -- before rooms and cockpits.
//
// So:
//   StepSimulation  prefix: m_gravity := SwimModel's acceleration; postfix: the game's value put back.
//   ApplyGravity    prefix: the gravity argument gets buoyancy and drag (the jetpack does the swimming).
//   UpdateFall      skipped while the body is in the water.
//   GetOxygenInPoint postfix: no air at a point under water; for a character's own breath the point
//                   asked about is its EYES, not its feet (UpdateOxygen prefix/postfix mark whose breath it is).
//
// Every number the model gets and gives is measured: the velocity the step started from, what was
// commanded, and the velocity the NEXT step starts from, so the log says whether the game did what we
// asked. The same measurement runs out of the water while falling, where the commanded acceleration is
// the game's own gravity -- the control. An exception anywhere switches this off for the run and leaves
// the game's physics as it was; it never stops the character from moving.
using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Character.Components;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class Swim
    {
        internal static bool Patched;
        internal static string Missing = "not installed";
        internal static volatile string Fault;
        internal static int Steps, WaterSteps, JetpackSteps, FallsHeld, BreathsDenied, PointsDenied;

        sealed class State
        {
            public bool InWater, Saved, Last;
            public Vector3 Saved_, LastV, LastA;
            public string LastMode;
            public HopelessWorlds.SwimProbe Probe = new HopelessWorlds.SwimProbe();   // 2026-10-30 event lines
            public WaterSample W;
            public SwimIn In;
            public SwimOut Out;
            public float Mass, Height = 1.8f, EyeAbove, EyeAlongBody, Tilt;   // 2026-11-03: EyeAlongBody/Tilt for the feet probe
            public long LoggedAt = -100000, ControlAt = -100000;
            public double MeasErr; public int MeasN;
            public HopelessWorlds.SwimModel.SupportHold Hold;   // 2026-10-31 standing held, bank blocked steps
        }

        // Per character, by entity id. Written by the character step (game thread); the fall check may run
        // in the game's parallel update, so the table is a concurrent one.
        static readonly ConcurrentDictionary<long, State> _states = new ConcurrentDictionary<long, State>();
        static Func<MyCharacterProxy, Vector3> _getGravity;
        static Action<MyCharacterProxy, Vector3> _setGravity;
        static Func<MyCharacterProxy, MyPhysicsBody> _getBody;
        static readonly Stopwatch _clock = Stopwatch.StartNew();
        static bool _told;
        [ThreadStatic] static MyCharacter _breather;

        internal static bool TryInit(Harmony h)
        {
            if (Patched) return true;
            try
            {
                // The proxy's private fields, by reflection: plain FieldInfo works in every runtime the game
                // runs on (a compiled accessor to a private field depends on the runtime's visibility checks).
                var fg = AccessTools.Field(typeof(MyCharacterProxy), "m_gravity");
                var fb = AccessTools.Field(typeof(MyCharacterProxy), "m_physicsBody");
                if (fg == null || fg.FieldType != typeof(Vector3) || fb == null || fb.FieldType != typeof(MyPhysicsBody))
                { Missing = "MyCharacterProxy fields m_gravity / m_physicsBody not as expected"; Log.Line("swimming: " + Missing); return false; }
                _getGravity = p => (Vector3)fg.GetValue(p);
                _setGravity = (p, v) => fg.SetValue(p, v);
                _getBody = p => (MyPhysicsBody)fb.GetValue(p);
                var t = typeof(Swim);
                var step = AccessTools.Method(typeof(MyCharacterProxy), "StepSimulation", new[] { typeof(float) });
                var apply = AccessTools.Method(typeof(MyCharacterProxy), "ApplyGravity", new[] { typeof(Vector3) });
                var fall = AccessTools.Method(typeof(MyCharacterJetpackComponent), "UpdateFall");
                var oxy = AccessTools.Method(typeof(MyCharacterOxygenComponent), "UpdateOxygen");
                var point = AccessTools.Method(typeof(MyOxygenProviderSystem), "GetOxygenInPoint", new[] { typeof(Vector3D) });
                string miss = (step == null ? " StepSimulation" : "") + (apply == null ? " ApplyGravity" : "") + (fall == null ? " UpdateFall" : "")
                            + (oxy == null ? " UpdateOxygen" : "") + (point == null ? " GetOxygenInPoint" : "");
                if (miss.Length > 0) { Missing = "not found:" + miss; Log.Line("swimming: " + Missing); return false; }
                h.Patch(step, new HarmonyMethod(t, "StepPrefix"), new HarmonyMethod(t, "StepPostfix"));
                h.Patch(apply, new HarmonyMethod(t, "ApplyPrefix"));
                h.Patch(fall, new HarmonyMethod(t, "FallPrefix"));
                h.Patch(oxy, new HarmonyMethod(t, "OxygenPrefix"), new HarmonyMethod(t, "OxygenPostfix"));
                h.Patch(point, null, new HarmonyMethod(t, "PointPostfix"));
                Patched = Harmony.GetPatchInfo(step) != null && Harmony.GetPatchInfo(apply) != null && Harmony.GetPatchInfo(fall) != null
                       && Harmony.GetPatchInfo(oxy) != null && Harmony.GetPatchInfo(point) != null;
                Missing = Patched ? null : "patches did not attach";
                Log.Line("swimming: " + (Patched ? "installed (character step, jetpack gravity, fall, breath, air at a point)" : Missing)
                         + "; water " + SwimModel.WaterDensity + " kg/m3, body " + SwimModel.BodyDensity + " kg/m3, drag k " + SwimModel.DragK
                         + " kg/m, swimming " + SwimModel.SwimForce + " N, treading " + SwimModel.TreadMax + " N to keep the eyes " + SwimModel.TreadEye + " m up");
                return Patched;
            }
            catch (Exception ex) { Missing = "install threw: " + ex.Message; Log.Line("swimming: install FAILED -- " + ex); return false; }
        }

        static void Trip(string where, Exception ex)
        {
            if (Fault != null) return;
            Fault = where + ": " + ex.Message;
            Log.Line("swimming: switched OFF for this run -- " + where + " threw " + ex);
            Plugin.Say("swimming switched off for this run (the game's own movement is untouched) -- the log has why");
        }

        static State For(MyCharacter c)
        {
            State st;
            if (_states.TryGetValue(c.EntityId, out st)) return st;
            if (_states.Count > 256) Prune();
            st = new State(); _states[c.EntityId] = st;
            return st;
        }

        static void Prune()
        {
            var gone = new List<long>();
            foreach (var k in _states.Keys) { VRage.ModAPI.IMyEntity e; if (!MyAPIGateway.Entities.TryGetEntityById(k, out e) || e.MarkedForClose) gone.Add(k); }
            State x; foreach (var k in gone) _states.TryRemove(k, out x);
        }

        internal static void SessionEnding()
        {
            HopelessWorlds.SwimBridge.Clear("Water");
            CharacterSurvival.SessionEnding();
            _states.Clear();
            _told = false;
        }

        static MyCharacter CharacterOf(MyCharacterProxy p)
        {
            var body = _getBody(p);
            if (body == null) return null;
            return ((VRage.Game.Components.MyEntityComponentBase)body).Entity as MyCharacter;
        }

        // ------------------------------------------------------------------ the character's step

        static void StepPrefix(MyCharacterProxy __instance)
        {
            if (Fault != null || !HopelessWorlds.Net.SimAllowed) return;
            try
            {
                var ch = CharacterOf(__instance);
                if (ch == null || ch.IsDead || ch.Parent != null) return;
                var st = For(ch);
                Steps++;
                Vector3 v = __instance.LinearVelocity;
                Measure(ch, st, v, __instance.Supported);
                Vector3 g = _getGravity(__instance);
                if (!Evaluate(ch, st, g, v, __instance.Supported, false))
                {
                    st.Last = true; st.LastV = v; st.LastA = g; st.LastMode = __instance.Supported ? "ground" : "air";
                    return;
                }
                WaterSteps++;
                st.Saved = true; st.Saved_ = g;
                _setGravity(__instance, st.Out.Accel);
                st.Last = true; st.LastV = v; st.LastA = st.Out.Accel; st.LastMode = __instance.Supported ? "water, standing" : "water";
            }
            catch (Exception ex) { Trip("the character step", ex); }
        }

        static void StepPostfix(MyCharacterProxy __instance)
        {
            try
            {
                var ch = CharacterOf(__instance);
                if (ch == null) return;
                State st;
                if (!_states.TryGetValue(ch.EntityId, out st) || !st.Saved) return;
                _setGravity(__instance, st.Saved_);
                st.Saved = false;
            }
            catch (Exception ex) { Trip("restoring the game's gravity", ex); }
        }

        static void ApplyPrefix(MyCharacterProxy __instance, ref Vector3 gravity)
        {
            if (Fault != null || !HopelessWorlds.Net.SimAllowed) return;
            try
            {
                var ch = CharacterOf(__instance);
                if (ch == null || ch.IsDead || ch.Parent != null) return;
                var st = For(ch);
                Vector3 v = __instance.LinearVelocity;
                Measure(ch, st, v, false);
                Vector3 g0 = gravity;
                if (!Evaluate(ch, st, gravity, v, false, true)) { st.Last = true; st.LastV = v; st.LastA = gravity; st.LastMode = "jetpack"; return; }
                JetpackSteps++;
                var jet = ch.JetpackComp;
                gravity = SwimModel.JetpackAccel(g0, st.Out, jet != null && jet.DampenersTurnedOn);
                // 0.6.3 (Revale, measured in his playtest): the suit's dampeners already thrust against the full
                // gravity, and the swim step had also replaced that gravity with buoyancy -- both cancelled the
                // weight, and the lift left over threw the swimmer out of the water. SwimModel.JetpackAccel: with the dampeners on,
                // the planet's gravity once, for them to cancel, and the water's drag.
                st.Last = true; st.LastV = v; st.LastA = gravity; st.LastMode = "water, jetpack";
            }
            catch (Exception ex) { Trip("the jetpack step", ex); }
        }

        static bool FallPrefix(MyCharacterJetpackComponent __instance)
        {
            if (Fault != null || !HopelessWorlds.Net.SimAllowed) return true;
            try
            {
                var ch = __instance.Character;
                State st;
                if (ch != null && _states.TryGetValue(ch.EntityId, out st) && st.InWater) { FallsHeld++; return false; }
            }
            catch (Exception ex) { Trip("the fall check", ex); }
            return true;
        }

        /// <summary>Game-free: resolve real 1x planet hydrostatic gravity (m/s^2) instead of Keen's 2x CharacterGravityMultiplier
        /// proxy gravity (MyCharacterProxy.m_gravity during walking/swimming).</summary>
        internal static double HydrostaticGravity(double proxyGravityMag, bool jetpack, float charGravityMult, double naturalGravityMag = double.NaN)
        {
            if (!double.IsNaN(naturalGravityMag) && !double.IsInfinity(naturalGravityMag) && naturalGravityMag > 1e-4)
                return naturalGravityMag;
            if (!jetpack && charGravityMult > 1e-3f)
                return proxyGravityMag / charGravityMult;
            return proxyGravityMag;
        }

        /// <summary>Game-free: true when simulating a remote character on a listen server (where built tiles only
        /// exist around the host player), so unbuilt coarse lakes stay available for that remote swimmer.</summary>
        internal static bool AllowCoarseLakeForCharacter(bool multiplayer, bool isDedicated, bool isLocalPlayerCharacter)
        {
            return multiplayer && !isDedicated && !isLocalPlayerCharacter;
        }

        static bool IsRemoteCharacterOnListenHost(MyCharacter ch)
        {
            if (!HopelessWorlds.Net.Multiplayer || HopelessWorlds.Net.Dedicated || ch == null) return false;
            var session = MyAPIGateway.Session;
            var localCh = session != null && session.LocalHumanPlayer != null ? session.LocalHumanPlayer.Character as MyCharacter : null;
            return AllowCoarseLakeForCharacter(true, false, ReferenceEquals(ch, localCh));
        }

        /// <summary>Fill st.In / st.Out for this character; false if it is not in the water.</summary>
        static bool Evaluate(MyCharacter ch, State st, Vector3 g, Vector3 v, bool supported, bool jetpack)
        {
            Vector3D feet = ch.PositionComp.GetPosition();
            var w = WaterBody.ForceAtBody(feet, IsRemoteCharacterOnListenHost(ch));    // 2026-10-29 the calm level in multiplayer (the server swims him too)
            bool was = st.InWater;
            st.W = w;
            // 2026-10-28: on frozen water a character stands on the voxel ice, whose top is the level plus a freeboard of a few cm and is
            // drawn within 4.5 cm (VoxelIce.Content): feet up to 20 cm under the level there are on the ice, not in the water
            st.InWater = w.Hit && w.Depth > (w.Frozen ? 0.2 : 0);
            // A pressurised room under the sea is air. The feet can sit in the floor block, which is not
            // an oxygen cell, so the head is the point that says the body is in the room. When the room
            // is open to the sea again, this is false and the water's lift comes back.
            if (st.InWater && HopelessWorlds.DryRoom.Inside(ch.GetHeadMatrix(false, true, false, false, false).Translation))
                st.InWater = false;
            if (!st.InWater)
            {
                CharacterSurvival.StepDryCharacter(ch, SwimModel.Step);
                if (was) Changed(ch, st, false);
                Publish(ch, st, v, jetpack, supported, false);
                return false;
            }

            var def = ch.Definition;
            float h = def != null && def.CharacterHeight > 1f ? def.CharacterHeight : (def != null && def.CharacterCollisionHeight > 1f ? def.CharacterCollisionHeight : 1.8f);
            MatrixD head = ch.GetHeadMatrix(false, true, false, false, false);
            Vector3D eye = head.Translation;
            float itemVol = 0;
            var inv = ch.GetInventory(0);
            if (inv != null) itemVol = (float)inv.CurrentVolume;
            Vector3 up = (Vector3)w.Up;
            Vector3 mi = ch.MoveIndicator;
            Vector3 swim = (Vector3)head.Forward * -mi.Z + (Vector3)head.Right * mi.X + up * mi.Y;
            st.Height = h;
            st.EyeAbove = (float)Vector3D.Dot(eye - feet, w.Up);
            // 2026-11-03: along the BODY's own up too -- a body tilted forward (the jetpack's flying pose, a dive) has its eyes lower over the
            // water's up, which is not a wrong feet position (the depths use the eye's real place either way)
            st.EyeAlongBody = (float)Vector3D.Dot(eye - feet, ch.WorldMatrix.Up);
            st.Tilt = (float)(Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3D.Dot(ch.WorldMatrix.Up, w.Up)))) * 180 / Math.PI);
            st.Mass = ch.CurrentMass;
            float rate = 0;
            if (w.Owner != null && w.Owner.Sheet != null && w.Owner.Waves != null)
            {
                var xy = w.Owner.Plane(feet); double gx, gy, t = WaterBody.Time;
                rate = (float)((w.Owner.Surface(xy.X, xy.Y, t + 0.02, 0, out gx, out gy) - w.Owner.Surface(xy.X, xy.Y, t - 0.02, 0, out gx, out gy)) / 0.04);
            }
            st.In = new SwimIn
            {
                SurfaceRate = rate,
                Gravity = g, Velocity = v, Up = up,
                FeetDepth = (float)w.Depth, EyeDepth = (float)w.DepthOf(eye),
                Height = h, BodyMass = ch.BaseMass, Mass = st.Mass, ItemVolume = itemVol,
                Swim = swim, Down = mi.Y < -0.1f, Sprint = ch.WantsSprint, HelmetClosed = ch.OxygenComponent != null && ch.OxygenComponent.HelmetEnabled, Supported = HopelessWorlds.SwimModel.Hold(ref st.Hold, supported), Jetpack = jetpack,   // 2026-10-31 held through short losses of contact
                Density = Liquids.Of(w.Owner != null ? w.Owner.Liquid : Liquids.WaterKind).Density,   // stage 3: the body's own liquid
            };
            st.In.Stuck = HopelessWorlds.SwimModel.Track(ref st.Hold, st.In);   // 2026-10-31 pushing into a bank
            st.Out = SwimModel.Solve(st.In);
            double natG = double.NaN;
            try { natG = MyGravityProviderSystem.CalculateNaturalGravityInPoint(feet).Length(); } catch { }
            double pressureG = HydrostaticGravity(g.Length(), jetpack, Sandbox.Game.MyPerGameSettings.CharacterGravityMultiplier, natG);
            CharacterSurvival.StepCharacter(ch, st.W, st.In.EyeDepth, st.In.HelmetClosed, pressureG, SwimModel.Step);
            if (MyAPIGateway.Session != null && MyAPIGateway.Session.ControlledObject != null && ReferenceEquals(MyAPIGateway.Session.ControlledObject.Entity, ch))
                st.Probe.Step(st.In, st.Out, _clock.ElapsedMilliseconds / 1000.0, Log.Line);   // 2026-10-30 probes: helmet, Shift, mode, time to pace/stop
            Publish(ch, st, v, jetpack, st.In.Supported, true);   // 2026-10-30 for the animations (worlds/SwimBridge)
            if (!was) Changed(ch, st, true);
            return true;
        }

        /// <summary>2026-10-30: this step's swim state into the shared table the Hopeless Astronaut plugin reads (worlds/SwimBridge).</summary>
        static void Publish(MyCharacter ch, State st, Vector3 v, bool jetpack, bool supported, bool inWater)
        {
            Vector3 mi = ch.MoveIndicator;
            float moveLen = (float)Math.Min(1.0, Math.Sqrt(mi.X * mi.X + mi.Z * mi.Z));
            if (!inWater) { HopelessWorlds.SwimBridge.Publish("Water", ch.EntityId, false, 0, st.W.Hit ? (float)st.W.Depth : -99f, -99f, 0, v.Length(), moveLen, mi.Y, supported, jetpack); return; }
            Vector3 up = st.In.Up; float vUp = Vector3.Dot(v, up); float vAcross = (v - up * vUp).Length();
            HopelessWorlds.SwimBridge.Publish("Water", ch.EntityId, true, st.Out.Submerged, st.In.FeetDepth, st.In.EyeDepth, vUp, vAcross, moveLen, mi.Y, supported, jetpack,
                HopelessWorlds.SwimModel.Pace(st.In.HelmetClosed, false), HopelessWorlds.SwimModel.Pace(st.In.HelmetClosed, true));
        }

        static void Changed(MyCharacter ch, State st, bool entered)
        {
            bool mine = MyAPIGateway.Session != null && MyAPIGateway.Session.ControlledObject != null && ReferenceEquals(MyAPIGateway.Session.ControlledObject.Entity, ch);
            if (entered)
            {
                Log.Line("swimming: " + Who(ch, mine) + " entered " + st.W.Lake + " -- feet " + st.W.Depth.ToString("0.00") + " m under; body " + st.Height.ToString("0.00")
                         + " m tall, eyes " + st.EyeAbove.ToString("0.00") + " m above the feet (" + st.EyeAlongBody.ToString("0.00") + " m up the body, tilted " + st.Tilt.ToString("0") + " deg), mass " + st.Mass.ToString("0.0") + " kg (own " + st.In.BodyMass.ToString("0.0")
                         + "), volume " + (st.Out.Volume * 1000).ToString("0.0") + " L (" + (st.In.ItemVolume * 1000).ToString("0.0") + " L carried)");
                if (st.EyeAlongBody < 0.6f * st.Height || st.EyeAlongBody > 1.1f * st.Height)
                    Log.Line("swimming: WARNING -- the eyes are " + st.EyeAlongBody.ToString("0.00") + " m up the body from the character's position: that position is NOT its feet, so every depth below is off by about that much");
                if (mine && !_told) { _told = true; Log.Line("you are in the water: W swims where you look, Space up, C down; with no key you tread water at the surface. Helmet open, you cannot breathe under it."); }
            }
            else Log.Line("swimming: " + Who(ch, mine) + " left the water");
        }

        static string Who(MyCharacter ch, bool mine) { return mine ? "you" : "character " + ch.EntityId; }

        /// <summary>What the last step commanded against what the velocity did since.</summary>
        static void Measure(MyCharacter ch, State st, Vector3 v, bool supported)
        {
            if (!st.Last) return;
            st.Last = false;
            Vector3 meas = (v - st.LastV) / SwimModel.Step;
            long now = _clock.ElapsedMilliseconds;
            bool mine = MyAPIGateway.Session != null && MyAPIGateway.Session.ControlledObject != null && ReferenceEquals(MyAPIGateway.Session.ControlledObject.Entity, ch);
            if (!mine) return;
            Vector3 up = st.InWater ? (Vector3)st.W.Up : -Vector3.Normalize(st.LastA.LengthSquared() > 1e-6f ? st.LastA : Vector3.Down);
            float cUp = Vector3.Dot(st.LastA, up), mUp = Vector3.Dot(meas, up);
            if (st.LastMode.StartsWith("water"))
            {
                st.MeasErr += Math.Abs(mUp - cUp); st.MeasN++;
                if (now - st.LoggedAt < 500) return;
                st.LoggedAt = now;
                var o = st.Out; var i = st.In;
                Vector3 hv = v - up * Vector3.Dot(v, up);
                Log.Line("swim: " + st.LastMode + " in " + st.W.Lake + " -- feet " + i.FeetDepth.ToString("0.00") + " m under, eyes " + (-i.EyeDepth).ToString("+0.00;-0.00")
                         + " m, " + (o.Submerged * 100).ToString("0") + " % under; v up " + Vector3.Dot(v, up).ToString("+0.00;-0.00") + " across " + hv.Length().ToString("0.00")
                         + " m/s; keys " + Fmt(ch.MoveIndicator) + "; forces up: buoyancy " + Vector3.Dot(o.Buoyancy, up).ToString("0") + " N, weight " + (-Vector3.Dot(i.Gravity, up) * i.Mass).ToString("0")
                         + " N, tread " + o.Tread.Length().ToString("0") + " N, swim " + o.Thrust.Length().ToString("0") + " N, drag " + o.Drag.Length().ToString("0")
                         + " N; a up commanded " + cUp.ToString("+0.00;-0.00") + ", measured " + mUp.ToString("+0.00;-0.00") + " m/s2 (mean miss " + (st.MeasErr / st.MeasN).ToString("0.00")
                         + " over " + st.MeasN + " steps)" + (supported ? "; standing" : "") + " | " + SwimModel.Describe(i, o));
                st.MeasErr = 0; st.MeasN = 0;
            }
            else if (st.LastMode == "air" && !supported && now - st.ControlAt > 5000 && st.LastA.LengthSquared() > 1f)
            {
                st.ControlAt = now;
                Log.Line("swim control: falling in air, out of the water -- a up commanded (the game's own gravity) " + cUp.ToString("+0.00;-0.00") + ", measured " + mUp.ToString("+0.00;-0.00") + " m/s2");
            }
        }

        static string Fmt(Vector3 v) { return "(" + v.X.ToString("0.#") + ", " + v.Y.ToString("0.#") + ", " + v.Z.ToString("0.#") + ")"; }

        // ------------------------------------------------------------------ breath

        static void OxygenPrefix(MyCharacterOxygenComponent __instance) { try { _breather = __instance.Character; } catch { _breather = null; } }
        static void OxygenPostfix() { _breather = null; }

        static void PointPostfix(Vector3D worldPoint, ref float __result)
        {
            if (Fault != null || !(__result > 0f) || !HopelessWorlds.Net.SimAllowed) return;
            try
            {
                var ch = _breather;
                if (ch != null)
                {
                    Vector3D eye = ch.GetHeadMatrix(false, true, false, false, false).Translation;
                    var w = WaterBody.ForceAtBody(eye, IsRemoteCharacterOnListenHost(ch));
                    bool helmetClosed = ch.OxygenComponent != null && ch.OxygenComponent.HelmetEnabled;
                    if (w.Hit && w.Depth > 0 && !HopelessWorlds.DryRoom.Inside(eye))
                    {
                        if (CharacterSurvival.ShouldDenyOxygen(ch.EntityId, helmetClosed))
                        {
                            __result = 0f;
                            BreathsDenied++;
                        }
                    }
                    return;
                }
                var p = WaterBody.ForceAtBody(worldPoint);
                if (p.Hit && p.Depth > 0 && !HopelessWorlds.DryRoom.Inside(worldPoint)) { __result = 0f; PointsDenied++; }
            }
            catch (Exception ex) { Trip("the air check", ex); }
        }

        // ------------------------------------------------------------------ readouts

        internal static string Status()
        {
            return "swimming: " + (Patched ? (Fault != null ? "OFF (" + Fault + ")" : "on") : "not installed (" + Missing + ")")
                 + " -- " + WaterBody.Lakes + " lake(s) to swim in; steps " + Steps + ", in water " + WaterSteps + " (+" + JetpackSteps + " on jetpack), falls held " + FallsHeld
                 + ", breaths under water " + BreathsDenied + ", other points under water " + PointsDenied;
        }

        /// <summary>The swimmer readout for /water here.</summary>
        internal static string Here(MyCharacter ch)
        {
            State st;
            if (ch == null || !_states.TryGetValue(ch.EntityId, out st) || !st.InWater) return null;
            var o = st.Out; var i = st.In;
            return "swimming: " + (o.Submerged * 100).ToString("0") + " % of you under water, eyes " + (-i.EyeDepth).ToString("+0.00;-0.00") + " m from the surface; mass "
                 + i.Mass.ToString("0") + " kg, volume " + (o.Volume * 1000).ToString("0") + " L -> " + (i.Mass > o.Volume * SwimModel.WaterDensity ? "you sink" : "you float")
                 + "; breathing " + (i.EyeDepth > 0 ? "NO (eyes under water)" : "yes");
        }
    }
}
