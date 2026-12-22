using System;
using System.Collections.Generic;
using HarmonyLib;
using VRage.Plugins;
using VRage.Utils;

namespace HopelessWaters
{
    /// <summary>Combined water and hydro runtime started by TidewrightHost.</summary>
    public sealed class Plugin
    {
        public const string Product = "Tidewright";
        public const string Version = HopelessWater.Brand.ProductVersion;

        HopelessWater.Plugin _water;
        HopelessHydro.Plugin _hydro;
        IReadOnlyDictionary<string, string> _assets;
        bool _initAttempted;

        /// <summary>Pulsar calls this before Init when source assets are supplied.</summary>
        public void LoadAssets(IReadOnlyDictionary<string, string> assets)
        {
            _assets = assets;
            EnsureModules();
            _water.LoadAssets(assets);
        }

        public void Init(object gameInstance)
        {
            Log(Product + " v" + HopelessWater.Brand.ProductVersion + " by Revale & ToothlessOneX");
            if (_initAttempted) return;
            _initAttempted = true;
            EnsureModules();

            // 2026-11-05: one name for the shared code's materials, textures and files -- Hydro's, the one the 0.1.1 game run ended on
            // (the halves each set their own; the second replaced the first after it had been read)
            HopelessWorlds.WLog.Prefix = HopelessHydro.Brand.Prefix; HopelessWorlds.WLog.Locked = true;
            Log("shared prefix: " + HopelessWorlds.WLog.Prefix + " (kept for both halves)");

            // Publish the planet-wide water model first. Hydro then joins the same runtime and
            // publishes its local solver state before either subsystem starts its Update loop.
            Run("Water initialization", () => _water.Init(gameInstance));
            Run("Hydro initialization", () => _hydro.Init(gameInstance));
            BiosphereCompatibility.Report(Log);
        }

        public void Update()
        {
            // Advance the local solver before water builds its per-frame surface snapshot. Both
            // systems share this one ordered lifecycle and one loaded assembly.
            // direct calls, not Run(label, () => ...): the lambdas capture 'this' and allocate a delegate every frame
            var hydro = _hydro;
            if (hydro != null)
            {
                try { hydro.Update(); }
                catch (Exception ex) { Log("Hydro update failed: " + ex); }
            }
            var water = _water;
            if (water != null)
            {
                try { water.Update(); }
                catch (Exception ex) { Log("Water update failed: " + ex); }
            }
        }

        public void Dispose()
        {
            // Tear down in reverse initialization order so hooks and workers are stopped cleanly.
            Run("Hydro shutdown", () => { if (_hydro != null) _hydro.Dispose(); });
            Run("Water shutdown", () => { if (_water != null) _water.Dispose(); });
            _hydro = null;
            _water = null;
        }

        void EnsureModules()
        {
            if (_water == null) _water = new HopelessWater.Plugin();
            if (_hydro == null) _hydro = new HopelessHydro.Plugin();
            if (_assets != null) _water.LoadAssets(_assets);
        }

        static void Run(string label, Action action)
        {
            try { action(); }
            catch (Exception ex) { Log(label + " failed: " + ex); }
        }

        static void Log(string message)
        {
            try { MyLog.Default.WriteLineAndConsole("[Tidewright] " + message); }
            catch { }
        }
    }
}
