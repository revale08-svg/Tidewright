using System;
using System.Collections.Generic;
#if !TIDEWRIGHT_HEADLESS
using VRage.Plugins;
#endif

namespace Tidewright
{
    /// <summary>
    /// Standalone host lifecycle for Tidewright (Pulsar client and Torch headless dedicated server).
    /// Developed by Revale &amp; ToothlessOneX.
    /// </summary>
    public static class TidewrightHost
    {
        static HopelessWaters.Plugin _waters;

        public static void LoadAssets(IReadOnlyDictionary<string, string> assets)
        {
            if (_waters == null) _waters = new HopelessWaters.Plugin();
            _waters.LoadAssets(assets);
        }

        public static void LoadAssets(string folder)
        {
            HopelessWater.PluginAssets.SetRoot(folder);
        }

        public static void Start(object gameInstance)
        {
            if (_waters == null) _waters = new HopelessWaters.Plugin();
            _waters.Init(gameInstance);
            HopelessWorlds.WaterModSuppressor.Start();
#if !TIDEWRIGHT_HEADLESS
            HopelessWater.TidewrightConfigScreen.ApplyClientSettingsToLive();
#endif
        }

        public static void Update()
        {
            if (_waters != null) _waters.Update();
        }

        public static void Stop()
        {
#if !TIDEWRIGHT_HEADLESS
            try { HopelessWater.GpuWave4.RevokeOceanShore(); } catch (Exception) { }
            try { HopelessWater.WaterSurfaceMap.Stop(); } catch (Exception) { }
            try { HopelessWater.WaterSurfaceMap.DropDeviceGpu(); } catch (Exception) { }
            try { HopelessWater.WaterRenderBus.Detach(); } catch (Exception) { }
#endif
            try
            {
                if (_waters != null) _waters.Dispose();
            }
            catch (Exception)
            {
            }

            _waters = null;
            try { HopelessWorlds.WaterModSuppressor.Stop(); } catch (Exception) { }
        }
    }

#if !TIDEWRIGHT_HEADLESS
    public sealed class TidewrightPlugin : IPlugin
    {
        public void LoadAssets(IReadOnlyDictionary<string, string> assets)
        {
            TidewrightHost.LoadAssets(assets);
        }

        public void LoadAssets(string folder)
        {
            TidewrightHost.LoadAssets(folder);
        }

        public void Init(object gameInstance)
        {
            TidewrightHost.Start(gameInstance);
        }

        public void Update()
        {
            TidewrightHost.Update();
        }

        public void Dispose()
        {
            TidewrightHost.Stop();
        }

        public void OpenConfigDialog()
        {
            HopelessWater.TidewrightConfigScreen.Open();
        }
    }
#endif
}
