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
//  15 TOKEN   2026-12-24 (Viktor #531): 128-bit CSPRNG session token sent server->client on Hello; all subsequent server->client messages
//             are unicast with token prefix for authentication against SE relay spoofing.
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
        internal const byte Clock = 1, Holes = 2, Break = 3, LakeList = 4, Config = 5, GameplayConfig = 6, Hello = 10, Version = 11, Request = 12, Reply = 13, GameplayUpdate = 14, Token = 15;
        static object _session; static bool _helloSent; static double _nextClock, _nextHoles; static int _holesSent = -1, _lakesSent = -1, _configSent = -1, _gameplaySent = -1;
        internal static long ClocksIn, HolesIn, BreaksIn, BreaksOut, Hellos, LakesIn, ConfigsIn, Requests, Refused, TokensIn, Rejected;
        internal static string Last = "nothing yet", VersionNote = "no answer yet";
        static NetHello _mine;
        static NetHello Mine() { if (_mine == null) _mine = NetHello.Mine("Tidewright", Plugin.Version); return _mine; }

        /// <summary>Game thread, every update (the server and the players).</summary>
        internal static void Tick(MySession s)
        {
            if (s == null || !s.Ready) return;
            if (!ReferenceEquals(s, _session))
            {
                _session = s; _helloSent = false; _holesSent = -1; _lakesSent = -1; _configSent = -1; _gameplaySent = -1;
                _mine = null; VersionNote = "no answer yet"; _nextClock = 0; _nextHoles = 0;
                Net.ClockFromServer = false; Net.ClockOffset = 0; Lakes.ServerSpecs = null;
                OceanConfig.FromServer = false; TidewrightConfig.RestoreLocalGameplay();
                Net.ClearTokens();
                Net.Listen(Channel, OnMessage);
            }
            if (!Net.Multiplayer) { Net.ServerConfirmed = true; return; }  // SP: always confirmed
            double now = s.ElapsedPlayTime.TotalSeconds;
            if (Net.Authority)
            {
                Net.ServerConfirmed = true;  // Host is always confirmed
                // Server: per-client unicast with token prefix instead of unauthenticated broadcast (Viktor #531)
                if (now >= _nextClock) { _nextClock = now + 10; SendToAllClientsWithToken(ClockBytes()); }
                if (IceHoles.Version != _holesSent && now >= _nextHoles) { _nextHoles = now + 2; _holesSent = IceHoles.Version; SendToAllClientsWithToken(HolesBytes()); }
                if (Lakes.SpecVersion != _lakesSent) { _lakesSent = Lakes.SpecVersion; SendToAllClientsWithToken(LakesBytes()); }
                if (OceanConfig.Version != _configSent) { _configSent = OceanConfig.Version; SendToAllClientsWithToken(ConfigBytes()); }
                if (TidewrightConfig.GameplayVersion != _gameplaySent) { _gameplaySent = TidewrightConfig.GameplayVersion; SendToAllClientsWithToken(GameplayConfigBytes()); }
            }
            else if (!_helloSent) { _helloSent = true; Net.ToServer(Channel, Mine().Bytes(Hello)); Last = "said hello to the server: " + Mine().Describe(); Log.Line("net: " + Last); }
        }

        // ------------------------------------------------------------------ per-client token-authenticated unicast (Viktor #531)

        /// <summary>Server: send message to all connected clients, prepending their individual token.</summary>
        static void SendToAllClientsWithToken(byte[] payload)
        {
            var clients = Net.GetTokenizedClients();
            foreach (var steamId in clients)
            {
                var token = Net.GetClientToken(steamId);
                if (token == null) continue;
                var msg = new byte[Net.TokenLength + payload.Length];
                Buffer.BlockCopy(token, 0, msg, 0, Net.TokenLength);
                Buffer.BlockCopy(payload, 0, msg, Net.TokenLength, payload.Length);
                Net.ToPlayer(Channel, msg, steamId);
            }
        }

        /// <summary>Server: send message to one client, prepending their token.</summary>
        static void SendToClientWithToken(byte[] payload, ulong steamId)
        {
            var token = Net.GetClientToken(steamId);
            if (token == null) { Net.ToPlayer(Channel, payload, steamId); return; }  // fallback for pre-token messages
            var msg = new byte[Net.TokenLength + payload.Length];
            Buffer.BlockCopy(token, 0, msg, 0, Net.TokenLength);
            Buffer.BlockCopy(payload, 0, msg, Net.TokenLength, payload.Length);
            Net.ToPlayer(Channel, msg, steamId);
        }

        // ------------------------------------------------------------------ message encoding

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
            SendToAllClientsWithToken(BreakBytes(at, min, max, cut));
        }
        internal static byte[] BreakBytes(Vector3D at, Vector3I min, Vector3I max, bool[] cut)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(Break); w.Write(at.X); w.Write(at.Y); w.Write(at.Z);
            w.Write(min.X); w.Write(min.Y); w.Write(min.Z); w.Write(max.X); w.Write(max.Y); w.Write(max.Z);
            var bits = new byte[(cut.Length + 7) / 8]; for (int i = 0; i < cut.Length; i++) if (cut[i]) bits[i >> 3] |= (byte)(1 << (i & 7));
            w.Write(bits.Length); w.Write(bits); w.Flush(); return ms.ToArray();
        }

        /// <summary>Read and validate a Break packet with strict bounds checking (Viktor #531 Fix B).</summary>
        internal static bool ReadBreak(byte[] b, int offset, out Vector3D at, out Vector3I min, out Vector3I max, out bool[] cut)
        {
            at = default(Vector3D); min = default(Vector3I); max = default(Vector3I); cut = null;
            // Minimum size: 3 doubles (at) + 6 ints (min/max) + 1 int (bitsLen) = 24 + 24 + 4 = 52 bytes
            if (b == null || offset < 0 || offset + 52 > b.Length) return false;
            try
            {
                var r = new BinaryReader(new MemoryStream(b, offset, b.Length - offset));
                double ax = r.ReadDouble(), ay = r.ReadDouble(), az = r.ReadDouble();
                if (!Net.IsFiniteInRange(ax, -1e9, 1e9) || !Net.IsFiniteInRange(ay, -1e9, 1e9) || !Net.IsFiniteInRange(az, -1e9, 1e9)) return false;
                at = new Vector3D(ax, ay, az);
                int minX = r.ReadInt32(), minY = r.ReadInt32(), minZ = r.ReadInt32();
                int maxX = r.ReadInt32(), maxY = r.ReadInt32(), maxZ = r.ReadInt32();
                min = new Vector3I(minX, minY, minZ); max = new Vector3I(maxX, maxY, maxZ);
                var sz = max - min + Vector3I.One;
                int bitsLen = r.ReadInt32();
                int bitsOffset = offset + 52;  // after at (24) + min/max (24) + bitsLen (4)
                if (!Net.ValidateBreakHeader(sz.X, sz.Y, sz.Z, bitsLen, b.Length, bitsOffset)) return false;
                var bits = r.ReadBytes(bitsLen);
                long totalCells = (long)sz.X * sz.Y * sz.Z;
                cut = new bool[totalCells];
                for (int i = 0; i < cut.Length; i++) cut[i] = (bits[i >> 3] & (1 << (i & 7))) != 0;
                return true;
            }
            catch (Exception) { return false; }
        }

        // ------------------------------------------------------------------ message handling

        static void OnMessage(byte[] b, ulong sender)
        {
            if (b == null || b.Length == 0) return;
            if (Net.Authority)
            {
                // Server: handle client messages (Hello, Request, GameplayUpdate)
                if (b[0] == Hello)
                {
                    Hellos++;
                    var theirs = NetHello.Read(b); string bad = NetHello.Mismatch(Mine(), theirs);
                    Log.Line("net: player " + sender + " joined with " + (theirs != null ? theirs.Describe() : "an older Hopeless Water (no version in its hello)") + (bad != null ? " -- WARNING " + bad : " (matches the server)"));
                    // Generate and send session token to this client (Viktor #531 Fix A)
                    var token = Net.GenerateClientToken(sender);
                    if (token != null)
                    {
                        var tokenMsg = new byte[1 + Net.TokenLength];
                        tokenMsg[0] = Token;
                        Buffer.BlockCopy(token, 0, tokenMsg, 1, Net.TokenLength);
                        Net.ToPlayer(Channel, tokenMsg, sender);  // Token sent without prefix (bootstrapping)
                    }
                    Net.ToPlayer(Channel, Mine().Bytes(Version), sender);  // Version also sent without prefix (before token stored)
                    // Subsequent messages sent with token prefix
                    SendToClientWithToken(ClockBytes(), sender);
                    SendToClientWithToken(HolesBytes(), sender);
                    SendToClientWithToken(ConfigBytes(), sender);
                    SendToClientWithToken(LakesBytes(), sender);
                    SendToClientWithToken(GameplayConfigBytes(), sender);
                    Last = "a player said hello (" + sender + "): sent token, version, clock, " + IceHoles.Count + " hole(s), ocean settings and " + Lakes.LoadSpecs().Count + " lake(s)";
                }
                else if (b[0] == Request) ServerRequest(b, sender);
                else if (b[0] == GameplayUpdate) ServerGameplayUpdate(b, sender);
                return;
            }
            // Client: first check for bootstrap messages (Token, Version) that don't require token validation
            if (b[0] == Token && b.Length == 1 + Net.TokenLength)
            {
                TokensIn++;
                var token = new byte[Net.TokenLength];
                Buffer.BlockCopy(b, 1, token, 0, Net.TokenLength);
                Net.SetMyToken(token);
                Log.Line("net: received session token from server");
                return;
            }
            if (b[0] == Version)
            {
                var server = NetHello.Read(b); string bad = NetHello.Mismatch(server, Mine());
                VersionNote = bad == null ? "the server runs the same build (" + Mine().Describe() + ")" : "WARNING " + bad;
                Log.Line("net: " + VersionNote);
                if (bad != null) Plugin.Say("THE SERVER RUNS ANOTHER Tidewright: " + bad);
                return;
            }
            // All other server->client messages require token validation (Viktor #531 Fix A)
            var myToken = Net.GetMyToken();
            if (myToken == null || b.Length < Net.TokenLength + 1)
            {
                // No token yet or message too short — could be spoofed, ignore silently
                Rejected++;
                return;
            }
            if (!Net.VerifySessionToken(myToken, b, 0))
            {
                // Token mismatch — spoofed packet, ignore
                Rejected++;
                return;
            }
            // Token valid — process the actual message after the token
            byte kind = b[Net.TokenLength];
            int payloadStart = Net.TokenLength + 1;
            switch (kind)
            {
                case Clock:
                {
                    if (b.Length < payloadStart + 8) return;
                    double server = BitConverter.ToDouble(b, payloadStart);
                    if (!Net.IsFiniteInRange(server, 0, 1e12)) return;  // Sanity check
                    var ses = MySession.Static; if (ses == null) return;
                    Net.ClockOffset = server - ses.ElapsedPlayTime.TotalSeconds; Net.ClockFromServer = true; ClocksIn++;
                    if (ClocksIn == 1) Log.Line("net: the server's clock -- " + (server / 3600).ToString("0.00") + " h played, " + Net.ClockOffset.ToString("+0.0;-0.0") + " s from ours; the season: " + IceSeason.Date(IceSeason.Today()));
                    break;
                }
                case Holes:
                {
                    List<Vector3D> changed; int n = IceHoles.ReplaceAll(b, payloadStart, out changed); HolesIn++; Last = n + " hole(s) from the server (" + changed.Count + " changed)";
                    VoxelIce.HolesChanged(changed);                  // the windows round the changed holes are laid again (kept open / thin new ice)
                    break;
                }
                case Break:
                {
                    // Viktor #531 Fix B: strict bounds validation before allocation
                    Vector3D at; Vector3I min, max; bool[] cut;
                    if (!ReadBreak(b, payloadStart, out at, out min, out max, out cut))
                    {
                        Rejected++;
                        Log.Line("net: rejected malformed Break packet");
                        return;
                    }
                    // D5 removes voxel ice freezing, so ApplyBreak is a safe no-op after validation
                    int n = VoxelIce.ApplyBreak(at, min, max, cut); BreaksIn++; Last = "a break from the server: " + n + " voxels cut";
                    break;
                }
                case LakeList:
                {
                    var l = NetRelay.ReadLines(b, payloadStart); if (l == null) return; LakesIn++;
                    var specs = new List<LakeSpec>();
                    foreach (var line in l) { try { var sp = LakeSpec.FromLine(line); if (sp != null) specs.Add(sp); } catch (Exception) { } }
                    Last = specs.Count + " lake(s) from the server"; Log.Line("net: " + Last);
                    Plugin.ServerLakes(specs);
                    break;
                }
                case Config:
                {
                    var l = NetRelay.ReadLines(b, payloadStart); if (l == null) return; ConfigsIn++;
                    Plugin.ServerConfig(l);
                    break;
                }
                case GameplayConfig:
                {
                    var l = NetRelay.ReadLines(b, payloadStart); if (l == null) return;
                    TidewrightConfig.ApplyGameplayLines(l, true);
                    Log.Line("net: applied server gameplay settings");
                    break;
                }
                case Reply:
                {
                    var t = NetRelay.ReadText(b, payloadStart);
                    if (t != null) Plugin.Say(Net.SanitizeReply(t));  // Viktor #531 Fix B: sanitize Reply
                    break;
                }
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
            return "water net: " + (Net.Authority ? BreaksOut + " breaks sent, " + Hellos + " hellos answered, " + Requests + " commands run, " + Refused + " refused"
                : ClocksIn + " clocks, " + HolesIn + " hole lists, " + BreaksIn + " breaks, " + LakesIn + " lake lists, " + ConfigsIn + " ocean settings, " + TokensIn + " tokens from the server"
                + (Net.ClockFromServer ? " (clock offset " + Net.ClockOffset.ToString("0.0") + " s)" : "") + "; " + VersionNote
                + (Rejected > 0 ? "; " + Rejected + " rejected (spoofed/malformed)" : "")) + "; last: " + Last;
        }
    }
}
