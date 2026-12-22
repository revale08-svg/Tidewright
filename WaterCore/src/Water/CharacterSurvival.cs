using System;
using System.Collections.Concurrent;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal struct BreathAndCrushState
    {
        public float BreathRemaining;
        public float MaxBreath;
        public float PressureKpa;
        public float MaxPressureKpa;
        public float CrushRatio;
        public bool EyesUnderwater;
        public bool HelmetClosed;
        public bool Drowning;
        public bool Crushing;
    }

    internal static class CharacterSurvival
    {
        sealed class RuntimeState
        {
            public BreathAndCrushState Breath;
            public float DrownBucket;
            public float CrushBucket;
        }

        static readonly ConcurrentDictionary<long, RuntimeState> _states = new ConcurrentDictionary<long, RuntimeState>();

        internal static float LocalDepthMeters;
        internal static float LocalPressureKpa;
        internal static float LocalCrushRatio;
        internal static float LocalBreathRemaining = 15f;
        internal static float LocalMaxBreath = 15f;
        internal static bool LocalEyesUnderwater;
        internal static bool LocalHelmetClosed;
        internal static bool LocalDrowning;
        internal static bool LocalCrushing;

        internal static void SessionEnding()
        {
            _states.Clear();
            LocalDepthMeters = 0f;
            LocalPressureKpa = 0f;
            LocalCrushRatio = 0f;
            LocalBreathRemaining = 15f;
            LocalMaxBreath = 15f;
            LocalEyesUnderwater = false;
            LocalHelmetClosed = false;
            LocalDrowning = false;
            LocalCrushing = false;
        }

        internal static void StepBreathAndCrush(ref BreathAndCrushState st, bool eyesUnderwater, bool helmetClosed, bool canBreathUnderwater,
            double depthMeters, double density, double gravity, float atmOxygen, float maxBreathSec, float maxPressureKpa, float crushMult,
            float drowningDps, float dt, out bool denyAmbientOxygen, out float drownDamage, out float crushDamage)
        {
            st.EyesUnderwater = eyesUnderwater;
            st.HelmetClosed = helmetClosed;
            st.PressureKpa = (float)(density * gravity * Math.Max(0.0, depthMeters) / 1000.0) + Math.Max(0f, atmOxygen) * 101.325f;
            st.MaxPressureKpa = Math.Max(1f, maxPressureKpa);
            st.MaxBreath = Math.Max(0f, maxBreathSec);
            st.CrushRatio = eyesUnderwater ? st.PressureKpa / st.MaxPressureKpa : 0f;
            denyAmbientOxygen = false;
            drownDamage = 0f;
            crushDamage = 0f;

            if (!eyesUnderwater)
            {
                st.BreathRemaining = Math.Min(st.MaxBreath, st.BreathRemaining + dt * 6f);
                st.Drowning = false;
                st.Crushing = false;
                return;
            }

            if (helmetClosed)
            {
                denyAmbientOxygen = true;
                st.BreathRemaining = st.MaxBreath;
                st.Drowning = false;
            }
            else if (canBreathUnderwater)
            {
                denyAmbientOxygen = false;
                st.Drowning = false;
            }
            else
            {
                // Keep denyAmbientOxygen = false for open-helmet underwater so SE's MyCharacterOxygenComponent
                // does not double-damage (~12 DPS LowPressure) on top of CharacterSurvival's exact DrowningDamage (Asphyxia).
                denyAmbientOxygen = false;
                st.BreathRemaining = Math.Max(0f, Math.Min(st.MaxBreath, st.BreathRemaining) - dt);
                if (st.BreathRemaining > 0f)
                {
                    st.Drowning = false;
                }
                else
                {
                    st.Drowning = true;
                    drownDamage = drowningDps * dt;
                }
            }

            if (crushMult > 0.001f && st.PressureKpa > st.MaxPressureKpa)
            {
                st.Crushing = true;
                crushDamage = crushMult * (st.PressureKpa / st.MaxPressureKpa) * dt;
            }
            else
            {
                st.Crushing = false;
                crushDamage = 0f;
            }
        }

        static float ResolveMaxBreath(CharacterWaterRule rule)
        {
            float baseBreath = rule.Breath > 0f ? rule.Breath : 15f;
            return Math.Max(0f, baseBreath * (TidewrightConfig.BreathHoldSeconds / 15f));
        }

        internal static string Status()
        {
            return "survival: depth " + LocalDepthMeters.ToString("0.0") + " m, pressure " + LocalPressureKpa.ToString("0")
                + " kPa, breath " + LocalBreathRemaining.ToString("0.0") + "/" + LocalMaxBreath.ToString("0") + " s"
                + (LocalDrowning ? " (DROWNING)" : "") + (LocalCrushing ? " (CRUSHING)" : "");
        }

        internal static void StepDryCharacter(MyCharacter ch, float dt)
        {
            if (ch == null || ch.IsDead) return;
            WaterRulesConfig.AdoptWorkshopConfigs();
            CharacterWaterRule rule = WaterRulesConfig.GetCharacterRule(ch.Definition != null ? ch.Definition.Id.SubtypeName : null);
            float maxBreath = ResolveMaxBreath(rule);
            RuntimeState rt = GetRuntime(ch.EntityId, maxBreath);
            bool helmetClosed = ch.OxygenComponent != null && ch.OxygenComponent.HelmetEnabled;
            bool deny;
            float drown;
            float crush;
            StepBreathAndCrush(ref rt.Breath, false, helmetClosed, rule.CanBreathUnderwater, 0, 1024, 9.81, ch.EnvironmentOxygenLevel,
                maxBreath, rule.MaximumPressure, 0f, rule.DrowningDamage, dt, out deny, out drown, out crush);
            PublishLocal(ch, rt, 0f, 0f);
        }

        internal static void StepCharacter(MyCharacter ch, WaterSample w, float eyeDepthMeters, bool helmetClosed, double gravity, float dt)
        {
            if (ch == null || ch.IsDead) return;
            WaterRulesConfig.AdoptWorkshopConfigs();
            string subtype = ch.Definition != null ? ch.Definition.Id.SubtypeName : null;
            CharacterWaterRule rule = WaterRulesConfig.GetCharacterRule(subtype);
            float maxBreath = ResolveMaxBreath(rule);

            double density = w.Hit ? OceanConfig.TravelDensity(w) : OceanConfig.DefaultTravelDensity;
            bool eyesUnder = eyeDepthMeters > 0f && !(w.Hit && HopelessWorlds.DryRoom.Inside(ch.GetHeadMatrix(false, true, false, false, false).Translation));
            float crushMult = TidewrightConfig.EffectiveCharacterCrushEnabled ? TidewrightConfig.CrushDamageMultiplier : 0f;
            var session = MySession.Static;
            bool enableOxygen = session == null || session.Settings == null || session.Settings.EnableOxygen;
            bool canDamage = session != null && !session.CreativeMode && ch.CharacterCanDie;

            RuntimeState rt = GetRuntime(ch.EntityId, maxBreath);
            StepBreathAndCrush(ref rt.Breath, eyesUnder, helmetClosed, rule.CanBreathUnderwater || !enableOxygen, eyeDepthMeters, density, gravity, ch.EnvironmentOxygenLevel,
                maxBreath, rule.MaximumPressure, crushMult, rule.DrowningDamage, dt, out _, out float drownDmg, out float crushDmg);

            if (!canDamage)
            {
                rt.DrownBucket = 0f;
                rt.CrushBucket = 0f;
            }
            else
            {
                rt.DrownBucket += drownDmg;
                rt.CrushBucket += crushDmg;
                bool authority = HopelessWorlds.Net.Authority;
                if (authority && (rt.DrownBucket >= 1f || rt.CrushBucket >= 0.5f))
                {
                    if (rt.DrownBucket >= 1f)
                    {
                        ch.DoDamage(rt.DrownBucket, MyDamageType.Asphyxia, true);
                        rt.DrownBucket = 0f;
                    }
                    if (rt.CrushBucket >= 0.5f)
                    {
                        ch.DoDamage(rt.CrushBucket, MyDamageType.LowPressure, true);
                        rt.CrushBucket = 0f;
                    }
                }
            }

            PublishLocal(ch, rt, (float)Math.Max(0.0, eyeDepthMeters), rt.Breath.PressureKpa);
        }

        internal static bool ShouldDenyOxygen(long characterId, bool helmetClosed)
        {
            // Closed helmet: deny ambient underwater oxygen immediately so suit O2 tank drains normally.
            // Open helmet: CharacterSurvival owns both the breath-hold grace timer and exact DrowningDamage (Asphyxia),
            // avoiding double-drowning with vanilla MyCharacterOxygenComponent LowPressure (~12 DPS).
            return helmetClosed;
        }

        static RuntimeState GetRuntime(long id, float initialBreath)
        {
            RuntimeState rt;
            if (_states.TryGetValue(id, out rt)) return rt;
            if (_states.Count > 512) Prune();
            rt = new RuntimeState { Breath = new BreathAndCrushState { BreathRemaining = initialBreath, MaxBreath = initialBreath } };
            _states[id] = rt;
            return rt;
        }

        static void Prune()
        {
            foreach (var pair in _states)
            {
                VRage.ModAPI.IMyEntity e;
                if (!MyAPIGateway.Entities.TryGetEntityById(pair.Key, out e) || e.MarkedForClose)
                    _states.TryRemove(pair.Key, out _);
            }
        }

        static void PublishLocal(MyCharacter ch, RuntimeState rt, float depthMeters, float pressureKpa)
        {
            var session = MyAPIGateway.Session;
            if (session == null || session.ControlledObject == null || !ReferenceEquals(session.ControlledObject.Entity, ch)) return;
            LocalDepthMeters = depthMeters;
            LocalPressureKpa = pressureKpa;
            LocalCrushRatio = rt.Breath.CrushRatio;
            LocalBreathRemaining = rt.Breath.BreathRemaining;
            LocalMaxBreath = rt.Breath.MaxBreath;
            LocalEyesUnderwater = rt.Breath.EyesUnderwater;
            LocalHelmetClosed = rt.Breath.HelmetClosed;
            LocalDrowning = rt.Breath.Drowning;
            LocalCrushing = rt.Breath.Crushing;
        }
    }
}