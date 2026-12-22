// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE LIQUIDS (Hopeless Worlds, 2026-10-21): water, and liquid methane where a planet's maker painted a methane sea or where
// only methane can be liquid (the planet model, GaianProphesy src/Model). What the swimmer, the look and the ice need of each.
// Owner, 2026-10-21: "methane seas with custom textures and buoyancy that would match liquid methane".
namespace HopelessWorlds
{
    internal struct LiquidProps
    {
        public string Name;
        public float Density;          // kg/m^3
        public float FreezeC;          // C: where its surface would freeze
        public bool FloatingIce;       // its solid floats on it (water: yes; methane: no -- solid methane is denser, JPL)
        public bool Toxic;             // it hurts a swimmer (suit first, then health: Toxic.cs)
        public bool Glows;             // it glows where it is disturbed, at night (the shader's bloom)
    }

    internal static class Liquids
    {
        public const byte WaterKind = 0, MethaneKind = 1, BloomKind = 2;
        // water: fresh 0 C (the sea's salt lowers it to -1.92 C: UNESCO 1983, S = 35; Ice.cs)
        public static readonly LiquidProps Water = new LiquidProps { Name = "water", Density = 1000f, FreezeC = 0f, FloatingIce = true };
        // liquid methane, NIST WebBook: 447 kg/m^3 at 94 K (Titan's surface; 451.5 at the 90.67 K triple point, 438.8 at 100 K);
        // it freezes at 90.67 K (-182.48 C); a person (985 kg/m^3) sinks in it "like an actual cannonball" (Planetary Society)
        public static readonly LiquidProps Methane = new LiquidProps { Name = "liquid methane", Density = 447f, FreezeC = -182.48f, FloatingIce = false };
        // THE BLOOM (owner, 2026-10-21: "glowing algal water on alien ... damage the player"): warm salty water thick with glowing
        // toxic plankton (Pyrodinium bahamense: glows blue-green when stirred, makes saxitoxin; found above 20 psu and 22 C).
        // Density: water of 20-35 psu at ~25 C, about 1015-1022 kg/m^3 -- 1020 taken; it freezes between -1.1 C (20 psu) and
        // -1.92 C (35 psu, UNESCO 1983) -- -1.5 taken. A swimmer floats a little higher than in fresh water.
        public static readonly LiquidProps Bloom = new LiquidProps { Name = "bloom water", Density = 1020f, FreezeC = -1.5f, FloatingIce = true, Toxic = true, Glows = true };
        public static LiquidProps Of(byte kind) { return kind == MethaneKind ? Methane : kind == BloomKind ? Bloom : Water; }
    }
}
