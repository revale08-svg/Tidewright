// Asset & shader stream resolver for Tidewright.
// Supports both:
//   1. Prebuilt DLLs (embedded manifest resources — Pulsar local release & Torch), and
//   2. Pulsar from-source builds (PluginHub <AssetFolder> via LoadAssets(string) or <Assets> via LoadAssets(IReadOnlyDictionary)).
using System;
using System.Collections.Generic;
using System.IO;

namespace HopelessWater
{
    internal static class PluginAssets
    {
        internal const string AssetsKey = "Assets", ShadersKey = "Shaders", WorldsKey = "Worlds";
        static IReadOnlyDictionary<string, string> _folders;
        static string _assetRoot;

        internal static void Set(IReadOnlyDictionary<string, string> folders) { _folders = folders; }

        internal static void SetRoot(string rootFolder)
        {
            _assetRoot = string.IsNullOrEmpty(rootFolder) ? null : rootFolder;
        }

        /// <summary>For the log: where assets came from.</summary>
        internal static string Describe()
        {
            bool hasDict = _folders != null && _folders.Count > 0;
            bool hasRoot = !string.IsNullOrEmpty(_assetRoot);
            if (!hasDict && !hasRoot) return "embedded resources";
            var parts = new List<string>();
            if (hasDict)
                foreach (var kv in _folders) parts.Add(kv.Key + "=" + kv.Value);
            if (hasRoot) parts.Add("AssetFolder=" + _assetRoot);
            return "embedded resources, else Pulsar assets (" + string.Join("; ", parts) + ")";
        }

        /// <summary>The embedded resource, else Pulsar asset folder candidate; null if neither exists.</summary>
        internal static Stream Open(string resource, string key, string relative)
        {
            var s = typeof(PluginAssets).Assembly.GetManifestResourceStream(resource);
            if (s != null) return s;

            string relNorm = string.IsNullOrEmpty(relative) ? null : relative.Replace('/', Path.DirectorySeparatorChar);
            string folder;
            if (_folders != null && !string.IsNullOrEmpty(key) && _folders.TryGetValue(key, out folder) && !string.IsNullOrEmpty(folder) && relNorm != null)
            {
                string path = Path.Combine(folder, relNorm);
                if (File.Exists(path)) return File.OpenRead(path);
            }

            if (!string.IsNullOrEmpty(_assetRoot))
            {
                Stream fromRoot = TryOpenUnderRoot(_assetRoot, resource, key, relNorm);
                if (fromRoot != null) return fromRoot;
            }
            return null;
        }

        static Stream TryOpenUnderRoot(string root, string resource, string key, string relNorm)
        {
            // 1. Direct relative path (e.g. shaders/BillboardWater.hlsli)
            if (relNorm != null)
            {
                string p = Path.Combine(root, relNorm);
                if (File.Exists(p)) return File.OpenRead(p);
                // Shaders folder layout: <AssetFolder>/shaders/water/<file> or <AssetFolder>/shaders/<file>
                if (key == ShadersKey)
                {
                    p = Path.Combine(root, "shaders", "water", relNorm);
                    if (File.Exists(p)) return File.OpenRead(p);
                    p = Path.Combine(root, "shaders", relNorm);
                    if (File.Exists(p)) return File.OpenRead(p);
                }
            }
            // 2. Shader resources passed through WLog.Open("HopelessWater.shaders.<file>")
            const string waterShaderPrefix = "HopelessWater.shaders.";
            if (!string.IsNullOrEmpty(resource) && resource.StartsWith(waterShaderPrefix, StringComparison.Ordinal))
            {
                string shaderFile = resource.Substring(waterShaderPrefix.Length).Replace('/', Path.DirectorySeparatorChar);
                string p = Path.Combine(root, "shaders", "water", shaderFile);
                if (File.Exists(p)) return File.OpenRead(p);
                p = Path.Combine(root, "shaders", shaderFile);
                if (File.Exists(p)) return File.OpenRead(p);
            }
            // 3. Embedded asset layout: <AssetFolder>/assets/embedded/water/<resource> and .../hydro/<resource>
            if (!string.IsNullOrEmpty(resource))
            {
                string p = Path.Combine(root, "assets", "embedded", "water", resource);
                if (File.Exists(p)) return File.OpenRead(p);
                p = Path.Combine(root, "assets", "embedded", "hydro", resource);
                if (File.Exists(p)) return File.OpenRead(p);
                if (relNorm != null)
                {
                    p = Path.Combine(root, "assets", relNorm);
                    if (File.Exists(p)) return File.OpenRead(p);
                }
            }
            return null;
        }
    }
}
