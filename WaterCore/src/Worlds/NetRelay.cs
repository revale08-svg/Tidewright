// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master). Namespace HopelessWorlds.
// 2026-10-31 THE CHAT COMMANDS ON A SERVER (Revale's Torch playtest gap list, must-ship 5: "/water and /hydro change only the player's own
// plugin; the server never hears them"). A command that changes the world (fill, ocean, clear, pour, ...) typed by a player in a
// multiplayer game goes to the server as a REQUEST: the text, the player's position and the point he aims at. The server checks the
// sender's promote level (Keen's: Admin or Owner -- the same people who may use the game's own admin tools), runs it there, keeps the
// result in the world's files, sends the player the reply, and tells every player the new state. A command that only reads (status,
// here, help, probes, looks) stays on the player's own plugin. Single player and a listen host run every command at once, as before.
using System;
using System.Collections.Generic;
using System.IO;
using VRageMath;

namespace HopelessWorlds
{
    internal sealed class NetRequest
    {
        public string Text = "";
        public Vector3D Pos = new Vector3D(double.NaN, 0, 0);      // the player's character or ship
        public Vector3D Aim = new Vector3D(double.NaN, 0, 0);      // where he looks (NaN: nothing hit)

        internal byte[] Bytes(byte kind)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(kind); w.Write(Text ?? ""); w.Write(Pos.X); w.Write(Pos.Y); w.Write(Pos.Z); w.Write(Aim.X); w.Write(Aim.Y); w.Write(Aim.Z);
            w.Flush(); return ms.ToArray();
        }

        internal static NetRequest Read(byte[] b)
        {
            if (b == null || b.Length < 2) return null;
            try
            {
                var r = new BinaryReader(new MemoryStream(b, 1, b.Length - 1));
                var q = new NetRequest { Text = r.ReadString() };
                q.Pos = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                q.Aim = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                return q;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Read NetRequest starting from offset (for token-prefixed messages).</summary>
        internal static NetRequest Read(byte[] b, int offset)
        {
            if (b == null || offset < 0 || offset >= b.Length) return null;
            try
            {
                var r = new BinaryReader(new MemoryStream(b, offset, b.Length - offset));
                var q = new NetRequest { Text = r.ReadString() };
                q.Pos = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                q.Aim = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                return q;
            }
            catch (Exception) { return null; }
        }
    }

    internal static class NetRelay
    {
        /// <summary>The promote level a sender needs (Keen's MyPromoteLevel: None 0, Scripter 1, Moderator 2, SpaceMaster 3, Admin 4, Owner 5).</summary>
        internal const int NeedLevel = 4;

        /// <summary>The verbs of a command ("/water fill -0.9" -> ["fill", "-0.9"]); null if it is not this command.</summary>
        internal static string[] Verbs(string text, string command)
        {
            if (text == null) return null;
            string t = text.Trim();
            if (!t.StartsWith(command, StringComparison.OrdinalIgnoreCase)) return null;
            if (t.Length > command.Length && t[command.Length] != ' ') return null;
            return t.Substring(command.Length).Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Does this command change the world? always: verbs that always do; withArg: verbs that do only with an argument
        /// ("/water lakes" reads, "/water lakes off" changes).</summary>
        internal static bool Changes(string[] a, ICollection<string> always, ICollection<string> withArg)
        {
            if (a == null || a.Length == 0) return false;
            string v = a[0].ToLowerInvariant();
            if (always.Contains(v)) return true;
            return a.Length > 1 && withArg.Contains(v);
        }

        /// <summary>The server: may this player change the world? (Admin or Owner.) Single player and a listen host: yes for their own.</summary>
        internal static bool Allowed(ulong steamId, out string level)
        {
            level = "?";
            try
            {
                var ses = Sandbox.ModAPI.MyAPIGateway.Session; if (ses == null) return false;
                var p = ses.GetUserPromoteLevel(steamId); level = p.ToString();
                return (int)p >= NeedLevel;
            }
            catch (Exception ex) { level = "unknown (" + ex.Message + ")"; return false; }
        }

        /// <summary>The server: the position of a player's character or the ship he controls (NaN if he has none).</summary>
        internal static Vector3D PlayerPosition(ulong steamId)
        {
            try
            {
                var l = new List<VRage.Game.ModAPI.IMyPlayer>();
                Sandbox.ModAPI.MyAPIGateway.Players.GetPlayers(l, p => p != null && p.SteamUserId == steamId);
                foreach (var p in l)
                {
                    VRage.ModAPI.IMyEntity e = p.Controller != null && p.Controller.ControlledEntity != null ? p.Controller.ControlledEntity.Entity : (VRage.ModAPI.IMyEntity)p.Character;
                    if (e != null) return e.GetPosition();
                }
            }
            catch (Exception) { }
            return new Vector3D(double.NaN, 0, 0);
        }

        internal static byte[] TextBytes(byte kind, string s)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write(kind); w.Write(s ?? ""); w.Flush(); return ms.ToArray();
        }
        internal static string ReadText(byte[] b)
        {
            try { return new BinaryReader(new MemoryStream(b, 1, b.Length - 1)).ReadString(); } catch (Exception) { return null; }
        }

        /// <summary>Read text starting from offset (for token-prefixed messages).</summary>
        internal static string ReadText(byte[] b, int offset)
        {
            if (b == null || offset < 0 || offset >= b.Length) return null;
            try { return new BinaryReader(new MemoryStream(b, offset, b.Length - offset)).ReadString(); } catch (Exception) { return null; }
        }

        internal static byte[] LinesBytes(byte kind, IList<string> lines)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write(kind); w.Write(lines.Count); foreach (var s in lines) w.Write(s ?? ""); w.Flush(); return ms.ToArray();
        }
        internal static List<string> ReadLines(byte[] b)
        {
            try
            {
                var r = new BinaryReader(new MemoryStream(b, 1, b.Length - 1)); int n = r.ReadInt32();
                if (n < 0 || n > 100000) return null;
                var l = new List<string>(n); for (int i = 0; i < n; i++) l.Add(r.ReadString()); return l;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Read lines starting from offset (for token-prefixed messages).</summary>
        internal static List<string> ReadLines(byte[] b, int offset)
        {
            if (b == null || offset < 0 || offset >= b.Length) return null;
            try
            {
                var r = new BinaryReader(new MemoryStream(b, offset, b.Length - offset)); int n = r.ReadInt32();
                if (n < 0 || n > 100000) return null;
                var l = new List<string>(n); for (int i = 0; i < n; i++) l.Add(r.ReadString()); return l;
            }
            catch (Exception) { return null; }
        }
    }
}
