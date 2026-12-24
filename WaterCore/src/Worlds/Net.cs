// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master). Namespace HopelessWorlds.
// 2026-10-29 THE SERVER AND THE PLAYERS (owner: "We need to get hydro and water plugins ready for a server test ... Torch is the server
// we will be using"). Who decides, where the players are, and the messages between the server and the players' plugins.
//   - HEADLESS: the plugin runs inside a dedicated server (Torch): no renderer, no audio, no local player, no camera. Set by the Torch
//     adapter before Init (TorchEntry), and also true whenever the game says it is dedicated.
//   - AUTHORITY: single player, or the server in multiplayer. Only the authority applies forces to grids, makes grids static, breaks ice
//     under loads and keeps the world's hole and grid files. A player's plugin in multiplayer draws, swims and lays the same voxel ice
//     (the same rules, the same answer), and takes the server's decisions from its messages.
//   - WHERE: the local player (a player's plugin), or EVERY player's character or ship (the server).
//   - MESSAGES: the game's secure message channel (IMyMultiplayer.RegisterSecureMessageHandler): the server to all players, and a
//     player to the server. Each plugin has its own channel numbers (Water 0x4857 "HW", Hydro 0x4848 "HH" -- unlikely to meet another
//     mod's), the first byte of each message says what it is.
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;

namespace HopelessWorlds
{
    internal static class Net
    {
        /// <summary>Set by the Torch adapter before the plugin's Init: a dedicated server, nothing to draw or play.</summary>
        internal static bool Headless;
        /// <summary>Set by the Torch adapter: the server instance's folder. Torch starts plugins BEFORE the game sets its file system
        /// (MyFileSystem.UserDataPath is still null then), so the plugins' logs and folders use this until the game's is set.</summary>
        internal static string HostFolder;
        internal static bool Dedicated { get { try { return Headless || Sandbox.Engine.Platform.Game.IsDedicated; } catch (Exception) { return Headless; } } }
        internal static bool Multiplayer { get { if (TestMultiplayer.HasValue) return TestMultiplayer.Value; var mp = MyAPIGateway.Multiplayer; return mp != null && mp.MultiplayerActive; } }
        internal static bool? TestMultiplayer;                          // tests only (IceSim SERVER_TEST T6)
        /// <summary>Single player or the server: the one that decides.</summary>
        internal static bool Authority { get { var mp = MyAPIGateway.Multiplayer; return mp == null || !mp.MultiplayerActive || mp.IsServer; } }
        /// <summary>A player's plugin in a multiplayer game (not the server).</summary>
        internal static bool Client { get { return Multiplayer && !Authority; } }

        // ------------------------------------------------------------------ session token authentication (Viktor #531 Finding #5)
        // A malicious client can call SendMessageToOthers on our channels; SE relays it so receivers see fromServer=true.
        // Fix: per-client 128-bit CSPRNG session token, sent unicast; clients validate token in constant-time before accepting.

        internal const int TokenLength = 16;
        static readonly Dictionary<ulong, byte[]> _clientTokens = new Dictionary<ulong, byte[]>();
        static byte[] _myToken;  // client's own token received from server
        static readonly object _tokenLock = new object();
        static RNGCryptoServiceProvider _rng;

        /// <summary>True when singleplayer, listen-server host, or MP client that received a valid server Hello/token reply.
        /// Reset to false on session unload. Gates client-only swim/buoyancy/gameplay and WaterModSuppressor MP logic.</summary>
        internal static volatile bool ServerConfirmed;

        /// <summary>Server: generate and store a 16-byte CSPRNG token for a client, return it for unicast.</summary>
        internal static byte[] GenerateClientToken(ulong steamId)
        {
            if (!Authority) return null;
            lock (_tokenLock)
            {
                if (_rng == null) _rng = new RNGCryptoServiceProvider();
                var token = new byte[TokenLength];
                _rng.GetBytes(token);
                _clientTokens[steamId] = token;
                return token;
            }
        }

        /// <summary>Server: get the stored token for a client (null if not registered).</summary>
        internal static byte[] GetClientToken(ulong steamId)
        {
            lock (_tokenLock)
            {
                byte[] token;
                return _clientTokens.TryGetValue(steamId, out token) ? token : null;
            }
        }

        /// <summary>Server: remove token when player leaves.</summary>
        internal static void RemoveClientToken(ulong steamId)
        {
            lock (_tokenLock) { _clientTokens.Remove(steamId); }
        }

        /// <summary>Client: store the token received from server.</summary>
        internal static void SetMyToken(byte[] token)
        {
            if (token == null || token.Length != TokenLength) return;
            lock (_tokenLock)
            {
                _myToken = new byte[TokenLength];
                Buffer.BlockCopy(token, 0, _myToken, 0, TokenLength);
                ServerConfirmed = true;
            }
        }

        /// <summary>Client: get our stored token (null if none).</summary>
        internal static byte[] GetMyToken()
        {
            lock (_tokenLock) { return _myToken; }
        }

        /// <summary>Constant-time comparison to prevent timing attacks. Returns true if equal.</summary>
        internal static bool VerifySessionToken(byte[] expected, byte[] actual, int actualOffset)
        {
            if (expected == null || actual == null) return false;
            if (actualOffset < 0 || actualOffset + TokenLength > actual.Length) return false;
            if (expected.Length != TokenLength) return false;
            int diff = 0;
            for (int i = 0; i < TokenLength; i++)
                diff |= expected[i] ^ actual[actualOffset + i];
            return diff == 0;
        }

        /// <summary>Clear all tokens on session unload.</summary>
        internal static void ClearTokens()
        {
            lock (_tokenLock)
            {
                _clientTokens.Clear();
                _myToken = null;
            }
            ServerConfirmed = Authority;  // SP/host stays confirmed; MP client resets to false
        }

        /// <summary>Get all connected client steam IDs with tokens (for per-client unicast).</summary>
        internal static List<ulong> GetTokenizedClients()
        {
            lock (_tokenLock) { return new List<ulong>(_clientTokens.Keys); }
        }

        // ------------------------------------------------------------------ bounds validation helpers (Viktor #531)

        /// <summary>Validate Break packet header: size axes 1-64, total cells ≤65536, expected bits length matches.</summary>
        internal static bool ValidateBreakHeader(int sizeX, int sizeY, int sizeZ, int bitsLen, int payloadLen, int bitsOffset)
        {
            if (sizeX <= 0 || sizeY <= 0 || sizeZ <= 0) return false;
            if (sizeX > 64 || sizeY > 64 || sizeZ > 64) return false;
            long totalCells = (long)sizeX * sizeY * sizeZ;
            if (totalCells > 65536) return false;
            int expectedBitsLen = (int)((totalCells + 7) / 8);
            if (bitsLen != expectedBitsLen) return false;
            if (bitsOffset < 0 || bitsLen < 0) return false;
            if (bitsOffset + bitsLen > payloadLen) return false;
            return true;
        }

        static readonly HashSet<string> _allowedExecVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fill", "clear", "flow", "dam", "undam", "drain", "flood", "level", "remove", "add", "source", "sink"
        };

        /// <summary>Check if an Exec verb is in the allowed server->client sync allowlist.</summary>
        internal static bool IsAllowedClientExecVerb(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return false;
            var parts = cmd.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            string verb = parts[0];
            // Explicit blocklist of dangerous verbs
            if (verb.Equals("map", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("dump", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("save", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("export", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("import", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("load", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("exec", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("run", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("script", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("debug", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("diag", StringComparison.OrdinalIgnoreCase)) return false;
            if (verb.Equals("diagnostic", StringComparison.OrdinalIgnoreCase)) return false;
            return _allowedExecVerbs.Contains(verb);
        }

        /// <summary>Validate a double value: finite and within sane range.</summary>
        internal static bool IsFiniteInRange(double v, double min, double max)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v) && v >= min && v <= max;
        }

        /// <summary>Clamp and sanitize Reply text: max 512 chars, strip control chars.</summary>
        internal static string SanitizeReply(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.Length > 512) text = text.Substring(0, 512);
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= 32 || c == '\n' || c == '\r' || c == '\t')
                    sb.Append(c);
            }
            return sb.ToString();
        }

        static readonly List<IMyPlayer> _players = new List<IMyPlayer>();
        /// <summary>The positions the plugin works round: the local player (or the camera), or on a dedicated server every player's
        /// character or the ship he sits in.</summary>
        internal static void Positions(List<Vector3D> into)
        {
            into.Clear();
            var ses = MyAPIGateway.Session; if (ses == null) return;
            if (!Dedicated)
            {
                IMyEntity e = ses.Player != null && ses.Player.Character != null ? (IMyEntity)ses.Player.Character : ses.ControlledObject != null ? ses.ControlledObject.Entity : null;
                if (e != null) into.Add(e.GetPosition()); else if (ses.Camera != null) into.Add(ses.Camera.Position);
                return;
            }
            _players.Clear();
            try { MyAPIGateway.Players.GetPlayers(_players); } catch (Exception) { return; }
            foreach (var p in _players)
            {
                if (p == null || p.IsBot) continue;
                IMyEntity e = p.Controller != null && p.Controller.ControlledEntity != null ? p.Controller.ControlledEntity.Entity : (IMyEntity)p.Character;
                if (e == null) continue;
                into.Add(e.GetPosition());
            }
        }

        // ------------------------------------------------------------------ messages

        static readonly Dictionary<ushort, Action<byte[], ulong>> _handlers = new Dictionary<ushort, Action<byte[], ulong>>();
        static readonly Dictionary<ushort, Action<ushort, byte[], ulong, bool>> _registered = new Dictionary<ushort, Action<ushort, byte[], ulong, bool>>();
        internal static long Sent, Received, SendFailed;

        /// <summary>Listen on a channel (game thread, once a session; again after a new session: the game forgets handlers).</summary>
        internal static void Listen(ushort channel, Action<byte[], ulong> handler)
        {
            _handlers[channel] = handler;
            var mp = MyAPIGateway.Multiplayer; if (mp == null) return;
            Action<ushort, byte[], ulong, bool> old;
            if (_registered.TryGetValue(channel, out old)) { try { mp.UnregisterSecureMessageHandler(channel, old); } catch (Exception) { } }
            Action<ushort, byte[], ulong, bool> h = (id, data, sender, fromServer) =>
            {
                Received++;
                Action<byte[], ulong> f;
                if (_handlers.TryGetValue(id, out f)) { try { f(data, sender); } catch (Exception ex) { WLog.Line("net: a message on channel " + id + " threw -- " + ex); } }
            };
            mp.RegisterSecureMessageHandler(channel, h); _registered[channel] = h;
        }

        internal static void Forget()
        {
            var mp = MyAPIGateway.Multiplayer;
            if (mp != null) foreach (var kv in _registered) { try { mp.UnregisterSecureMessageHandler(kv.Key, kv.Value); } catch (Exception) { } }
            _registered.Clear();
        }

        /// <summary>The server to every player.</summary>
        internal static void ToPlayers(ushort channel, byte[] data)
        {
            var mp = MyAPIGateway.Multiplayer; if (mp == null || !mp.MultiplayerActive || !mp.IsServer) return;
            try { if (mp.SendMessageToOthers(channel, data, true)) Sent++; else SendFailed++; } catch (Exception ex) { SendFailed++; WLog.Line("net: could not send on " + channel + " -- " + ex.Message); }
        }
        /// <summary>The server to one player.</summary>
        internal static void ToPlayer(ushort channel, byte[] data, ulong steamId)
        {
            var mp = MyAPIGateway.Multiplayer; if (mp == null || !mp.MultiplayerActive || !mp.IsServer) return;
            try { if (mp.SendMessageTo(channel, data, steamId, true)) Sent++; else SendFailed++; } catch (Exception ex) { SendFailed++; WLog.Line("net: could not send on " + channel + " -- " + ex.Message); }
        }
        /// <summary>A player to the server.</summary>
        internal static void ToServer(ushort channel, byte[] data)
        {
            var mp = MyAPIGateway.Multiplayer; if (mp == null || !mp.MultiplayerActive || mp.IsServer) return;
            try { if (mp.SendMessageToServer(channel, data, true)) Sent++; else SendFailed++; } catch (Exception ex) { SendFailed++; WLog.Line("net: could not send on " + channel + " -- " + ex.Message); }
        }

        internal static string Describe()
        {
            return "net: " + (Dedicated ? "dedicated server" : Multiplayer ? (Authority ? "multiplayer host" : "multiplayer player") : "single player") + "; sent " + Sent + (SendFailed > 0 ? " (" + SendFailed + " failed)" : "") + ", received " + Received;
        }

        // ------------------------------------------------------------------ the server clock (the seasons)

        /// <summary>The server's world clock, sent to the players every 10 s and on joining: a player's own clock starts from the world it
        /// downloaded, so the two drift; the seasons and the holes use the server's (IceSeason.Today, IceHoles).</summary>
        internal static double ClockOffset;                              // server elapsed - local elapsed (players only)
        internal static bool ClockFromServer;
        internal static double WorldSeconds()
        {
            var ses = MyAPIGateway.Session; if (ses == null) return 0;
            return ses.ElapsedPlayTime.TotalSeconds + (Client ? ClockOffset : 0);
        }

        // ------------------------------------------------------------------ the Torch adapter's way in

        /// <summary>Torch loads a plugin from a byte array and does not give its session components to the game (its plugin manager
        /// registers its own aux assemblies only): add ours to the game's user plugin assemblies, so MySession finds MovingSurface /
        /// HydroSession when the world loads (MySession.RegisterComponentsFromAssemblies reads MyPlugins.UserAssemblies). Torch never
        /// calls MyPlugins.Load, so the game does not make a second Plugin from it; MyPlugins.Unload (the game stopped) sets the list to
        /// null, so the adapter calls this again in its Update.</summary>
        internal static bool RegisterSessionComponents(System.Reflection.Assembly asm)
        {
            try
            {
                var f = typeof(VRage.Plugins.MyPlugins).GetField("m_userPluginAssemblies", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (f == null) { WLog.Line("torch: MyPlugins.m_userPluginAssemblies not found -- the session components will not run"); return false; }
                var list = f.GetValue(null) as List<System.Reflection.Assembly>;
                if (list == null) { list = new List<System.Reflection.Assembly>(); f.SetValue(null, list); }
                if (list.Contains(asm)) return true;                    // already there (the adapter checks again now and then)
                list.Add(asm);
                WLog.Line("torch: " + asm.GetName().Name + " added to the game's user assemblies (" + list.Count + "): its session components run with the world");
                return true;
            }
            catch (Exception ex) { WLog.Line("torch: could not register the session components -- " + ex); return false; }
        }
    }
}
