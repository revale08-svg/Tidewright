// THE LOG, WHERE THIS SESSION CAN READ IT.
//
// %AppData%\SpaceEngineers\HopelessWater\HopelessWater.log, flushed on every line. A log that only
// exists once it is large is not a log: the lines that answer "did it get this far" are the early
// ones, and they are read while the game is still running. Everything also goes to the game's own
// log with the plugin's name in front.
using System;
using System.IO;
using VRage.FileSystem;
using VRage.Utils;

namespace HopelessWater
{
    internal static class Log
    {
        static readonly object _lock = new object();
        static StreamWriter _w;
        internal static string Folder;
        internal static string Path_;

        internal static void Open()
        {
            lock (_lock)
            {
                if (_w != null) return;
                try
                {
                    // 2026-10-29 (Torch): the plugin starts before the game sets its file system -- the instance folder the adapter gave
                    // (MyFileSystem.UserDataPath THROWS until the game sets it -- CheckInitialized -- it does not return null: Torch/TorchStart)
                    string root = null; try { root = MyFileSystem.UserDataPath; } catch (Exception) { }
                    root = root ?? HopelessWorlds.Net.HostFolder ?? AppDomain.CurrentDomain.BaseDirectory;
                    Folder = Path.Combine(root, Brand.Prefix);
                    Directory.CreateDirectory(Folder);
                    Path_ = Path.Combine(Folder, Brand.Prefix + ".log");
                    // Keep the previous run's log beside this one: the run that went wrong is usually the last one.
                    if (File.Exists(Path_)) File.Copy(Path_, Path.Combine(Folder, Brand.Prefix + ".previous.log"), true);
                    _w = new StreamWriter(Path_, false) { AutoFlush = true };
                }
                catch (Exception ex)
                {
                    try { MyLog.Default.WriteLineAndConsole("[" + Brand.Prefix + "] could not open own log: " + ex); } catch { }
                }
            }
        }

        static bool QuietOnDedicated(string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            if (s.IndexOf("WARNING", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("FAULT", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("FAIL", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("EXCEPTION", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("mismatch", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("started", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return s.StartsWith("status:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("server status:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("manifest bodies:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("moving surface:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("gpu water", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("fourier sea:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("buoyancy", StringComparison.OrdinalIgnoreCase);
        }

        internal static void Line(string s)
        {
            string stamped = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s;
            lock (_lock)
            {
                try { if (_w != null) _w.WriteLine(stamped); } catch { }
            }
            try
            {
                if (Sandbox.Engine.Platform.Game.IsDedicated && QuietOnDedicated(s)) return;
                MyLog.Default.WriteLineAndConsole("[" + Brand.Prefix + "] " + s);
            }
            catch { }
        }

        internal static void Close()
        {
            lock (_lock) { try { if (_w != null) _w.Dispose(); } catch { } _w = null; }
        }
    }
}
