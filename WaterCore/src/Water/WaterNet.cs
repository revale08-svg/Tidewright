// 2026-10-29 HOPELESS WATER'S MESSAGES BETWEEN THE SERVER AND THE PLAYERS (owner: the Torch server test -- "synced voxel ice", ice that
// holds grids, frozen-in ships). Each machine lays the same voxel ice from the same rules (IceShape, the season, the lake tiles), so the
// ice itself is never sent. What only the server decides is sent:
//   1 CLOCK   the server's world clock, every 10 s and to a player who says hello: the seasons and the holes' age on every machine
//             follow the server's (Net.ClockOffset).
//   2 HOLES   the server's holes (IceHoles), when they change (at most every 2 s) and on hello: a player's plugin keeps exactly these --
//             it leaves them open, and lays thin ice in them when they have refrozen, as the server does.
//   3 BREAK   a load broke the ice (VoxelIce.Load, on the server): the box and which of its voxels went; each player cuts the same voxels.
//   4 LAKES   2026-10-31 (Revale's gap list, must-ship 4): the world's remembered lakes (the /water fill pockets and surface fills, the
//             lines of <save>\HopelessWater.lakes), on hello and when they change: the server builds them too (buoyancy, swimming) and a
//             player's plugin builds exactly these (a player has no copy of the save's files).
//   5 CONFIG  the world's ocean levels and the automatic ice lakes setting (OceanConfig, kept in the server's world storage), on hello
//             and when they change.
//  10 HELLO   a player's plugin to the server when its world has loaded: send me the clock and the holes. 2026-10-31 (must-ship 1): with
//             its version, build and voxel material table (worlds/NetHello); the server logs it and answers with
//  11 VERSION the server's own. Either side that finds a difference says so (chat on the player's side, WARNING in both logs).
//  12 REQUEST 2026-10-31 (must-ship 5): a player's world-changing /water command (worlds/NetRelay), with where he stands.
//  13 REPLY   the server's answer to that player (the new state follows as LAKES / CONFIG to everyone).
// Channel 0x4857 ("HW"). Every message's first byte is its kind. The server ignores players' messages except HELLO; a player ignores
// HELLO. A player's plugin that receives nothing keeps working as before (its own clock, no holes).
using System;
using System.Collections.Generic;
using System.IO;
using Sandbox.Game.World;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class WaterNet
    {
        internal const ushort Channel = 0x4857;
        internal const byte Clock = 1, Holes = 2, Break = 3, LakeList = 4, Config = 5, GameplayConfig = 6, Hello = 10, Version = 11, Request = 12, Reply = 13, GameplayUpdate = 14;
        static object _session; static bool _helloSent; static double _nextClock, _nextHoles; static int _holesSent = -1, _lakesSent = -1, _configSent = -1, _gameplaySent = -1;
        internal static long ClocksIn, HolesIn, BreaksIn, BreaksOut, Hellos, LakesIn, ConfigsIn, Requests, Refused;
        internal static string Last = "nothing yet", VersionNote = "no answer yet";
        static NetHello _mine;
        static NetHello Mine() { if (_mine == null) _mine = NetHello.Mine("Tidewright", Plugin.Version); return _mine; }

        /// <summary>Game thread, every update (the server and the players).</summary>
        internal static void Tick(MySession s)
        {
            if (s == null || !s.Ready) return;
            if (!ReferenceEquals(s, _session)) { _session = s; _helloSent = false; _holesSent = -1; _lakesSent = -1; _configSent = -1; _gameplaySent = -1; _mine = null; VersionNote = "no answer yet"; _nextClock = 0; _nextHoles = 0; Net.ClockFromServer = false; Net.ClockOffset = 0; Lakes.ServerSpecs = null; OceanConfig.FromServer = false; TidewrightConfig.RestoreLocalGameplay(); Net.Listen(Channel, OnMessage); }
            if (!Net.Multiplayer) return;
            double now = s.ElapsedPlayTime.TotalSeconds;
            if (Net.Authority)
            {
                if (now >= _nextClock) { _nextClock = now + 10; Net.ToPlayers(Channel, ClockBytes()); }
                if (IceHoles.Version != _holesSent && now >= _nextHoles) { _nextHoles = now + 2; _holesSent = IceHoles.Version; Net.ToPlayers(Channel, HolesBytes()); }
                if (Lakes.SpecVersion != _lakesSent) { _lakesSent = Lakes.SpecVersion; Net.ToPlayers(Channel, LakesBytes()); }
                if (OceanConfig.Version != _configSent) { _configSent = OceanConfig.Version; Net.ToPlayers(Channel, ConfigBytes()); }
                if (TidewrightConfig.GameplayVersion != _gameplaySent) { _gameplaySent = TidewrightConfig.GameplayVersion; Net.ToPlayers(Channel, GameplayConfigBytes()); }
            }
            else if (!_helloSent) { _helloSent = true; Net.ToServer(Channel, Mine().Bytes(Hello)); Last = "said hello to the server: " + Mine().Describe(); Log.Line("net: " + Last); }
        }

        static byte[] ClockBytes()
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write(Clock); w.Write(Net.WorldSeconds()); w.Flush(); return ms.ToArray();
        }
        internal static byte[] LakesBytes()
        {
            var lines = new List<string>(); foreach (var sp in Lakes.LoadSpecs()) lines.Add(sp.ToLine());
            return NetRelay.LinesBytes(LakeList, lines);
        }
        internal static byte[] ConfigBytes() { return NetRelay.LinesBytes(Config, OceanConfig.Format()); }
        internal static byte[] GameplayConfigBytes() { return NetRelay.LinesBytes(GameplayConfig, TidewrightConfig.FormatGameplayLines()); }
        internal static void SendGameplayUpdate()
        {
            if (!Net.Multiplayer || Net.Authority) return;
            Net.ToServer(Channel, NetRelay.LinesBytes(GameplayUpdate, TidewrightConfig.FormatGameplayLines()));
        }

        static byte[] HolesBytes()
        {
            var h = IceHoles.Snapshot(); var b = new byte[h.Length + 1]; b[0] = Holes; Buffer.BlockCopy(h, 0, b, 1, h.Length); return b;
        }

        /// <summary>The server: a load broke these voxels (min..max in the planet's storage, cut: which went, x fastest); the players cut them too.</summary>
        internal static void SendBreak(Vector3D at, Vector3I min, Vector3I max, bool[] cut)
        {
            if (!Net.Multiplayer || !Net.Authority) return;
            BreaksOut++;
            Net.ToPlayers(Channel, BreakBytes(at, min, max, cut));
        }
        internal static byte[] BreakBytes(Vector3D at, Vector3I min, Vector3I max, bool[] cut)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(Break); w.Write(at.X); w.Write(at.Y); w.Write(at.Z);
            w.Write(min.X); w.Write(min.Y); w.Write(min.Z); w.Write(max.X); w.Write(max.Y); w.Write(max.Z);
            var bits = new byte[(cut.Length + 7) / 8]; for (int i = 0; i < cut.Length; i++) if (cut[i]) bits[i >> 3] |= (byte)(1 << (i & 7));
            w.Write(bits.Length); w.Write(bits); w.Flush(); return ms.ToArray();
        }
        internal static void ReadBreak(byte[] b, out Vector3D at, out Vector3I min, out Vector3I max, out bool[] cut)
        {
            var r = new BinaryReader(new MemoryStream(b, 1, b.Length - 1));
            at = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
            min = new Vector3I(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()); max = new Vector3I(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            int n = r.ReadInt32(); var bits = r.ReadBytes(n); var sz = max - min + 1; cut = new bool[sz.X * sz.Y * sz.Z];
            for (int i = 0; i < cut.Length; i++) cut[i] = (bits[i >> 3] & (1 << (i & 7))) != 0;
        }

        static void OnMessage(byte[] b, ulong sender)
        {
            if (b == null || b.Length == 0) return;
            if (Net.Authority)
            {
                if (b[0] == Hello)
                {
                    Hellos++;
                    var theirs = NetHello.Read(b); string bad = NetHello.Mismatch(Mine(), theirs);
                    Log.Line("net: player " + sender + " joined with " + (theirs != null ? theirs.Describe() : "an older Hopeless Water (no version in its hello)") + (bad != null ? " -- WARNING " + bad : " (matches the server)"));
                    Net.ToPlayer(Channel, Mine().Bytes(Version), sender);
                    Net.ToPlayer(Channel, ClockBytes(), sender); Net.ToPlayer(Channel, HolesBytes(), sender);
                    Net.ToPlayer(Channel, ConfigBytes(), sender); Net.ToPlayer(Channel, LakesBytes(), sender);
                    Net.ToPlayer(Channel, GameplayConfigBytes(), sender);
                    Last = "a player said hello (" + sender + "): sent the version, the clock, " + IceHoles.Count + " hole(s), the ocean settings and " + Lakes.LoadSpecs().Count + " lake(s)";
                }
                else if (b[0] == Request) ServerRequest(b, sender);
                else if (b[0] == GameplayUpdate) ServerGameplayUpdate(b, sender);
                return;
            }
            switch (b[0])
            {
                case Clock:
                {
                    double server = BitConverter.ToDouble(b, 1); var ses = MySession.Static; if (ses == null) return;
                    Net.ClockOffset = server - ses.ElapsedPlayTime.TotalSeconds; Net.ClockFromServer = true; ClocksIn++;
                    if (ClocksIn == 1) Log.Line("net: the server's clock -- " + (server / 3600).ToString("0.00") + " h played, " + Net.ClockOffset.ToString("+0.0;-0.0") + " s from ours; the season: " + IceSeason.Date(IceSeason.Today()));
                    break;
                }
                case Holes:
                {
                    List<Vector3D> changed; int n = IceHoles.ReplaceAll(b, 1, out changed); HolesIn++; Last = n + " hole(s) from the server (" + changed.Count + " changed)";
                    VoxelIce.HolesChanged(changed);                  // the windows round the changed holes are laid again (kept open / thin new ice)
                    break;
                }
                case Break:
                {
                    Vector3D at; Vector3I min, max; bool[] cut; ReadBreak(b, out at, out min, out max, out cut);
                    int n = VoxelIce.ApplyBreak(at, min, max, cut); BreaksIn++; Last = "a break from the server: " + n + " voxels cut";
                    break;
                }
                case Version:
                {
                    var server = NetHello.Read(b); string bad = NetHello.Mismatch(server, Mine());
                    VersionNote = bad == null ? "the server runs the same build (" + Mine().Describe() + ")" : "WARNING " + bad;
                    Log.Line("net: " + VersionNote);
                    if (bad != null) Plugin.Say("THE SERVER RUNS ANOTHER Tidewright: " + bad);
                    break;
                }
                case LakeList:
                {
                    var l = NetRelay.ReadLines(b); if (l == null) return; LakesIn++;
                    var specs = new List<LakeSpec>();
                    foreach (var line in l) { try { var sp = LakeSpec.FromLine(line); if (sp != null) specs.Add(sp); } catch (Exception) { } }
                    Last = specs.Count + " lake(s) from the server"; Log.Line("net: " + Last);
                    Plugin.ServerLakes(specs);
                    break;
                }
                case Config:
                {
                    var l = NetRelay.ReadLines(b); if (l == null) return; ConfigsIn++;
                    Plugin.ServerConfig(l);
                    break;
                }
                case GameplayConfig:
                {
                    var l = NetRelay.ReadLines(b); if (l == null) return;
                    TidewrightConfig.ApplyGameplayLines(l, true);
                    Log.Line("net: applied server gameplay settings");
                    break;
                }
                case Reply: { var t = NetRelay.ReadText(b); if (t != null) Plugin.Say(t); break; }
            }
        }

        /// <summary>A player's plugin: send a world-changing command to the server.</summary>
        internal static void SendRequest(NetRequest q) { Requests++; Net.ToServer(Channel, q.Bytes(Request)); }

        static void ServerRequest(byte[] b, ulong sender)
        {
            var q = NetRequest.Read(b); if (q == null) return;
            var a = NetRelay.Verbs(q.Text, Brand.Command);
            string level;
            if (!Plugin.Changes(a)) { Net.ToPlayer(Channel, NetRelay.TextBytes(Reply, "the server runs only world-changing " + Brand.Command + " commands; that one runs on your own plugin"), sender); return; }
            if (!NetRelay.Allowed(sender, out level))
            {
                Refused++; Log.Line("net: REFUSED '" + q.Text + "' from player " + sender + " (promote level " + level + "; needs Admin)");
                Net.ToPlayer(Channel, NetRelay.TextBytes(Reply, "the server refused '" + q.Text + "': only an admin may change the water (your level: " + level + ")"), sender);
                return;
            }
            Requests++;
            if (double.IsNaN(q.Pos.X)) q.Pos = NetRelay.PlayerPosition(sender);
            var replies = Plugin.RunFor(q);
            string reply = string.Join(" | ", replies.ToArray());
            Log.Line("net: ran '" + q.Text + "' for player " + sender + " (" + level + "): " + reply);
            Net.ToPlayer(Channel, NetRelay.TextBytes(Reply, "server: " + reply), sender);
            // the new state goes to every player in Tick (LAKES / CONFIG when their versions change)
        }

        static void ServerGameplayUpdate(byte[] b, ulong sender)
        {
            string level;
            if (!NetRelay.Allowed(sender, out level))
            {
                Refused++; Log.Line("net: REFUSED gameplay config update from player " + sender + " (promote level " + level + "; needs Admin)");
                Net.ToPlayer(Channel, NetRelay.TextBytes(Reply, "the server refused gameplay config change: admin required (your level: " + level + ")"), sender);
                return;
            }
            var l = NetRelay.ReadLines(b);
            if (l == null) return;
            if (TidewrightConfig.ApplyGameplayLines(l, false))
            {
                TidewrightConfig.Save();
                Log.Line("net: admin " + sender + " updated gameplay config; broadcasting to players");
                Net.ToPlayer(Channel, NetRelay.TextBytes(Reply, "server: gameplay settings updated and saved"), sender);
            }
        }

        internal static string Describe()
        {
            return "water net: " + (Net.Authority ? BreaksOut + " breaks sent, " + Hellos + " hellos answered, " + Requests + " commands run, " + Refused + " refused" : ClocksIn + " clocks, " + HolesIn + " hole lists, " + BreaksIn + " breaks, " + LakesIn + " lake lists, " + ConfigsIn + " ocean settings from the server" + (Net.ClockFromServer ? " (clock offset " + Net.ClockOffset.ToString("0.0") + " s)" : "") + "; " + VersionNote) + "; last: " + Last;
        }
    }
}
