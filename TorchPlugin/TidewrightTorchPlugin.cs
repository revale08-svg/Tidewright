using System;
using Torch;
using Torch.API;

namespace Tidewright.Torch
{
    /// <summary>
    /// Headless Torch dedicated-server entry point for Tidewright.
    /// Developed by Revale &amp; ToothlessOneX.
    /// </summary>
    public class TidewrightTorchPlugin : TorchPluginBase
    {
        bool _failed;
        long _ticks;

        static string InstanceFolder(ITorchBase torch)
        {
            try
            {
                object cfg = torch == null ? null : torch.GetType().GetProperty("Config").GetValue(torch, null);
                string path = cfg == null ? null : cfg.GetType().GetProperty("InstancePath").GetValue(cfg, null) as string;
                return string.IsNullOrEmpty(path) ? null : System.IO.Path.GetFullPath(path);
            }
            catch (Exception ex)
            {
                try { HopelessWorlds.WLog.Line("torch: InstancePath lookup failed, falling back to default config folder -- " + ex.Message); } catch (Exception) { }
                return null;
            }
        }

        public override void Init(ITorchBase torch)
        {
            base.Init(torch);
            try
            {
                HopelessWorlds.Net.Headless = true;
                HopelessWorlds.Net.HostFolder = InstanceFolder(torch);
                TidewrightHost.Start(null);
                HopelessWorlds.Net.RegisterSessionComponents(typeof(TidewrightTorchPlugin).Assembly);
            }
            catch (Exception ex)
            {
                _failed = true;
                try { HopelessWorlds.WLog.Line("torch: Tidewright could not start -- " + ex); } catch (Exception) { }
            }
        }

        public override void Update()
        {
            if (_failed) return;
            if (++_ticks % 600 == 0)
                HopelessWorlds.Net.RegisterSessionComponents(typeof(TidewrightTorchPlugin).Assembly);
            try { TidewrightHost.Update(); }
            catch (Exception ex)
            {
                _failed = true;
                try { HopelessWorlds.WLog.Line("torch: Tidewright stopped -- " + ex); } catch (Exception) { }
            }
        }

        public override void Dispose()
        {
            try { TidewrightHost.Stop(); } catch (Exception) { }
        }
    }
}
