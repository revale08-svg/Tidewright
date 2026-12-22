// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
using System;

namespace HopelessWorlds
{
    internal static class WLog
    {
        /// <summary>The host plugin's log (Hydro: Log.Line; Water: Log.Line); a no-op until set.</summary>
        internal static Action<string> Sink;
        /// <summary>The host plugin's folder for written files (shaders, textures); null until its log opens.</summary>
        internal static Func<string> FolderOf;
        internal static string Folder { get { return FolderOf != null ? FolderOf() : null; } }
        internal static void Line(string s) { var k = Sink; if (k != null) k(s); }
        /// <summary>The host's fallback for a shared file its DLL does not embed (Water: a Pulsar source build, which embeds no
        /// resources and hands the plugin its asset folders instead); given the resource name, returns the file or null.</summary>
        internal static Func<string, System.IO.Stream> OpenAsset;
        /// <summary>A shared resource: embedded in the DLL, else the host's fallback; null if neither has it.</summary>
        internal static System.IO.Stream Open(string resource)
        {
            var s = typeof(WLog).Assembly.GetManifestResourceStream(resource);
            if (s != null) return s;
            var f = OpenAsset;
            if (f == null) return null;
            try { return f(resource); } catch (Exception ex) { Line("asset " + resource + ": " + ex.Message); return null; }
        }
        /// <summary>The shared resource's path in the shared tree ("HopelessWorlds.assets.Methane.dds" -> "assets/Methane.dds").</summary>
        internal static string RelativePath(string resource)
        {
            const string P = "HopelessWorlds.";
            if (resource == null || !resource.StartsWith(P)) return null;
            string rest = resource.Substring(P.Length); int dot = rest.IndexOf('.');
            return dot > 0 ? rest.Substring(0, dot) + "/" + rest.Substring(dot + 1) : null;
        }
        /// <summary>The embedded shader's resource name: the same in both plugins' builds.</summary>
        internal const string ShaderResource = "HopelessWorlds.shaders.BillboardWater.hlsli";
        /// <summary>The host plugin's name prefix for its materials and written files ("HopelessHydro", "HopelessWater").</summary>
        internal static string Prefix
        {
            get { _prefixRead = true; return _prefix; }
            // a name built before the host set its prefix carries the wrong one (a material drawn but never defined): say so
            set
            {
                if (Locked) return;   // 2026-11-05 Hopeless Waters: one prefix for the one DLL, set by the coordinator before either half starts
                if (_prefixRead && value != _prefix) Line("WARNING: the plugin prefix changed to " + value + " after " + _prefix + " was already used"); _prefix = value;
            }
        }
        static string _prefix = "HopelessWorlds"; static bool _prefixRead;
        /// <summary>2026-11-05: set by Hopeless Waters' coordinator after it sets Prefix: the halves' own settings are then ignored (the
        /// 09:40 game run logged "prefix changed to HopelessHydro after HopelessWater was already used": Water's start read one name,
        /// everything after used the other).</summary>
        internal static bool Locked;
        /// <summary>A further material of the host's that the render thread's readout reports on (Hydro: its effects); may be null.</summary>
        internal static string ExtraMaterial;
    }
}
