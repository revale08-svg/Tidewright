using System;
using System.Collections.Generic;
using System.Reflection;
using Sandbox.Game.Entities;
using VRageMath;

namespace HopelessWaters
{
    /// <summary>Checks the reflective surface used by Hopeless Biosphere's WaterLink and SurgeSway hooks.</summary>
    internal static class BiosphereCompatibility
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static void Report(Action<string> log)
        {
            var a = typeof(Plugin).Assembly;
            var missing = new List<string>();
            Type planetWater = Type(a, "HopelessWater.PlanetWater", missing);
            Type entry = planetWater == null ? null : planetWater.GetNestedType("Entry", BindingFlags.NonPublic);
            Method(planetWater, "For", Static, new[] { typeof(Vector3D) }, missing);
            Method(planetWater, "Shift", Static, new[] { typeof(MyPlanet), entry }, missing);
            Field(planetWater, "_by", Static, missing);
            Field(entry, "M", Instance, missing);
            Field(entry, "K", Instance, missing);

            Type manifest = Type(a, "HopelessWorlds.Manifest", missing);
            Method(manifest, "Ocean", Instance, new[] { typeof(Vector3D) }, missing);
            Method(manifest, "LakeAt", Instance, new[] { typeof(Vector3D) }, missing);
            Method(manifest, "OceanNear", Instance, new[] { typeof(Vector3D) }, missing);
            Method(manifest, "ClimateAt", Instance, new[] { typeof(Vector3D), typeof(double), typeof(double).MakeByRefType(), typeof(double).MakeByRefType() }, missing);
            foreach (string name in new[] { "SeaRadius", "SeaKind", "SeaSalt", "Lakes", "LakeKind", "R", "ClimMean" })
                Field(manifest, name, Instance, missing);

            Type waterBody = Type(a, "HopelessWater.WaterBody", missing);
            Type sample = Type(a, "HopelessWater.WaterSample", missing);
            Type lake = Type(a, "HopelessWater.WaterLake", missing);
            Type waves = Type(a, "HopelessWater.WaveSet", missing);
            Method(waterBody, "At", Static, new[] { typeof(Vector3D) }, missing);
            Field(sample, "Hit", Instance, missing);
            Field(sample, "Depth", Instance, missing);
            Field(sample, "Owner", Instance, missing);
            Field(lake, "Waves", Instance, missing);
            Field(waves, "Hs", Instance, missing);
            Field(waves, "Tp", Instance, missing);

            Type net = Type(a, "HopelessWorlds.Net", missing);
            Type season = Type(a, "HopelessWorlds.IceSeason", missing);
            Method(net, "WorldSeconds", Static, System.Type.EmptyTypes, missing);
            Field(season, "DaySeconds", Static, missing);

            // Hydro's own query is present in the combined assembly. The inspected Biosphere
            // source currently consumes WaterLink/SurgeSway and the shared clock, not this method.
            Type hydro = Type(a, "HopelessHydro.HydroSession", missing);
            Method(hydro, "WaterAt", Static, new[] { typeof(Vector3D) }, missing);

            // 2026-11-05: the one public water query (WaterQuery, v1): the drawn water's level and who draws it
            Type query = Type(a, "HopelessWaters.WaterQuery", missing);
            Method(query, "At", Static, new[] { typeof(Vector3D), typeof(double).MakeByRefType(), typeof(double).MakeByRefType(), typeof(Vector3D).MakeByRefType(), typeof(Vector3D).MakeByRefType(), typeof(int).MakeByRefType() }, missing);

            if (missing.Count == 0)
                log("Biosphere compatibility: seabed/environment water data, SurgeSway, shared season clock, Hydro water query surfaces and the public water query (HopelessWaters.WaterQuery v" + WaterQuery.Version + ") are present.");
            else
                log("Biosphere compatibility: missing reflected members: " + string.Join(", ", missing.ToArray()));
        }

        static Type Type(Assembly a, string name, List<string> missing)
        {
            var t = a.GetType(name, false);
            if (t == null) missing.Add(name);
            return t;
        }

        static void Method(Type t, string name, BindingFlags flags, Type[] parameters, List<string> missing)
        {
            if (t == null || t.GetMethod(name, flags, null, parameters, null) == null)
                missing.Add((t == null ? "<missing type>" : t.FullName) + "." + name);
        }

        static void Field(Type t, string name, BindingFlags flags, List<string> missing)
        {
            if (t == null || t.GetField(name, flags) == null)
                missing.Add((t == null ? "<missing type>" : t.FullName) + "." + name);
        }
    }
}
