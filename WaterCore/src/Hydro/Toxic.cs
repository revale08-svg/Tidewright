// TOXIC WATER (Hopeless Worlds, 2026-10-21). Owner: "I also want to have it damage the player somehow" -- CHOSEN: "suit first,
// then health". The bloom (Liquids.Bloom, GaianProphesy's warm closed lakes on the planets that carry it) carries saxitoxin.
//
// MODELLED ON THE GAME'S OWN ENVIRONMENTAL DAMAGE (Sandbox.Game IL, MyCharacter.UpdateBeforeSimulation100, 2026-10-21): on the
// SERVER only (Sync.IsServer), every 100 ticks; while the suit battery has charge the environment costs the suit, not the
// body; once it is spent, MyCharacter.DoDamage(amount, MyDamageType.Temperature, sync: true): 5 a period at the extreme
// temperature levels, 2 at freezing/hot. Here the same: the bloom drains the suit battery while a closed helmet keeps it
// out; with the battery spent, 2 health a period (the game's "hot"); with the helmet open in it, 5 (the game's
// "extreme"). The damage type is the game's own Environment.
//
// MULTIPLAYER: whether a character is in bloom water is read from the planet's manifest (the same bytes on every machine),
// not from Hydro's simulated region (which only exists around the local player), so the server can decide it for every
// player. LIMIT: it happens only where the HOST runs Hydro; a vanilla dedicated server applies nothing.
using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class Toxic
    {
        public const int Period = 100;                 // ticks: the game's own environmental damage period
        public const float HurtSuitSpent = 2f;         // health a period, battery spent: the game's "freezing/hot"
        public const float HurtHelmetOpen = 5f;        // health a period, helmet open in it: the game's "extreme"
        public const double SuitMinutes = 10;          // GAMEPLAY: a full suit battery holds the bloom off for 10 minutes in it
        public const double ContactM = 0.05;           // m: the feet in it is in it (a suit protects only while it is closed)

        internal static bool Off; internal static string Fault;
        internal static int Periods, InBloom, Drained, Hurt; internal static string Last = "nobody in bloom water yet";
        static int _tick;
        static readonly List<IMyPlayer> _players = new List<IMyPlayer>();

        /// <summary>Game thread, every tick (HydroSession.UpdateBeforeSimulation).</summary>
        internal static void Update()
        {
            if (Off || ++_tick < Period) return;
            _tick = 0;
            try { Run(); }
            catch (Exception ex) { Off = true; Fault = ex.Message; Log.Line("toxic water threw (OFF for this run): " + ex); }
        }

        static void Run()
        {
            var s = MyAPIGateway.Session; if (s == null || !s.IsServer || MyAPIGateway.Players == null) return;
            Periods++;
            _players.Clear(); MyAPIGateway.Players.GetPlayers(_players);
            foreach (var pl in _players)
            {
                var ch = pl.Character as MyCharacter; if (ch == null || ch.IsDead) continue;
                Vector3D feet = ch.PositionComp.GetPosition();
                double depth; if (!BloomDepth(feet, out depth) || depth < ContactM) continue;
                InBloom++;
                var oxy = ch.OxygenComponent;
                bool helmet = oxy != null && oxy.HelmetEnabled;
                Vector3D eye = ch.GetHeadMatrix(false, true, false, false, false).Translation;
                double eyeDepth; BloomDepth(eye, out eyeDepth);
                var act = Decide(helmet, eyeDepth > 0, src0(ch));
                if (act == Act.HurtOpen)
                {
                    // the bloom in the eyes and mouth: the game's extreme level at once
                    ch.DoDamage(HurtHelmetOpen, MyDamageType.Environment, true);
                    Hurt++; Last = pl.DisplayName + ": helmet open in bloom water, " + HurtHelmetOpen + " health";
                    continue;
                }
                var bat = ch.SuitBattery; var src = bat != null ? bat.ResourceSource : null;
                if (act == Act.Drain)
                {
                    float left = src.RemainingCapacityByType(MyResourceDistributorComponent.ElectricityId);
                    float level = ch.SuitEnergyLevel;                      // the suit's own fraction: full = left / level
                    float max = level > 1e-4f ? left / level : left;
                    float take = DrainPerPeriod(max);
                    src.SetRemainingCapacityByType(MyResourceDistributorComponent.ElectricityId, Math.Max(0f, left - take));
                    Drained++; Last = pl.DisplayName + ": the suit holds the bloom off (" + (100 * Math.Max(0f, left - take) / Math.Max(max, 1e-9f)).ToString("0") + " % left)";
                    continue;
                }
                ch.DoDamage(HurtSuitSpent, MyDamageType.Environment, true);
                Hurt++; Last = pl.DisplayName + ": suit spent in bloom water, " + HurtSuitSpent + " health";
            }
        }

        internal enum Act { Drain, HurtSpent, HurtOpen }
        /// <summary>The rule (CHOSEN "suit first, then health", the game's own temperature rule): the helmet open with the eyes in
        /// it hurts at once (the game's extreme level); otherwise a suit with charge pays; a spent suit lets it through.</summary>
        internal static Act Decide(bool helmetClosed, bool eyesUnder, bool suitHasCharge)
        {
            if (!helmetClosed && eyesUnder) return Act.HurtOpen;
            return suitHasCharge ? Act.Drain : Act.HurtSpent;
        }
        static bool src0(MyCharacter ch) { var b = ch.SuitBattery; var src = b != null ? b.ResourceSource : null; return src != null && src.HasCapacityRemaining; }
        /// <summary>The suit's share of a period: a full battery lasts SuitMinutes in the bloom.</summary>
        internal static float DrainPerPeriod(float fullCapacity) { return (float)(fullCapacity * (Period / 60.0) / (SuitMinutes * 60.0)); }

        /// <summary>How deep a point is under bloom water, from the planet's manifest (its lakes' levels and liquids, scaled to the
        /// planet as Hydration does). False where no bloom water stands over the point.</summary>
        internal static bool BloomDepth(Vector3D p, out double depth)
        {
            depth = 0;
            var planet = MyGamePruningStructure.GetClosestPlanet(p); if (planet == null) return false;
            var m = HydrationDriver.For(planet); if (m == null || m.LakeKind == null || m.LakeIds == null) return false;
            Vector3D c = planet.PositionComp.GetPosition(), d = p - c; double r = d.Length(); if (!(r > 0)) return false;
            d /= r;
            double k = m.MinRadius > 0 && planet.MinimumRadius > 0 ? planet.MinimumRadius / m.MinRadius : 1.0;
            return BloomDepthIn(m, d, r / k, out depth, k);
        }

        /// <summary>The manifest half of BloomDepth (no game objects: the checks call it): r in the manifest's own metres.</summary>
        internal static bool BloomDepthIn(Manifest m, Vector3D dir, double r, out double depth, double k = 1)
        {
            depth = 0;
            if (m.Ocean(dir)) { if (m.SeaKind != Liquids.BloomKind || double.IsNaN(m.SeaRadius)) return false; depth = (m.SeaRadius - r) * k; return depth > 0; }
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, dir.Y))), lon = Math.Atan2(dir.X, -dir.Z);
            int j = Math.Max(0, Math.Min(m.LakeH - 1, (int)((0.5 - lat / Math.PI) * m.LakeH))), i = Math.Max(0, Math.Min(m.LakeW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * m.LakeW)));
            int id = m.LakeIds[j * m.LakeW + i];
            if (id <= 0 || id - 1 >= m.LakeKind.Length || m.LakeKind[id - 1] != Liquids.BloomKind) return false;
            depth = (m.Lakes[id - 1].Level - r) * k;
            return depth > 0;
        }

        internal static string Describe()
        {
            return "toxic water: " + (Off ? "OFF (" + Fault + ")" : "on") + "; periods " + Periods + ", in bloom water " + InBloom + ", suit drained " + Drained + ", hurt " + Hurt + "; " + Last;
        }
    }
}
