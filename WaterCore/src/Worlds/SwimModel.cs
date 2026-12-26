// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// A BODY IN THE LIQUID, AS NUMBERS (shared from stage 3, 2026-10-21: Water's swimmers get the liquid's density too). Carried over
// from Hopeless Water 0.6.3,
// with one thing Hydro's water has and Water's lakes did not: the water MOVES. Drag acts on the body's speed
// THROUGH the water (its velocity less the current), so a river carries a swimmer and a still lake does not.
// Game-free (test/SwimCheck drives it with no game loaded); Swim.cs
// feeds it from the character and hands its answer to the game's own character controller.
//
// What it returns is an ACCELERATION: the controller (Havok's character rigid body, through
// MyCharacterProxy.StepSimulation) integrates "gravity" every step and nothing else from outside, so
// the water is expressed as what it does to that number:
//     a = g + (buoyancy + drag + swimming + treading) / m
//
// THE NUMBERS AND WHERE THEY COME FROM
//   Water            1000 kg/m3 -- fresh water (these are lakes).
//   The body         the character definition's Mass (100 kg for Default_Astronaut, Characters.sbc) at
//                    985 kg/m3. Measured human specific gravity: at full inspiration 1.000 or less for
//                    every subject, at functional residual capacity 1.026 or less for 69 % (Donoghue &
//                    Minnigerode 1977, from Behnke 1942). 985 sits between: a breathing body floats, barely.
//   What you carry   the inventory's own mass, and its own volume displaces water (the game's item
//                    volumes) -- ore is dense, so a full load of ore takes you to the bottom.
//   How it floats    volume is spread up the body as mass is: head and neck 8.1 % of the body (Dempster,
//                    0.0810 in Winter's 2009 table, read 2026-10-15 from M. Duarte's BMC notes), above the
//                    shoulder at 0.818 of the height (Drillis & Contini 1966 via Winter -- the figure itself
//                    was NOT read this session; the number is from memory and is marked so); the rest evenly
//                    below. Uniform density is assumed: the share of volume is the share of mass.
//   2026-10-30: DRAG, STROKE, TREADING AND INERTIA REPLACED FROM PUBLISHED RESEARCH -- see the constants block below.
//   (was) Drag       D = k v^2 with k = 30 kg/m: the mean ACTIVE body drag of 16 front-crawl swimmers on
//                    the MAD system (Toussaint et al., quoted in arXiv:1906.06518; passive towing gives 31
//                    for men). A body sinking feet first is close (Cd 0.70 for a feet-first skydiver, College
//                    Physics, openbooks.lib.msu.edu, table "Drag Coefficient Values"; over an estimated
//                    0.09 m2 that is k = 31), so one k serves every direction.
//   Swimming         60 N: k v^2 at 1.40 m/s, the aerobic swimming speed in the same paper -- a pace a
//                    person holds, not a sprint.
//   Treading water   a swimmer at the surface with no up/down key held keeps the eyes TreadEye above the
//                    water, pushing with at most TreadMax. CHOSEN, not measured: 0.10 m and 60 N (the
//                    swimming force), and a critically damped hold (TreadOmega) so the head settles
//                    instead of bobbing. A body floating higher than that sculls against its bobbing,
//                    up or down, measured against the moving surface (0.5.0). Holding C lets go and dives.
using System;
using VRageMath;

namespace HopelessWorlds
{
    internal struct SwimIn
    {
        public Vector3 Gravity;     // what the game would integrate, m/s2
        public Vector3 Velocity;    // m/s, world
        public Vector3 Up;          // unit, the water's up here
        public float FeetDepth;     // m under the moving surface (negative: above it)
        public float EyeDepth;      // m under the moving surface at the eyes
        public float SurfaceRate;   // m/s the surface itself is rising here
        public Vector3 Current;     // m/s, world: the water's own flow here (Hydro's column velocity)
        public float Height;        // body height, m
        public float BodyMass;      // the character's own mass (definition), kg
        public float Mass;          // everything that moves with it, kg
        public float ItemVolume;    // m3 of what it carries
        public Vector3 Swim;        // wanted swimming direction, world, length 0..1 (0 = not swimming)
        public bool Down;           // C held: dive, do not tread
        public bool Sprint;         // 2026-10-30: Shift held: the sprint pace
        public bool HelmetClosed;   // 2026-10-30: helmet shut = the suit sealed and pressurized (NASA's tank); open = a soft suit
        public bool Supported;      // standing on something (2026-10-31: held through short losses of contact, SwimModel.Hold)
        public bool Jetpack;        // flying: no swimming or treading, only buoyancy and drag
        public bool Stuck;          // 2026-10-31: climbing a bank: started standing and blocked for ClimbAfter steps, kept while still blocked (SwimModel.Track)
        public float Density;       // kg/m3 of the liquid here (0: water); 2026-10-21: liquid methane 447
    }

    internal struct SwimOut
    {
        public Vector3 Accel;       // replaces the gravity the controller integrates
        public float Submerged;     // fraction of the body's volume under water
        public float Volume;        // m3
        public Vector3 Buoyancy, Drag, Thrust, Tread;   // N
        public Vector3 Climb;       // N, 2026-10-31: the lift that takes a swimmer up and out over a bank (Mode "climb")
        // 2026-10-30 PROBES (owner: "sounds like you need more probes"): why the model did what it did, for the log
        public string Mode;         // stroke / tread / hold / glide / dive / hover / stand / climb / jetpack / wade
        public float Pace;          // m/s the stroke is heading for (0: no stroke)
        public float Speed;         // m/s through the water
        public float Inertia;       // kg: body + water dragged along + cargo out of the water
        public float DragK;         // N s2/m2 used this step (suit, depth, liquid)
        public float Depth;         // the depth factor applied to the drag (1 at the surface)
        public float LookUp;        // -1..1: the stroke's share up (looking up/down swims up/down)
    }

    internal static class SwimModel
    {
        internal const float WaterDensity = 1000f, BodyDensity = 985f;
        internal const float CargoDensity = 1000f;     // kg/m3: carried cargo is neutral in water (the suit's compensator; 2026-10-29, was 900 and capped by the storage litres)
        // 2026-10-30 THE STROKE AND THE DRAG FROM PUBLISHED SWIMMING RESEARCH (owner: "the player moves very slowly whether you
        // are slowly treading water or actively swimming ... find every bit of publicly available research"):
        //   KActive 28.7 N s2/m2   active drag, 25 competitive males on the MAD system (frontiersin.org fspor.2022.758095);
        //                          check: 181 W measured at 1.84 m/s there, 28.7 x 1.84^3 = 179 W.
        //   KPassive 26.8          a streamlined glide at the surface, 40 adult males (Lyttle et al. 1999), mean of D/v2 over
        //                          1.6-3.1 m/s (67.5 N at 1.6 ... 247 N at 3.1).
        //   DepthFactor            the same study's drag at 0.2/0.4/0.6 m down over the surface: 0.891/0.849/0.827 (mean over
        //                          the six speeds): no surface wave below ~0.6 m, so a swimmer is faster under water.
        //   CruiseSpeed 1.45 m/s   W: front crawl at the anaerobic threshold, 72 international swimmers (core.ac.uk 304002697),
        //                          a pace held for long. Power 28.7 x 1.45^3 = 88 W into the water.
        //   SprintSpeed 1.95 m/s   W + Shift: elite clean swimming 1.8-2.0 m/s (Zamparo 2020); the 200 m world record averages
        //                          1.96. Power 213 W.
        //   The stroke is POWER-limited: force = power / speed, as P = F v; from rest the force is capped at the force for half
        //   the target speed (StartShare, CHOSEN): 121 N cruising, 218 N sprinting -- between the 76 N mean stroke propulsion
        //   measured at 1.64 m/s (jhk.termedia.pl 159605) and the ~900 N of a wall push-off (mdpi 2075-4663/7/2/32).
        internal const float KActive = 28.7f, KPassive = 26.8f, CruiseSpeed = 1.45f, SprintSpeed = 1.95f, StartShare = 0.5f;
        internal const float AddedMass = 0.27f;
        // 2026-10-30 THE SPACE SUIT (owner: "Did you take the space suit into consideration? NASA does dive simulations ..."). No study
        // publishes a drag coefficient, frontal area or added mass for a suited person in water (NASA describes the drag only in words);
        // these are the nearest published numbers, and the bridge between them is marked:
        //   SuitDrag 1.75   clothed swimmers are 14-20 % slower at their own pace (Bowes et al. 2016: 0.5 -> 0.4 m/s; its pace
        //                   figures give 14 %); 17 % slower at the same power is (1/0.83)^3 = 1.75 x the drag (P = K v^3). CHECK:
        //                   28.7 x 1.75 = 50 N s2/m2 = 1/2 rho Cd A with a towed scuba diver's Cd 1.08-1.12 (Pendergast et al.
        //                   1996, DTIC ADA289090) over 0.09 m2 -- a prone body's frontal area. Applies to every swimmer here: the
        //                   game's character always wears the suit.
        //   HardCruise 0.39, HardSprint 0.53 m/s   helmet shut: forward speeds measured for pressure-suited subjects underwater
        //                   were 0-0.53 m/s, with the water's drag negligible below 0.61 m/s (Trout, Loats & Mattingly, NASA TN
        //                   D-3054, 1965); sprint = the top of that range, cruise = the same share of it as a swimmer's (1.45/1.95).
        //   Neutral         helmet shut: weighed out neutral (Covington 1967); no treading (suited subjects do not swim or tread;
        //                   they move by hand, and a pressurized suit takes ~48 % of the arm's work, Maida et al. 2000).
        internal const float SuitDrag = 1.75f, HardCruise = 0.39f, HardSprint = 0.53f;
        internal const float TreadShare = 0.089f;   // eggbeater net lift / body weight: 65.6 N on 75.5 kg (PMC6314219)
        internal const float HoldTime = 1.0f;       // s: sculling stops drift across the water (CHOSEN; within the treading force)
        internal const float DragK = KActive, SwimForce = 121f;   // for the log line (the cruise force from rest)
        /// <summary>The pace a stroke holds at the surface in the suit as it is (helmet open: soft suit; shut: sealed), m/s: for the
        /// animations (worlds/SwimBridge fields 11-12), so the stroke rate can follow the speed.</summary>
        internal static float Pace(bool helmetClosed, bool sprint)
        {
            if (helmetClosed) return sprint ? HardSprint : HardCruise;
            return (sprint ? SprintSpeed : CruiseSpeed) * (float)Math.Pow(SuitDrag, -1.0 / 3.0);
        }
        /// <summary>One line for the log: what the model was doing and why (2026-10-30 probes).</summary>
        internal static string Describe(SwimIn i, SwimOut o)
        {
            return "model: " + (o.Mode ?? "?") + ", suit " + (i.HelmetClosed ? "SEALED (helmet shut)" : "soft (helmet open)") + (i.Sprint ? ", SPRINT" : "")
                 + (o.Pace > 0 ? ", pace " + o.Pace.ToString("0.00") + " m/s, at " + (o.Speed / o.Pace * 100).ToString("0") + " %" : "")
                 + ", through water " + o.Speed.ToString("0.00") + " m/s, look " + (o.LookUp * 90).ToString("+0;-0") + " deg"
                 + (o.Climb.LengthSquared() > 1f ? ", climb " + o.Climb.Length().ToString("0") + " N" : "")
                 + ", drag K " + o.DragK.ToString("0.0") + " (depth x" + o.Depth.ToString("0.00") + "), inertia " + o.Inertia.ToString("0") + " kg";
        }
        static readonly float[] DepthAt = { 0f, 0.2f, 0.4f, 0.6f }, DepthMul = { 1f, 0.891f, 0.849f, 0.827f };
        internal static float DepthFactor(float d)
        {
            if (!(d > 0)) return 1f;
            for (int k = 1; k < DepthAt.Length; k++)
                if (d < DepthAt[k]) return DepthMul[k - 1] + (DepthMul[k] - DepthMul[k - 1]) * (d - DepthAt[k - 1]) / (DepthAt[k] - DepthAt[k - 1]);
            return DepthMul[DepthMul.Length - 1];
        }
        internal const float HeadShare = 0.081f, ShoulderAt = 0.818f;
        internal const float TreadEye = 0.10f, TreadMax = 87f, TreadOmega = 3f;   // TreadMax: the log line only (TreadShare x 100 kg x 1 g); Solve uses TreadShare
        internal const float SwimFrom = 0.5f;    // submerged share from which the body swims rather than wades
        internal const float Step = 1f / 60f;    // the controller's step (MyCharacter.UpdateMovement)

        // 2026-10-31 THE BANK (owner's log 12:48:24-29, lake 27: W into the bank, feet 1.55 m under, eyes at the surface; the game's
        // "supported" came and went every step, so the model flipped stand/stroke 237 times in 4 s and the swimmer stayed at
        // 0.00 m/s until he jumped out). Two fixes, both CHOSEN:
        //   HOLD   standing counts from the first step on the ground and ends only after SupportRelease steps off it (0.25 s), so
        //          a body bumping along the bed does not switch its forces each step;
        //   STUCK  pushing across and under ClimbBlocked that way for ClimbAfter steps (not the first steps of a walk from rest);
        //   CLIMB  standing, keys pushing across the water, and not moving that way (under ClimbBlocked): the swimmer pulls up over
        //          the bank -- the stroke as if afloat, plus a lift toward ClimbSpeed up, at most ClimbShare of the body's weight
        //          (a swimmer leaving a pool presses up on its edge and the arms take his whole weight for that moment; at half his
        //          weight the off-line check stalled him half out, where the water no longer carries him). It
        //          ends when he moves again (over the lip, the game's walk takes over) or is out of the water. It goes
        //          on after his feet leave the bed (his hands are on the bank): the off-line check showed the climb stopping
        //          0.25 s after the feet left and him sinking back, again and again. It starts only from ClimbFrom under, but goes
        //          on while any of him is in the water (the feet clear a lip 0.3 m under at ~15 % under), for ClimbLimit steps at
        //          most: a wall too high to get over is let go until the key is let go or he moves.
        internal const int SupportRelease = 15, ClimbAfter = 18, ClimbLimit = 240;   // steps: 0.25 s off the ground, 0.3 s blocked (a walk from rest is faster than that)
        internal const float ClimbBlocked = 0.3f, ClimbSpeed = 0.8f, ClimbShare = 1.0f, ClimbFrom = 0.3f, ClimbTau = 0.25f;

        /// <summary>The standing state a character's swim keeps between steps (one per character).</summary>
        internal struct SupportHold { public bool Held, Climbing; public int Off, Blocked; }

        /// <summary>Whether the keys push across the water and the body does not go that way (no stateful part).</summary>
        internal static bool Pushing(SwimIn i, out bool slow)
        {
            Vector3 k = i.Swim - i.Up * Vector3.Dot(i.Swim, i.Up);
            float kl = k.Length();
            slow = false;
            if (kl <= 0.1f) return false;
            slow = Vector3.Dot(i.Velocity - i.Current, k / kl) < ClimbBlocked;
            return true;
        }

        /// <summary>STUCK: call once a step with the input about to be solved; true after ClimbAfter blocked steps.</summary>
        internal static bool Track(ref SupportHold h, SwimIn i)
        {
            bool slow;
            bool blocked = !i.Jetpack && Pushing(i, out slow) && slow;
            if (!blocked) { h.Blocked = 0; h.Climbing = false; return false; }
            if (h.Climbing)                                      // still against the bank: keep climbing, feet down or not
            {
                if (++h.Blocked < ClimbAfter + ClimbLimit) return true;
                h.Climbing = false; h.Blocked = int.MinValue / 2;   // too high: give up until unblocked
                return false;
            }
            if (h.Blocked < 0) return false;
            if (i.Supported && Below(i.FeetDepth, i.Height) >= ClimbFrom) h.Blocked++; else h.Blocked = 0;
            if (h.Blocked >= ClimbAfter) h.Climbing = true;
            return h.Climbing;
        }

        /// <summary>Standing as the swim model sees it: on at once, off only after SupportRelease steps without contact.</summary>
        internal static bool Hold(ref SupportHold h, bool raw)
        {
            if (raw) { h.Held = true; h.Off = 0; }
            else if (h.Held && ++h.Off >= SupportRelease) { h.Held = false; h.Off = 0; }
            return h.Held;
        }

        /// <summary>Share of the body's volume below height z above the feet (body of height h).</summary>
        internal static float Below(float z, float h)
        {
            if (!(h > 0.1f)) h = 1.8f;
            if (z <= 0) return 0;
            if (z >= h) return 1;
            float sh = ShoulderAt * h;
            if (z <= sh) return (1 - HeadShare) * z / sh;
            return (1 - HeadShare) + HeadShare * (z - sh) / (h - sh);
        }

        internal static SwimOut Solve(SwimIn i)
        {
            var o = new SwimOut();
            float m = Math.Max(1f, i.Mass);
            float body = Math.Max(1f, Math.Min(m, i.BodyMass > 1f ? i.BodyMass : m));
            float cargoMass = m - body;
            o.Submerged = Below(i.FeetDepth, i.Height);
            float rho = i.Density > 0 ? i.Density : WaterDensity, share = rho / WaterDensity;
            // 0.9.0 / 2026-10-29: THE SUIT CARRIES ITS CARGO NEUTRAL IN WATER (a diver's buoyancy compensator): it displaces its own
            // weight of water. 2026-10-30: it rides on the torso, so it is all under once the body swims (half under); and the suit
            // carries it for the stroke too -- a swimmer does not push 383 kg of ore (the owner's log: 483 kg took 12 s to reach
            // 0.8 m/s and coasted for a minute). Out of the water it weighs and pushes as before (continuous: shares by depth).
            float cargoSub = Math.Min(1f, o.Submerged / SwimFrom);
            float cargoVol = cargoMass / CargoDensity;
            // Helmet shut: the suit is weighed out NEUTRAL, as every suited subject in NASA's tank is (lead and foam until the imbalance
            // is "less than 1/10 of a pound" over 16 ft of depth, Covington 1967, NTRS 19700026433): the body hovers at any depth.
            float bodyDensity = i.HelmetClosed ? WaterDensity : BodyDensity;
            o.Volume = body / bodyDensity + cargoVol;
            o.Buoyancy = -i.Gravity * (rho * (body / bodyDensity * o.Submerged + cargoVol * cargoSub));
            // Inertia: the body, the water it drags along (added mass 27 % of body mass, Caspersen et al., measured in a glide:
            // 13.9 kg on 52 kg, core.ac.uk/download/304002752.pdf), and the cargo's share still out of the water.
            float inertia = body * (1f + AddedMass * o.Submerged) + cargoMass * (1f - cargoSub);
            if (o.Submerged <= 0) inertia = m;                    // in the air: exactly the game's own gravity

            bool stroking = false;
            // 2026-10-31 the bank: standing, pushing across, not getting anywhere (THE BANK above)
            bool climb = false, slowK;
            if (i.Stuck && !i.Jetpack && o.Submerged > 0 && Pushing(i, out slowK) && slowK) climb = true;
            // Swimming (not standing, not flying, deep enough to swim): a POWER-limited stroke (2026-10-30, research below).
            if ((climb || !i.Supported) && !i.Jetpack && (climb || o.Submerged >= SwimFrom))
            {
                Vector3 d = i.Swim; float l = d.Length();
                if (l > 1e-3f)
                {
                    if (l > 1f) l = 1f;
                    d.Normalize();
                    // the pace this effort holds: a swimmer's pace in a soft suit (its power, against the suit's drag); in the sealed
                    // suit the pace NASA measured for suited subjects moving underwater (HardCruise/HardSprint)
                    float vt = (i.HelmetClosed ? (i.Sprint ? HardSprint : HardCruise) : (i.Sprint ? SprintSpeed : CruiseSpeed)) * l;
                    float power = KActive * vt * vt * vt * share;                      // W into the water: a swimmer's (open)
                    if (i.HelmetClosed) power *= SuitDrag * DepthMul[DepthMul.Length - 1];   // sealed: what holds vt against the suit's drag, under water (where NASA measured it)
                    vt = (float)Math.Pow(power / (KActive * SuitDrag * share), 1.0 / 3.0);  // the pace this power holds in the suit
                    float vd = Math.Max(0f, Vector3.Dot(i.Velocity - i.Current, d));  // speed already along the stroke
                    float f = power / Math.Max(vd, vt * StartShare);                   // force = power / speed, capped from rest
                    o.Thrust = d * f;
                    stroking = true;
                    o.Pace = vt; o.LookUp = Vector3.Dot(d, i.Up);
                }
            }

            // Treading water at the surface: the eyes held TreadEye above it.
            float g = i.Gravity.Length();
            if (climb)
            {
                float vUpC = Vector3.Dot(i.Velocity - i.Current, i.Up);
                Vector3 netC = i.Gravity * m + o.Buoyancy + o.Thrust;
                float holdC = -Vector3.Dot(netC, i.Up);
                float fC = Math.Max(0f, Math.Min(ClimbShare * body * g, holdC + inertia * (ClimbSpeed - vUpC) / ClimbTau));
                o.Climb = i.Up * fC;
            }
            float treadMax = TreadShare * body * g * share;    // the eggbeater's net lift: 8.9 % of body weight (Fig., PMC6314219)
            bool diving = i.Down || (stroking && Vector3.Dot(o.Thrust, i.Up) < -0.3f * o.Thrust.Length());
            // (sealed suit: no treading -- it breathes from the suit and hovers neutral; a pressurized suit cannot eggbeater)
            if (!i.HelmetClosed && !i.Supported && !i.Jetpack && !diving && o.Submerged >= SwimFrom && i.EyeDepth > -1.0f && i.EyeDepth < 1.5f)
            {
                float err = TreadEye + i.EyeDepth;                 // m the eyes are under where they should be
                float vUp = Vector3.Dot(i.Velocity - i.Current, i.Up) - i.SurfaceRate;
                Vector3 net = i.Gravity * m + o.Buoyancy + o.Thrust;
                float hold = -Vector3.Dot(net, i.Up);                  // N needed just to stay put
                float lift = err > 0 ? Math.Max(0f, hold + inertia * TreadOmega * TreadOmega * err) : 0f;
                float scull = -2f * TreadOmega * inertia * vUp;
                float f = Math.Max(-treadMax, Math.Min(treadMax, lift + scull));
                o.Tread = i.Up * f;
            }
            // No stroke key, not diving: the hands scull against drift across the water (a treading swimmer holds his place).
            if (!i.HelmetClosed && !stroking && !diving && !i.Supported && !i.Jetpack && o.Submerged >= SwimFrom)
            {
                Vector3 relH = i.Velocity - i.Current; Vector3 across = relH - i.Up * Vector3.Dot(relH, i.Up);
                float va = across.Length();
                if (va > 1e-3f) o.Tread += -across / va * Math.Min(treadMax, inertia * va / HoldTime);
            }

            Vector3 a = (i.Gravity * m + o.Buoyancy + o.Thrust + o.Tread + o.Climb) / inertia;
            if (o.Submerged <= 0) a = i.Gravity;

            // Drag, on the part of the body in the water, against its speed through the water; never more than
            // brings it to the water's own speed in one step.
            Vector3 rel = i.Velocity - i.Current;
            float v = rel.Length();
            if (v > 1e-4f && o.Submerged > 0)
            {
                o.Depth = DepthFactor(Math.Min(i.FeetDepth, i.EyeDepth));
                float dragK = (stroking ? KActive : KPassive) * SuitDrag * o.Depth * share;
                o.DragK = dragK;
                // the published drag is the whole swimmer's: a body swimming (half under or more) has all of it
                float dragA = dragK * Math.Min(1f, o.Submerged / SwimFrom) * v * v / inertia;  // m/s2
                float most = v / Step;
                if (dragA > most) dragA = most;
                o.Drag = -rel / v * dragA * inertia;
                a += o.Drag / inertia;
            }
            o.Accel = a;
            o.Speed = v; o.Inertia = inertia; if (o.Depth == 0) o.Depth = 1;
            o.Mode = i.Jetpack ? "jetpack" : climb ? "climb" : i.Supported ? "stand" : o.Submerged < SwimFrom ? "wade" : stroking ? (diving ? "dive" : "stroke")
                   : diving ? "dive" : i.HelmetClosed ? (v > 0.1f ? "glide" : "hover") : (o.Tread.LengthSquared() > 1f ? (v > 0.1f ? "hold" : "tread") : "glide");
            return o;
        }

        /// <summary>
        /// The acceleration handed to the game for a character on the jetpack in water. Dampeners off: all of it (weight, buoyancy, drag). Dampeners
        /// on: they thrust against the planet's gravity by themselves, so that gravity and the water's drag. 2026-12-26: o.Accel already holds the
        /// weight, and the planet's gravity was put in again on top; the two only balanced with the body all under. Waist deep the jetpack fought
        /// nearly twice the planet's pull and hung at the surface (the owner's log: Space held, 0.3 to 1 m/s).
        /// </summary>
        public static Vector3 JetpackAccel(Vector3 gravity, SwimOut o, bool dampeners)
        {
            return dampeners ? gravity + o.Drag / Math.Max(1f, o.Inertia) : o.Accel;
        }
    }
}
