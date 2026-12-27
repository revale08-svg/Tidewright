// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master). Namespace HopelessWorlds.
// 2026-10-31 THE VERSION HANDSHAKE (Revale's Torch playtest gap list, must-ship 1: "no version handshake -- a player with another build
// gets different voxel material numbers and nobody is told"). A player's plugin says hello with WHO it is: the plugin, its version, its
// build (the compiled module's id: every build of a DLL has its own, and the same DLL has the same on every machine) and the game's
// voxel material table (how many, and a hash of index:name in index order -- the plugins add their own ice materials, and a player whose
// table differs from the server's sees the wrong ground). The server answers with its own. Each side compares: a difference is a clear
// chat line on the player's side and a WARNING line in both logs, naming both builds. The server logs every player's build on join.
// An older player's plugin says hello with one byte (no version): the server logs that it is an older build.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HopelessWorlds
{
    internal sealed class NetHello
    {
        internal const byte Format = 1;
        public string Plugin = "", Version = "", Build = "";
        public int Mats = -1;                 // voxel materials in the game's table (-1: not read)
        public string MatHash = "";
        public byte[] Nonce;                  // a player's hello only: the server's TOKEN must echo it (Net.AcceptToken)

        /// <summary>This machine's hello (game thread, once the definitions are loaded).</summary>
        internal static NetHello Mine(string plugin, string version)
        {
            var h = new NetHello { Plugin = plugin ?? "", Version = version ?? "", Build = BuildOf(typeof(NetHello).Assembly) };
            try { int n; h.MatHash = GameMaterials(out n); h.Mats = n; } catch (Exception ex) { h.Mats = -1; h.MatHash = ""; WLog.Line("net: the voxel material table could not be read for the hello -- " + ex.Message); }
            return h;
        }

        /// <summary>The build: the first 8 hex digits of the compiled module's id (Torch loads from bytes, so there is no file to hash).</summary>
        internal static string BuildOf(System.Reflection.Assembly a)
        {
            try { return a.ManifestModule.ModuleVersionId.ToString("N").Substring(0, 8); } catch (Exception) { return "?"; }
        }

        /// <summary>The game's voxel material table: index:subtype in index order, hashed (FNV-1a 64).</summary>
        static string GameMaterials(out int count)
        {
            var list = new List<KeyValuePair<int, string>>();
            foreach (var d in Sandbox.Definitions.MyDefinitionManager.Static.GetVoxelMaterialDefinitions()) list.Add(new KeyValuePair<int, string>(d.Index, d.Id.SubtypeName));
            count = list.Count;
            return MaterialHash(list);
        }

        /// <summary>Game-free: the hash of a table of (index, name), in index order whatever order it is given in.</summary>
        internal static string MaterialHash(IEnumerable<KeyValuePair<int, string>> table)
        {
            var l = new List<KeyValuePair<int, string>>(table);
            l.Sort((x, y) => x.Key != y.Key ? x.Key.CompareTo(y.Key) : string.CompareOrdinal(x.Value, y.Value));
            ulong h = 14695981039346656037UL;
            foreach (var kv in l)
                foreach (byte c in Encoding.UTF8.GetBytes(kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + kv.Value + ";")) { h ^= c; h *= 1099511628211UL; }
            return h.ToString("x16");
        }

        /// <summary>nonce: a player's hello carries it after everything else; the server's version answer has none.</summary>
        internal byte[] Bytes(byte kind, byte[] nonce = null)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(kind); w.Write(Format); w.Write(Plugin ?? ""); w.Write(Version ?? ""); w.Write(Build ?? ""); w.Write(Mats); w.Write(MatHash ?? "");
            if (nonce != null) w.Write(nonce);
            w.Flush(); return ms.ToArray();
        }

        /// <summary>The hello in a message, from the offset after its kind byte; null if it has none (an older build's one-byte hello) or is
        /// unreadable. Nonce stays null when the message does not end with exactly one.</summary>
        internal static NetHello Read(byte[] b, int offset = 1)
        {
            if (b == null || offset < 0 || b.Length < offset + 2) return null;
            try
            {
                var ms = new MemoryStream(b, offset, b.Length - offset); var r = new BinaryReader(ms);
                if (r.ReadByte() != Format) return null;
                var h = new NetHello { Plugin = r.ReadString(), Version = r.ReadString(), Build = r.ReadString(), Mats = r.ReadInt32(), MatHash = r.ReadString() };
                if (ms.Length - ms.Position == Net.TokenLength) h.Nonce = r.ReadBytes(Net.TokenLength);
                return h;
            }
            catch (Exception) { return null; }
        }

        internal string Describe()
        {
            return Plugin + " " + Version + " (build " + Build + (Mats >= 0 ? ", " + Mats + " voxel materials #" + (MatHash.Length >= 6 ? MatHash.Substring(0, 6) : MatHash) : ", voxel materials not read") + ")";
        }

        /// <summary>Null when the two match; otherwise one line naming both (server first). A table not read on either side is not compared.</summary>
        internal static string Mismatch(NetHello server, NetHello player)
        {
            if (server == null || player == null) return "the other side sent no version (an older build): server " + (server != null ? server.Describe() : "older build") + ", player " + (player != null ? player.Describe() : "older build");
            var why = new List<string>();
            if (server.Version != player.Version) why.Add("version");
            if (server.Build != player.Build) why.Add("build");
            if (server.Mats >= 0 && player.Mats >= 0 && (server.Mats != player.Mats || server.MatHash != player.MatHash)) why.Add("voxel material table");
            if (why.Count == 0) return null;
            return "different " + string.Join(", ", why.ToArray()) + ": server " + server.Describe() + ", player " + player.Describe() + " -- use the server's two DLLs (see the tester card)";
        }
    }
}
