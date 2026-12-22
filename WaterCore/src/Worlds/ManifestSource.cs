// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// WHERE A PLANET'S WATER MANIFEST COMES FROM (stage 3, 2026-10-21; moved here from Hydro's Hydration.cs so Hopeless Water reads
// the same bodies Hydro does):
//   1. the planet's own mod ships it: <mod>/Data/Hydro/<planet subtype>.hydro (a baked planet such as Gaian);
//   2. else GaianProphesy's planet model makes one for any planet, Keen's or a mod's, from the planet's own maps and definition,
//      handed over through AppDomain data "HopelessWorlds.Manifest/1" (Func<string subtype, double radius, byte[]>); null
//      while it is still being made.
// A manifest is used only on the planet its mark names. A planet spawned at another size scales every radius by its own
// MinimumRadius over the manifest's (Scale).
using System;
using System.Collections.Generic;
using System.IO;
using Sandbox.Game.Entities;

namespace HopelessWorlds
{
    internal static class ManifestSource
    {
        internal const string ModelKey = "HopelessWorlds.Manifest/1";   // GaianProphesy WorldsModel.BridgeKey
        /// <summary>CHOSEN: follows for which an unmade model manifest is asked again before it counts as none (10 min at 1 Hz).</summary>
        internal const int ModelPatience = 600;
        static readonly Dictionary<string, int> _modelAsks = new Dictionary<string, int>();

        /// <summary>The manifest of this planet, freshly read (callers keep their own copy); building: the planet model is
        /// still making it, so ask again later rather than remember "none".</summary>
        /// <summary>2026-10-26 THE SPLIT (owner: "hydro is probable best suited for what it mainly effects and that is rivers ... hydro only does
        /// river and stream operations water handles the rest"): every body -- the sea and every lake, small ones too -- is Hopeless Water's;
        /// Hopeless Hydro has the rivers and streams. Applied to every manifest as it is read, in both plugins, whatever owners the file
        /// carries (the v4 split by size is no longer used). Returns how many lakes the file had given Water.</summary>
        internal static int Split(Manifest m)
        {
            if (m == null || m.Lakes == null) return 0;
            int was = 0; if (m.LakeOwner != null) foreach (var o in m.LakeOwner) if (o == 1) was++;
            var all = new byte[m.Lakes.Length]; for (int i = 0; i < all.Length; i++) all[i] = 1;
            m.LakeOwner = all; m.SeaOwner = 1; m.OwnerArea = 0;
            return was;
        }

        internal static Manifest Read(MyPlanet planet, out bool building)
        {
            var m = ReadFile(planet, out building);
            if (m != null) Split(m);
            return m;
        }

        static bool _ringSaid;
        static Manifest ReadFile(MyPlanet planet, out bool building)
        {
            building = false;
            var gen = planet != null ? planet.Generator : null; if (gen == null) return null;
            string sub = gen.Id.SubtypeName;
            // 2026-11-10 a ringworld's segment is not a round planet: its water is the ring's own (Hopeless Ring's water bridge, RingWater;
            // Hydro's ring mode). The Overlord's log 2026-11-10 09:49: the planet model made HopelessRing a round planet's sea at
            // r = 203,566 m and 529 lakes, and Hydro ran planet regions on the ring (r0 188 km) instead of its ring mode.
            if (sub == "HopelessRing") { if (!_ringSaid) { _ringSaid = true; WLog.Line("manifest: HopelessRing is a ringworld -- no planet manifest; its water is the ring's own (ring water, Hydro's ring mode)"); } return null; }
            string mod = gen.Context != null ? gen.Context.ModPath : null;
            if (!string.IsNullOrEmpty(mod))
            {
                string f = Path.Combine(Path.Combine(Path.Combine(mod, "Data"), "Hydro"), sub + ".hydro");
                try
                {
                    if (File.Exists(f))
                    {
                        Manifest m;
                        using (var s = File.OpenRead(f)) m = Manifest.Read(s);
                        if (m.Planet != sub) { WLog.Line("manifest: " + f + " belongs to '" + m.Planet + "', not to " + sub + " -- not used"); return null; }
                        WLog.Line("manifest: " + sub + " ships its water (" + f + "): " + Describe(m));
                        return m;
                    }
                }
                catch (Exception ex) { WLog.Line("manifest: the water manifest of " + sub + " could not be read (" + f + "): " + ex.Message); return null; }
            }
            return FromModel(sub, planet.AverageRadius, out building);
        }

        static Manifest FromModel(string sub, double radius, out bool building)
        {
            building = false;
            Func<string, double, byte[]> ask;
            try { ask = AppDomain.CurrentDomain.GetData(ModelKey) as Func<string, double, byte[]>; } catch (Exception) { ask = null; }
            if (ask == null) return null;                            // GaianProphesy is not here: no manifest
            byte[] bytes;
            try { bytes = ask(sub, radius); }
            catch (Exception ex) { WLog.Line("manifest: the planet model of " + sub + " threw: " + ex.Message); return null; }
            if (bytes == null)
            {
                int n; _modelAsks.TryGetValue(sub, out n); _modelAsks[sub] = ++n;
                if (n == 1) WLog.Line("manifest: " + sub + " ships no water; GaianProphesy's planet model is making it");
                building = n < ModelPatience;
                return null;
            }
            try
            {
                using (var s = new MemoryStream(bytes))
                {
                    var m = Manifest.Read(s);
                    WLog.Line("manifest: " + sub + " watered by the planet model (v" + m.Version + "): " + Describe(m));
                    return m;
                }
            }
            catch (Exception ex) { WLog.Line("manifest: the planet model's manifest for " + sub + " could not be read: " + ex.Message); return null; }
        }

        /// <summary>The planet's size over the manifest's: every radius in the manifest times this is the planet's own.</summary>
        internal static double Scale(Manifest m, double planetMinimumRadius)
        {
            return m != null && m.MinRadius > 0 && planetMinimumRadius > 0 ? planetMinimumRadius / m.MinRadius : 1.0;
        }

        internal static string Describe(Manifest m)
        {
            int water = 0; if (m.LakeOwner != null) foreach (var o in m.LakeOwner) if (o == 1) water++;
            return "sea " + (double.IsNaN(m.SeaRadius) ? "none" : (m.SeaKind == Liquids.MethaneKind ? "of methane " : "") + "at radius " + m.SeaRadius.ToString("0.0") + " m")
                 + ", " + m.Lakes.Length + " lakes, " + m.Nodes.Length + " river nodes, ocean mask " + m.MaskW + " x " + m.MaskH
                 + (m.LakeOwner != null ? "; Hopeless Water's: " + (m.SeaOwner == 1 && !double.IsNaN(m.SeaRadius) ? "the sea and " : "") + water + " lakes" : "");
        }
    }
}
