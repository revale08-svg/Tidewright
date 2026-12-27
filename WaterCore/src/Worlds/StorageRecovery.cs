// World-storage recovery across builds. SE names a mod/plugin's world-storage folder after the calling assembly
// (<world>\Storage\<assembly>), and Pulsar compiles source plugins into assemblies with a random name suffix, so a file written by
// one build is invisible to the next through MyAPIGateway.Utilities. This finds it: the newest file of that name in any folder
// under <world>\Storage. It only reads; the caller writes the data back through the world-storage API.
using System;
using System.IO;
using Sandbox.Game.World;

namespace HopelessWorlds
{
    internal static class StorageRecovery
    {
        /// <summary>The newest &lt;root&gt;\Storage\*\fileName over the given world folders; null if there is none.</summary>
        internal static string FindNewest(string fileName, params string[] worldRoots)
        {
            string newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string root in worldRoots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                string storage = Path.Combine(root, "Storage");
                if (!Directory.Exists(storage)) continue;
                foreach (string dir in Directory.GetDirectories(storage))
                {
                    string candidate = Path.Combine(dir, fileName);
                    if (!File.Exists(candidate)) continue;
                    DateTime modified = File.GetLastWriteTimeUtc(candidate);
                    if (newest == null || modified > newestTime) { newest = candidate; newestTime = modified; }
                }
            }
            return newest;
        }

        /// <summary>The same for the running world. The storage API writes under WorldSavePath (Saves\&lt;session name&gt;), which is not
        /// the loaded folder (CurrentPath) when the save folder was renamed, so both are searched.</summary>
        internal static string FindInSession(string fileName)
        {
            var s = MySession.Static;
            return s == null ? null : FindNewest(fileName, s.CurrentPath, s.WorldSavePath);
        }

        /// <summary>The lines of that file; null if there is none.</summary>
        internal static string[] ReadLinesInSession(string fileName)
        {
            string file = FindInSession(fileName);
            return file == null ? null : File.ReadAllLines(file);
        }
    }
}
