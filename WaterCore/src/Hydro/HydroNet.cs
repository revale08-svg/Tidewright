// 2026-10-29 HOPELESS HYDRO'S MESSAGES BETWEEN THE SERVER AND THE PLAYERS (owner: the Torch server test). The rivers' ice is the same
// function of the season on every machine (IceSeason), so the ice is not sent; what only the server decides is:
//   1 CLOCK    the server's world clock, every 10 s and on hello (the seasons on a player's plugin follow the server's: Net.ClockOffset).
//   2 BREAK    a load broke the ice (IceSolid.Load, on the server): the place and the radius; each player opens the same columns, which then
//              refreeze from nothing (Late) as the server's do.
//   3 HISTORY  2026-10-31 (Revale's gap list, must-ship 2: "a player who joins late sees none of the holes broken before he came"): on
//              hello, every break the server still remembers -- the place, the radius and how thick the server's ice there is NOW, so
//              the late player opens the same hole at the same stage of refreezing. A player keeps breaks that arrive before his own
//              region's ice exists and lays them when it begins.
//  10 HELLO    a player's plugin to the server when its world has loaded; 2026-10-31: with its version, build and voxel material table
//              (worlds/NetHello). The server logs it and answers with
//  11 VERSION  the server's own. Either side that finds a difference says so (chat on the player's side, WARNING in both logs).
//  12 REQUEST  2026-10-31 (must-ship 5): a player's world-changing /hydro command (worlds/NetRelay), with where he stands and aims.
//  13 REPLY    the server's answer to that player.
//  14 EXEC     the server ran a player's command: every player's plugin runs the same command at the same aim point, so each machine's
//              own simulation gets the same water (Hydro's rivers run on every machine; only their decisions are the server's).
//  15 TOKEN    2026-12-24 (Viktor #531): 128-bit CSPRNG session token sent server->client on Hello; all subsequent server->client messages
//              are unicast with token prefix for authentication against SE relay spoofing.
// Channel 0x4848 ("HH"). The first byte is the kind.
using System;
using System.Collections.Generic;
using System.IO;
using Sandbox.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    /// <summary>2026-10-31: the breaks the server remembers for late joiners (game-free; test/TorchCheck).</summary>
    internal sealed class IceHistory
    {
        internal const int Max = 1024;
        internal struct Entry { public Vector3D At; public double Radius; public float H; }     // H: the ice there now (m; -1 unknown)
        internal readonly List<Entry> Items = new List<Entry>();

        internal void Add(Vector3D at, double radius) { Items.Add(new Entry { At = at, Radius = radius, H = 0 }); if (Items.Count > Max) Items.RemoveAt(0); }

        /// <summary>The server, before sending: each entry's ice now (sample: m, NaN when the server's region does not hold it, +inf when the
        /// hole has healed back to the season's ice -- then it is forgotten).</summary>
        internal void Refresh(Func<Vector3D, double> sample)
        {
            for (int k = Items.Count - 1; k >= 0; k--)
            {
                var e = Items[k]; double h = sample(e.At);
                if (double.IsPositiveInfinity(h)) { Items.RemoveAt(k); continue; }
                e.H = double.IsNaN(h) ? -1f : (float)h; Items[k] = e;
            }
        }

        internal byte[] Bytes(byte kind)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(kind); w.Write(Items.Count);
            foreach (var e in Items) { w.Write(e.At.X); w.Write(e.At.Y); w.Write(e.At.Z); w.Write(e.Radius); w.Write(e.H); }
            w.Flush(); return ms.ToArray();
        }

        /// <summary>Read and validate History with bounds checking (Viktor #531 Fix B).</summary>
        internal static List<Entry> Read(byte[] b, int offset)
        {
            if (b == null || offset < 0 || offset + 4 > b.Length) return new List<Entry>();
            var r = new BinaryReader(new MemoryStream(b, offset, b.Length - offset)); int n = r.ReadInt32();
            if (n < 0 || n > Max * 4) return new List<Entry>();
            // Each entry: 3 doubles (24) + 1 double (8) + 1 float (4) = 36 bytes
            if (offset + 4 + n * 36 > b.Length) return new List<Entry>();
            var l = new List<Entry>(n);
            for (int k = 0; k < n; k++)
            {
                double ax = r.ReadDouble(), ay = r.ReadDouble(), az = r.ReadDouble();
                double radius = r.ReadDouble();
                float h = r.ReadSingle();
                // Validate finite values
                if (!Net.IsFiniteInRange(ax, -1e9, 1e9) || !Net.IsFiniteInRange(ay, -1e9, 1e9) || !Net.IsFiniteInRange(az, -1e9, 1e9)) continue;
                if (!Net.IsFiniteInRange(radius, 0, 10000)) continue;
                if (float.IsNaN(h) || float.IsInfinity(h) || h < -1 || h > 10000) continue;
                l.Add(new Entry { At = new Vector3D(ax, ay, az), Radius = radius, H = h });
            }
            return l;
        }

        /// <summary>Legacy Read without offset (for Bytes encoding, not untrusted input).</summary>
        internal static List<Entry> Read(byte[] b)
        {
            var r = new BinaryReader(new MemoryStream(b, 1, b.Length - 1)); int n = r.ReadInt32();
            if (n < 0 || n > Max * 4) return new List<Entry>();
            var l = new List<Entry>(n);
            for (int k = 0; k < n; k++) l.Add(new Entry { At = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble()), Radius = r.ReadDouble(), H = r.ReadSingle() });
            return l;
        }
    }

    /// <summary>2026-10-31 (must-ship 6): the server simulates ONE river region (round the first player). Players outside it get no rivers
    /// from the server; until there are several regions, the server says so in its log. Game-free decision (test/TorchCheck).</summary>
    internal sealed class RegionWatch
    {
        internal const double Every = 600;           // s between repeats of the same warning
        int _lastOutside = -1; double _lastAt = double.NegativeInfinity;
        /// <summary>The warning to log now, or null: when the number of players outside changes, or every 10 minutes while some are.</summary>
        internal string Check(IList<Vector3D> players, Func<Vector3D, bool> inside, double now, string region)
        {
            int outside = 0; for (int k = 1; k < players.Count; k++) if (!inside(players[k])) outside++;
            if (players.Count > 0 && !inside(players[0])) outside++;       // even the first: the region may not have caught up yet
            bool say = outside != _lastOutside ? (outside > 0 || _lastOutside > 0) : (outside > 0 && now - _lastAt >= Every);
            if (!say) return null;
            _lastOutside = outside; _lastAt = now;
            if (outside == 0) return "single region: every player (" + players.Count + ") is inside the simulated river region again";
            return "WARNING single region: " + outside + " of " + players.Count + " player(s) are outside the server's one simulated river region (" + region + ") -- rivers and river ice near them are not simulated on the server; testers: stay on one coast (TESTER-CARD)";
        }
    }

    internal static class HydroNet
    {
        internal const ushort Channel = 0x4848;
        internal const byte Clock = 1, Break = 2, History = 3, Hello = 10, Version = 11, Request = 12, Reply = 13, Exec = 14, Token = 15;
        static object _session; static bool _helloSent; static double _nextClock, _nextWatch;
        internal static long ClocksIn, BreaksIn, BreaksOut, Hellos, HistoryIn, Requests, Refused, Execs, TokensIn, Rejected;
        internal static string Last = "nothing yet", VersionNote = "no answer yet";
        internal static readonly IceHistory Breaks = new IceHistory();                       // the server's
        internal static readonly List<IceHistory.Entry> Waiting = new List<IceHistory.Entry>();   // a player's, not yet laid
        static readonly RegionWatch _watch = new RegionWatch();
        static readonly List<Vector3D> _pos = new List<Vector3D>();
        static NetHello _mine;
        static NetHello Mine() { if (_mine == null) _mine = NetHello.Mine("Tidewright", Plugin.Version); return _mine; }

        /// <summary>Game thread, every update.</summary>
        internal static void Tick()
        {
            var s = Sandbox.Game.World.MySession.Static; if (s == null || !s.Ready) return;
            if (!ReferenceEquals(s, _session))
            {
                _session = s; _helloSent = false; _nextClock = 0; _nextWatch = 0; _mine = null;
                Net.ClockOffset = 0; Net.ClockFromServer = false; Net.Listen(Channel, OnMessage);
                Breaks.Items.Clear(); Waiting.Clear(); VersionNote = "no answer yet";
                // Note: Net.ClearTokens() is called by WaterNet on session change; HydroNet shares the token store
            }
            if (Waiting.Count > 0) LayWaiting();
            if (!Net.Multiplayer) return;
            double now = s.ElapsedPlayTime.TotalSeconds;
            if (Net.Authority)
            {
                // Server: per-client unicast with token prefix (Viktor #531)
                if (now >= _nextClock) { _nextClock = now + 10; SendToAllClientsWithToken(ClockBytes()); }
                if (Net.Dedicated && now >= _nextWatch) { _nextWatch = now + 30; WatchRegion(now); }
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
            if (token == null) { Net.ToPlayer(Channel, payload, steamId); return; }
            var msg = new byte[Net.TokenLength + payload.Length];
            Buffer.BlockCopy(token, 0, msg, 0, Net.TokenLength);
            Buffer.BlockCopy(payload, 0, msg, Net.TokenLength, payload.Length);
            Net.ToPlayer(Channel, msg, steamId);
        }

        // ------------------------------------------------------------------ message encoding

        static void WatchRegion(double now)
        {
            Net.Positions(_pos); if (_pos.Count == 0) return;
            var R = HydroSession.Region;
            string msg = _watch.Check(_pos, p => { if (R == null) return false; double x, y, h; return R.ToGrid(p, out x, out y, out h) && x >= 0 && y >= 0 && x < R.N && y < R.N; }, now, R == null ? "no region yet" : R.Describe());
            if (msg != null) Log.Line("server: " + msg);
        }

        static byte[] ClockBytes() { var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write(Clock); w.Write(Net.WorldSeconds()); w.Flush(); return ms.ToArray(); }

        /// <summary>The server: the ice broke round at (world), radius m; the players open it too, and a later player on hello.</summary>
        internal static void SendBreak(Vector3D at, double radius)
        {
            if (!Net.Multiplayer || !Net.Authority) return;
            Breaks.Add(at, radius);
            BreaksOut++;
            SendToAllClientsWithToken(BreakBytes(at, radius));
        }
        internal static byte[] BreakBytes(Vector3D at, double radius)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write(Break); w.Write(at.X); w.Write(at.Y); w.Write(at.Z); w.Write(radius); w.Flush(); return ms.ToArray();
        }

        /// <summary>Read and validate Break with bounds checking (Viktor #531 Fix B).</summary>
        internal static bool ReadBreak(byte[] b, int offset, out Vector3D at, out double radius)
        {
            at = default(Vector3D); radius = 0;
            // Break: 3 doubles (at) + 1 double (radius) = 32 bytes
            if (b == null || offset < 0 || offset + 32 > b.Length) return false;
            double ax = BitConverter.ToDouble(b, offset);
            double ay = BitConverter.ToDouble(b, offset + 8);
            double az = BitConverter.ToDouble(b, offset + 16);
            double r = BitConverter.ToDouble(b, offset + 24);
            if (!Net.IsFiniteInRange(ax, -1e9, 1e9) || !Net.IsFiniteInRange(ay, -1e9, 1e9) || !Net.IsFiniteInRange(az, -1e9, 1e9)) return false;
            if (!Net.IsFiniteInRange(r, 0, 10000)) return false;
            at = new Vector3D(ax, ay, az);
            radius = r;
            return true;
        }

        /// <summary>Legacy ReadBreak without offset (kept for encoding, not untrusted input).</summary>
        internal static void ReadBreakLegacy(byte[] b, out Vector3D at, out double radius)
        {
            at = new Vector3D(BitConverter.ToDouble(b, 1), BitConverter.ToDouble(b, 9), BitConverter.ToDouble(b, 17)); radius = BitConverter.ToDouble(b, 25);
        }

        /// <summary>The server's ice at a remembered break now: m; NaN outside its region; +inf healed (no longer refreezing).</summary>
        static double SampleIce(Vector3D at)
        {
            var R = HydroSession.Region; var f = IceDriver.Field;
            if (R == null || f == null || !ReferenceEquals(IceDriver.For, R)) return double.NaN;
            double gx, gy, gh; if (!R.ToGrid(at, out gx, out gy, out gh)) return double.NaN;
            int i = (int)gx, j = (int)gy; if (i < 0 || j < 0 || i >= R.N || j >= R.N) return double.NaN;
            int c = R.Basin.Index(i, j);
            if (f.Late != null && !f.Late[c]) return double.PositiveInfinity;
            return f.H[c];
        }

        /// <summary>A player's plugin: lay the breaks that waited for this machine's ice (the region and its ice begin after the hello).</summary>
        static void LayWaiting()
        {
            var R = HydroSession.Region; var f = IceDriver.Field;
            if (R == null || f == null || !ReferenceEquals(IceDriver.For, R)) return;
            int laid = 0;
            foreach (var e in Waiting) if (IceSolid.ApplyBreak(e.At, e.Radius, e.H < 0 ? 0f : e.H)) laid++;
            Log.Line("net: " + laid + " of " + Waiting.Count + " remembered ice break(s) laid on this machine's ice (the rest are outside its region)");
            Waiting.Clear();
        }

        // ------------------------------------------------------------------ message handling

        static void OnMessage(byte[] b, ulong sender)
        {
            if (b == null || b.Length == 0) return;
            if (Net.Authority)
            {
                // Server: handle client messages (Hello, Request)
                if (b[0] == Hello)
                {
                    Hellos++;
                    var theirs = NetHello.Read(b); string bad = NetHello.Mismatch(Mine(), theirs);
                    Log.Line("net: player " + sender + " joined with " + (theirs != null ? theirs.Describe() : "an older Hopeless Hydro (no version in its hello)") + (bad != null ? " -- WARNING " + bad : " (matches the server)"));
                    // Generate and send session token (shared with WaterNet, only generate if WaterNet hasn't already)
                    var existingToken = Net.GetClientToken(sender);
                    if (existingToken == null)
                    {
                        var token = Net.GenerateClientToken(sender);
                        if (token != null)
                        {
                            var tokenMsg = new byte[1 + Net.TokenLength];
                            tokenMsg[0] = Token;
                            Buffer.BlockCopy(token, 0, tokenMsg, 1, Net.TokenLength);
                            Net.ToPlayer(Channel, tokenMsg, sender);  // Token sent without prefix (bootstrapping)
                        }
                    }
                    Net.ToPlayer(Channel, Mine().Bytes(Version), sender);
                    SendToClientWithToken(ClockBytes(), sender);
                    Breaks.Refresh(SampleIce);
                    SendToClientWithToken(Breaks.Bytes(History), sender);
                    Last = "a player said hello (" + sender + "): sent token, version, clock and " + Breaks.Items.Count + " remembered break(s)";
                }
                else if (b[0] == Request) ServerRequest(b, sender);
                return;
            }
            // Client: first check for bootstrap messages (Token, Version) that don't require token validation
            if (b[0] == Token && b.Length == 1 + Net.TokenLength)
            {
                TokensIn++;
                var token = new byte[Net.TokenLength];
                Buffer.BlockCopy(b, 1, token, 0, Net.TokenLength);
                Net.SetMyToken(token);
                Log.Line("net: received session token from server (hydro channel)");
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
                Rejected++;
                return;
            }
            if (!Net.VerifySessionToken(myToken, b, 0))
            {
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
                    if (!Net.IsFiniteInRange(server, 0, 1e12)) return;
                    var ses = Sandbox.Game.World.MySession.Static; if (ses == null) return;
                    Net.ClockOffset = server - ses.ElapsedPlayTime.TotalSeconds; Net.ClockFromServer = true; ClocksIn++;
                    break;
                }
                case Break:
                {
                    // Viktor #531 Fix B: strict bounds validation
                    Vector3D at; double r;
                    if (!ReadBreak(b, payloadStart, out at, out r))
                    {
                        Rejected++;
                        Log.Line("net: rejected malformed Break packet");
                        return;
                    }
                    BreaksIn++;
                    if (!IceSolid.ApplyBreak(at, r, 0f)) Waiting.Add(new IceHistory.Entry { At = at, Radius = r, H = 0 });
                    break;
                }
                case History:
                {
                    var l = IceHistory.Read(b, payloadStart); HistoryIn++;
                    foreach (var e in l) if (e.H >= 0) Waiting.Add(e);
                    Last = l.Count + " remembered ice break(s) from the server"; Log.Line("net: " + Last);
                    break;
                }
                case Reply:
                {
                    var t = NetRelay.ReadText(b, payloadStart);
                    if (t != null) Plugin.Say(Net.SanitizeReply(t));  // Viktor #531 Fix B: sanitize Reply
                    break;
                }
                case Exec:
                {
                    var q = NetRequest.Read(b, payloadStart); if (q == null) return;
                    // Viktor #531 Fix B: enforce strict allowlist of Exec verbs
                    if (!Net.IsAllowedClientExecVerb(q.Text))
                    {
                        Rejected++;
                        Log.Line("net: rejected disallowed Exec verb: " + q.Text);
                        return;
                    }
                    Execs++;
                    string reply = Plugin.RunFor(q);
                    Log.Line("net: the server ran '" + q.Text + "'; here: " + reply);
                    break;
                }
            }
        }

        /// <summary>A player's plugin: send a world-changing command to the server.</summary>
        internal static void SendRequest(NetRequest q) { Requests++; Net.ToServer(Channel, q.Bytes(Request)); }

        /// <summary>A listen host: its own world-changing command, for the players' plugins to run too.</summary>
        internal static void SendExec(NetRequest q)
        {
            // Server: send Exec to all clients with token prefix
            SendToAllClientsWithToken(q.Bytes(Exec));
        }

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
            string reply = Plugin.RunFor(q);
            Log.Line("net: ran '" + q.Text + "' for player " + sender + " (" + level + "): " + reply);
            Net.ToPlayer(Channel, NetRelay.TextBytes(Reply, "server: " + reply), sender);
            SendToAllClientsWithToken(q.Bytes(Exec));  // Viktor #531: use token-authenticated unicast
        }

        internal static string Describe()
        {
            return "hydro net: " + (Net.Authority ? BreaksOut + " breaks sent (" + Breaks.Items.Count + " remembered), " + Hellos + " hellos answered, " + Requests + " commands run, " + Refused + " refused"
                                                  : ClocksIn + " clocks, " + BreaksIn + " breaks, " + HistoryIn + " histories, " + Execs + " server commands, " + TokensIn + " tokens; " + VersionNote
                                                  + (Rejected > 0 ? "; " + Rejected + " rejected" : "")) + "; last: " + Last;
        }
    }
}
