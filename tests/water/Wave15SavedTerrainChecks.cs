using System;
using System.IO;
using System.Linq;
using System.Threading;
using HopelessWater;
using HopelessWorlds;
using Revale.Tidewright;
using VRageMath;

static partial class Wave15Check
{
    static void RunV0216SavedTerrainChecks()
    {
        Console.WriteLine("--- v0.2.16 saved voxels and manifest worker ---");
        const double r = 60000;
        var grid = new TangentGrid(Vector3D.UnitY, r, 8, 9);
        var centre = new Vector3D(65536);
        var size = new Vector3I(131072);
        Func<Vector3D, bool> core = d =>
        {
            var uv = grid.UV(d);
            return uv.X >= 2 && uv.X < 7 && uv.Y >= 2 && uv.Y < 7;
        };
        Func<Vector3D, double> procedural = d =>
        {
            var uv = grid.UV(d);
            if (!core(d)) return r + 35;
            return uv.X >= 4 && uv.X < 5 && uv.Y >= 4 && uv.Y < 5 ? r - 26 : r + 3;
        };
        Func<Vector3D, bool> near = _ => true;
        Func<bool> current = () => true;
        int reads = 0, queries = 0;
        var untouched = new SavedVoxelTerrain(centre, size, r - 80,
            (ref BoundingBoxI box) => { queries++; return false; }, _ => { reads++; return 255; }, current);
        var baseline = SheetLakes.BuildManifestTerrain(grid, procedural, r + 12, near, core, true, null, current);
        var clean = SheetLakes.BuildManifestTerrain(grid, procedural, r + 12, near, core, true, untouched, current);
        Check(reads == 0 && queries == 1 && clean.Ground.SequenceEqual(baseline.Ground)
            && clean.FineWet.SetEquals(baseline.FineWet) && clean.Wet.SequenceEqual(baseline.Wet),
            "v0.2.16 one negative range query, zero voxel reads, procedural tile unchanged");

        // This LOD-0 strip cuts a channel from the basin to the tile edge, ~43 m below the old rim.
        var saved = new BoundingBoxI(
            Vector3I.Round(centre + new Vector3D(-96, r - 84, -5)),
            Vector3I.Round(centre + new Vector3D(96, r + 40, 5)));
        SavedVoxelTerrain.RangeModified modified = (ref BoundingBoxI box) =>
            box.Min.X <= saved.Max.X && box.Max.X >= saved.Min.X
            && box.Min.Y <= saved.Max.Y && box.Max.Y >= saved.Min.Y
            && box.Min.Z <= saved.Max.Z && box.Max.Z >= saved.Min.Z;
        Func<double, Func<bool>, SheetLake> build = (rim, running) =>
        {
            var terrain = new SavedVoxelTerrain(centre, size, r - 80, modified, p =>
            {
                var relative = (Vector3D)p - centre;
                var d = Vector3D.Normalize(relative);
                var uv = grid.UV(d);
                double h = uv.X >= 4 && uv.X < 5 && uv.Y < 4 ? r + rim : procedural(d);
                return relative.Length() <= h ? (byte)255 : (byte)0;
            }, running);
            var lake = SheetLakes.BuildManifestTerrain(grid, procedural, r + 12, near, core, true, terrain, running);
            if (lake.WetCells > 0) lake.PrepareGpuAndShore();
            return lake;
        };
        var lowered = build(-8, current);
        int rimCell = 4 + 9;
        bool loweredOk = baseline.Ground[rimCell] == 35 && lowered.Ground[rimCell] < -7
            && Math.Abs(lowered.Spill + 8) < 1 && Math.Abs(lowered.Level + 8) < 1
            && lowered.WetCells > 0 && lowered.WetCells < baseline.WetCells && !WaterBody.Covered(lowered, 4.5, 1.5);
        if (!loweredOk)
            Console.WriteLine($"  diag: baseG={baseline.Ground[rimCell]} lowG={lowered.Ground[rimCell]} spill={lowered.Spill} level={lowered.Level} lowWet={lowered.WetCells} baseWet={baseline.WetCells} cov={WaterBody.Covered(lowered, 4.5, 1.5)} note={lowered.Note}");
        Check(loweredOk,
            "v0.2.16 saved cut lowers ground and spill; water recedes off the breached hillside");
        var drained = build(-48, current);
        Check(drained.WetCells == 0 && !drained.Wet.Any(w => w) && drained.FineWet.Count == 0,
            "v0.2.16 cut below the old floor drains coarse and fine coverage");
        bool rimDry = !lowered.Cross[rimCell] && !WaterBody.Covered(lowered, 4.5, 1.5)
            && !WaterBody.Covered(drained, 4.5, 1.5);
        for (int fy = 0; fy < lowered.Sub; fy++) for (int fx = 0; fx < lowered.Sub; fx++)
        {
            long key = (long)(4 * lowered.Sub + fx) + (long)grid.N * lowered.Sub * (lowered.Sub + fy);
            rimDry &= !lowered.FineWet.Contains(key) && !lowered.FineTuck.Contains(key);
        }
        Check(rimDry, "v0.2.22 lowered and drained spillways refuse fine wet/tuck/cross coverage");

        Func<Vector3D, double> seaBed = d => grid.UV(d).Y >= 4 ? r - 30 : r + 35;
        Func<Vector3D, bool> seaCore = d => grid.UV(d).Y >= 4;
        var seaTerrain = new SavedVoxelTerrain(centre, size, r - 80, modified, p =>
        {
            var rel = (Vector3D)p - centre;
            var d = Vector3D.Normalize(rel);
            var uv = grid.UV(d);
            double h = uv.X >= 4 && uv.X < 5 ? (uv.Y < 4 ? r - 48 : uv.Y >= 7 ? r + 29 : seaBed(d)) : seaBed(d);
            return rel.Length() <= h ? (byte)255 : (byte)0;
        }, current);
        var sea = SheetLakes.BuildManifestTerrain(grid, seaBed, r, seaCore, seaCore, false, seaTerrain, current);
        Check(sea.Wet[4 + 9] && WaterBody.Covered(sea, 4.5, 1.5) && sea.Ground[4 + 9] < -47
            && !sea.Wet[4 + 7 * 9] && !WaterBody.Covered(sea, 4.5, 7.5) && sea.Ground[4 + 7 * 9] > 28,
            "v0.2.16 sea connects a saved cut outside the old mask and respects a raised dam");

        RunV0222LakeShoreChecks();
        RunV0217CliffChecks();

        var worker = new ManifestTileWorker<SheetLake>();
        int thread = 0;
        try
        {
            int caller = Thread.CurrentThread.ManagedThreadId;
            bool queued = worker.TryQueue(running => { thread = Thread.CurrentThread.ManagedThreadId; return build(-8, running); });
            SheetLake asyncLake = null;
            bool published = SpinWait.SpinUntil(() => (asyncLake = worker.Take()) != null, 3000);
            Check(queued && published && thread != caller
                && BitConverter.DoubleToInt64Bits(asyncLake.Level) == BitConverter.DoubleToInt64Bits(lowered.Level)
                && asyncLake.GpuGroundBytes.SequenceEqual(lowered.GpuGroundBytes)
                && asyncLake.GpuWetBytes.SequenceEqual(lowered.GpuWetBytes)
                && asyncLake.GpuFineAtlasBytes.SequenceEqual(lowered.GpuFineAtlasBytes)
                && asyncLake.FineWet.SetEquals(lowered.FineWet),
                "v0.2.16 off-thread build matches synchronous tile, GPU bytes and physics mask bit-for-bit");
            using (var entered = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                bool sawStale = false;
                queued = worker.TryQueue(running =>
                {
                    entered.Set();
                    if (release.Wait(3000)) sawStale = !running();
                    return lowered;
                });
                bool started = entered.Wait(3000);
                worker.Clear();
                release.Set();
                bool idle = SpinWait.SpinUntil(() => !worker.Busy, 3000);
                Check(queued && started && idle && sawStale && worker.Take() == null,
                    "v0.2.16 Clear invalidates in-flight work even if it returns a completed tile");
            }
        }
        finally { Check(worker.Stop(), "v0.2.16 Stop joins the worker"); }

        var dir = grid.Dir(4.5, 1.5);
        double sum = seaTerrain.Height(dir, r + 35);
        sum += seaTerrain.HeightAtLevel(dir, r + 35, r);
#if PACKAGE
        var hydro = new HopelessHydro.HydroSession.Sample { Hit = true, Depth = 2.25, Up = Vector3D.UnitY,
            Centre = centre, SurfaceRadius = r - 4, Ring = true };
        var sample = HydroLink.FromHydro(hydro);
        Check(sample.Hit && sample.Depth == hydro.Depth && sample.Up == hydro.Up && sample.Centre == hydro.Centre
            && sample.SurfaceRadius == hydro.SurfaceRadius && sample.Ring && sample.Lake == "Hydro" && sample.Wave == 0,
            "v0.2.16 typed Hydro sample preserves the legacy bridge payload");
#endif
        for (int i = 0; i < 32; i++) WaterBody.Refresh();
        bool perThread = FrameProbe.Alloc() >= 0;
        if (!perThread) AppDomain.MonitoringIsEnabled = true;
        long before = perThread ? FrameProbe.Alloc() : AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        for (int i = 0; i < 2048; i++)
        {
            sum += seaTerrain.Height(dir, r + 35);
            sum += seaTerrain.HeightAtLevel(dir, r + 35, r);
#if PACKAGE
            sum += HydroLink.FromHydro(hydro).Depth;
#endif
            WaterBody.Refresh();
        }
        long after = perThread ? FrameProbe.Alloc() : AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        Check(sum > 0 && after == before, "v0.2.16/17 warm basin and sea overlays, Hydro conversion and unchanged refresh allocate "
            + (after - before) + " B in 2048 calls each");
        RunRc7ShoreArrivalAndJetpackChecks();
        RunPluginHub531Checks();
    }

    static void RunPluginHub531Checks()
    {
        Console.WriteLine("--- PluginHub #531 re-review: handshake, exec verbs, confirmed servers, storage recovery ---");
        const byte helloKind = 10, tokenKind = 15;
        const ulong player = 76561198000000001UL;
        Net.ResetAuth();
        try
        {
            byte[] nonce = Net.ClientNonce();
            var hello = new NetHello { Plugin = "Tidewright", Version = "1", Build = "b", Mats = 3, MatHash = "abc" };
            var read = NetHello.Read(hello.Bytes(helloKind, nonce));
            Check(read != null && read.MatHash == "abc" && read.Nonce != null && read.Nonce.SequenceEqual(nonce)
                && NetHello.Read(hello.Bytes(helloKind)).Nonce == null, "#531 hello carries the client nonce; a hello without one reads as none");

            byte[] token = Net.IssueClientToken(player, read.Nonce);
            Check(token != null && token.Length == Net.TokenLength && !token.SequenceEqual(nonce)
                && Net.IssueClientToken(player, null) == null && Net.IssueClientToken(player, new byte[5]) == null,
                "#531 server issues a token only for a 16-byte nonce");

            var wrong = (byte[])nonce.Clone(); wrong[15] ^= 1;
            var bare = new byte[1 + Net.TokenLength]; bare[0] = tokenKind;
            Check(!Net.AcceptToken(Net.TokenMessage(tokenKind, wrong, token)) && !Net.AcceptToken(bare) && !Net.AcceptToken(null)
                && Net.GetMyToken() == null && !Net.ServerConfirmed, "#531 spoofed or nonce-less TOKEN is rejected and confirms nothing");
            Check(Net.AcceptToken(Net.TokenMessage(tokenKind, nonce, token)) && Net.ServerConfirmed && Net.GetMyToken().SequenceEqual(token),
                "#531 TOKEN echoing the client nonce is accepted");
            Check(!Net.AcceptToken(Net.TokenMessage(tokenKind, wrong, new byte[Net.TokenLength])) && Net.GetMyToken().SequenceEqual(token),
                "#531 a later spoofed TOKEN does not replace the session token");

            Check(Net.IssueClientToken(player, (byte[])nonce.Clone()).SequenceEqual(token) && !Net.IssueClientToken(player, wrong).SequenceEqual(token),
                "#531 both channels share one token; a rejoin gets a new one");
            Net.RemoveClientToken(player);
            Check(Net.GetClientToken(player) == null && Net.GetTokenizedClients().Count == 0, "#531 a departed player's token is dropped");
            Net.ResetAuth();
            Check(!Net.ServerConfirmed && !Net.ClientNonce().SequenceEqual(nonce) && !Net.AcceptToken(Net.TokenMessage(tokenKind, nonce, token)),
                "#531 a new session has a new nonce and refuses the old one's token");
        }
        finally { Net.ResetAuth(); }

        bool allowed = true, refused = true;
        foreach (string c in new[] { "/hydro fill", "/hydro pour 5", "/hydro sea 10", "/HYDRO Spring 2", "/hydro stop", "/hydro fillall", "/hydro fill-all", "/hydro region here", "/hydro auto off" })
            allowed &= HopelessHydro.HydroNet.ExecAllowed(c);
        foreach (string c in new[] { "/hydro dump", "/hydro exec", "/hydro map", "/hydro", "/hydro region", "/hydro auto", "fill", "/hydrofill", "/water fill", "", null })
            refused &= !HopelessHydro.HydroNet.ExecAllowed(c);
        Check(allowed, "#531 EXEC accepts every world-changing /hydro command");
        Check(refused, "#531 EXEC refuses read-only, unknown and foreign commands");

        string tmp = Path.Combine(Path.GetTempPath(), "Tidewright-531-" + Guid.NewGuid().ToString("N"));
        string savedOverride = TidewrightConfig.ConfigPathOverride;
        try
        {
            TidewrightConfig.ConfigPathOverride = Path.Combine(tmp, "config.xml");
            TidewrightConfig.ResetDefaults();
            const ulong mod = WaterModSuppressor.WaterModPublishedId, server = 90071992547409920UL;
            Check(WaterModSuppressor.ShouldSuppressMod(true, false, mod, null, true, 0)
                && !WaterModSuppressor.ShouldSuppressMod(true, false, mod, null, false, server)
                && !WaterModSuppressor.ShouldSuppressMod(true, false, mod, null, false, 0), "#531 Water Mod scripts: skipped in SP/host, kept on an unconfirmed server");

            WaterModSuppressor.NoteLoad(false, server);
            string first = WaterModSuppressor.OnServerConfirmed(server);
            TidewrightConfig.Load();
            Check(first != null && first.Contains("reconnect once") && TidewrightConfig.IsConfirmedServer(server)
                && WaterModSuppressor.ShouldSuppressMod(true, false, mod, null, false, server)
                && !WaterModSuppressor.ShouldSuppressMod(true, false, mod, null, false, server + 1)
                && !WaterModSuppressor.ShouldSuppressMod(false, false, mod, null, false, server),
                "#531 first join remembers the server on disk, asks for one reconnect and suppresses only there");

            WaterModSuppressor.NoteLoad(true, server);
            Check(WaterModSuppressor.OnServerConfirmed(server) == null && WaterModSuppressor.OnServerUnconfirmed(server + 1) == null
                && WaterModSuppressor.OnServerUnconfirmed(server) != null, "#531 only a server whose scripts were skipped is healed");
            TidewrightConfig.Load();
            Check(!TidewrightConfig.IsConfirmedServer(server) && !WaterModSuppressor.ShouldSuppressMod(true, false, mod, null, false, server),
                "#531 a server that stops confirming is forgotten on disk and keeps Water Mod");

            for (ulong id = 1; id <= 33; id++) TidewrightConfig.RememberConfirmedServer(id);
            TidewrightConfig.RememberConfirmedServer(2);
            TidewrightConfig.RememberConfirmedServer(34);
            TidewrightConfig.RememberConfirmedServer(0);
            TidewrightConfig.Load();
            int kept = 0; for (ulong id = 0; id <= 40; id++) if (TidewrightConfig.IsConfirmedServer(id)) kept++;
            Check(kept == TidewrightConfig.MaxConfirmedServers && !TidewrightConfig.IsConfirmedServer(1) && TidewrightConfig.IsConfirmedServer(2)
                && !TidewrightConfig.IsConfirmedServer(3) && TidewrightConfig.IsConfirmedServer(34), "#531 confirmed servers are capped at 32, least recently joined dropped");

            string world = Path.Combine(tmp, "world"), name = HopelessHydro.PersistPath.FileName;
            Check(HopelessHydro.PersistPath.ToRead(world, world, tmp) == null && HopelessHydro.PersistPath.InWorld(world) != null && !Directory.Exists(world),
                "#531 looking for saved water creates no folders");
            string older = Path.Combine(world, "Storage", "Hopeless Water_abc", name), newer = Path.Combine(world, "Storage", "Tidewright-x1y2", name);
            foreach (string f in new[] { older, newer }) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); }
            File.SetLastWriteTimeUtc(older, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(newer, new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));
            Check(HopelessHydro.PersistPath.ToRead(world, null, tmp) == newer && StorageRecovery.FindNewest(name, null, world) == newer
                && StorageRecovery.FindNewest("absent.txt", world) == null, "#531 recovery takes the newest file from any earlier assembly's storage folder");

            bool prevManifest = SheetLakes.ManifestOn;
            try
            {
                string rOff = HopelessWater.Plugin.ManifestCommand(new[] { "manifest", "off" });
                bool offOk = !SheetLakes.ManifestOn && rOff.Contains("OFF");
                string rStatus = HopelessWater.Plugin.ManifestCommand(new[] { "manifest" });
                string rBad = HopelessWater.Plugin.ManifestCommand(new[] { "manifest", "bogus" });
                bool badOk = !SheetLakes.ManifestOn && rStatus.Contains("OFF") && rBad.Contains("use /water manifest");
                string rOn = HopelessWater.Plugin.ManifestCommand(new[] { "manifest", "on" });
                bool onOk = SheetLakes.ManifestOn && rOn.Contains("ON");
                Check(offOk && badOk && onOk, "#531 /water manifest [on|off|status] toggles SheetLakes.ManifestOn and rejects invalid args");
            }
            finally { SheetLakes.ManifestOn = prevManifest; }

            // Viktor #531 Low #4: failed Hydro restore must preserve existing saved file on next SaveData when Region is null
            Check(HopelessHydro.PersistPath.ShouldPreserveFailedRestore(true, 0)
                && !HopelessHydro.PersistPath.ShouldPreserveFailedRestore(false, 0)
                && !HopelessHydro.PersistPath.ShouldPreserveFailedRestore(true, 12345),
                "#531 failed Hydro restore preserves existing saved file when no replacement region exists");
        }
        finally
        {
            WaterModSuppressor.SessionEnding();
            TidewrightConfig.ConfigPathOverride = savedOverride;
            TidewrightConfig.ResetDefaults();
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (IOException) { }
        }
    }

    static float UnHalf(ushort h)
    {
        int e = (h >> 10) & 31, m = h & 1023;
        double v = e == 0 ? m * Math.Pow(2, -24) : (1024 + m) * Math.Pow(2, e - 25);
        return (float)((h & 0x8000) != 0 ? -v : v);
    }

    static void RunRc7ShoreArrivalAndJetpackChecks()
    {
        // Shore arrival is measured from the waterline, not local bed depth.
        const int n = 40;
        const double cell = 32.0, shoreAt = 611.0;
        var grid = new TangentGrid(Vector3D.UnitY, 60000.0, cell, n);
        var lake = new SheetLake { Grid = grid, Ground = new float[n * n], Wet = new bool[n * n], Level = 0f };
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double ground = ((x + 0.5) * cell - shoreAt) * 0.02;
                lake.Ground[x + n * y] = (float)ground;
                lake.Wet[x + n * y] = ground < 0;
            }
        lake.PrepareGpuAndShore();
        float worst = 0f, directionError = 0f;
        for (int y = 8; y < n - 8; y++)
            for (int x = 6; x < 30; x++)
            {
                int offset = (x + n * y) * 8;
                float distance = UnHalf(BitConverter.ToUInt16(lake.GpuShoreBytes, offset + 6)) - ShoreWaveField.ArriveBias;
                worst = Math.Max(worst, distance <= 1f - ShoreWaveField.ArriveBias ? 0f : (float)Math.Abs(distance - (shoreAt - (x + 0.5) * cell)));
                directionError = Math.Max(directionError, Math.Abs(UnHalf(BitConverter.ToUInt16(lake.GpuShoreBytes, offset + 2)) - 1f));
            }
        Check(worst < 0.6f && directionError < 0.01f,
            "rc7 shore arrival follows waterline distance on a 2% beach (worst " + worst.ToString("0.00")
            + " m, direction error " + directionError.ToString("0.000") + ")");

        // Dampeners-on jetpack exits chest-deep water without adding planet gravity twice;
        // dampeners-off keeps buoyancy/drag, and the rule remains bounded at high gravity and on toggle.
        var gravity = new Vector3(0, -24.5f, 0);
        const float lift = 6f, dt = 1f / 60f;
        float depth = 1.6f, velocityY = 0f, timeOut = 99f;
        for (int step = 0; step < 600; step++)
        {
            var swim = SwimModel.Solve(new SwimIn { Gravity = gravity, Velocity = new Vector3(0, velocityY, 0),
                Up = Vector3.Up, FeetDepth = depth, EyeDepth = depth - 1.6f, Height = 1.8f,
                BodyMass = 100, Mass = 752.9f, ItemVolume = 0.4f, Jetpack = true, Density = 1000 });
            Vector3 accel = depth > 0 ? SwimModel.JetpackAccel(gravity, swim, true) : gravity;
            velocityY += (accel.Y + 24.5f + lift) * dt;
            depth -= velocityY * dt;
            if (depth <= 0) { timeOut = (step + 1) * dt; break; }
        }
        var deep = SwimModel.Solve(new SwimIn { Gravity = gravity, Velocity = new Vector3(5, 0, 0), Up = Vector3.Up,
            FeetDepth = 6f, EyeDepth = 4.4f, Height = 1.8f, BodyMass = 100, Mass = 752.9f, ItemVolume = 0.4f,
            Jetpack = true, Density = 1000 });
        Vector3 dampenersOn = SwimModel.JetpackAccel(gravity, deep, true);
        Vector3 dampenersOff = SwimModel.JetpackAccel(gravity, deep, false);
        var oneG = SwimModel.Solve(new SwimIn { Gravity = new Vector3(0, -9.81f, 0), Velocity = Vector3.Zero,
            Up = Vector3.Up, FeetDepth = 1.3f, EyeDepth = -0.3f, Height = 1.8f, BodyMass = 100, Mass = 100f,
            Jetpack = true, Density = 1000 });
        Vector3 toggleOn = SwimModel.JetpackAccel(new Vector3(0, -9.81f, 0), oneG, true);
        Vector3 toggleOff = SwimModel.JetpackAccel(new Vector3(0, -9.81f, 0), oneG, false);
        float airTime = (float)Math.Sqrt(2 * 1.6 / lift);
        Check(timeOut < 1.6f * airTime && dampenersOn.X < -0.5f && Math.Abs(dampenersOn.Y + 24.5f) < 0.5f
            && Math.Abs(dampenersOff.Y) < 5.0f && Math.Abs(toggleOn.Y + 9.81f) < 1e-3f
            && toggleOff.Y > toggleOn.Y + 3.0f,
            "rc7 jetpack exits water at high gravity in " + timeOut.ToString("0.00") + " s; dampeners-off buoyancy and toggle remain active");
    }

    static void RunV0217CliffChecks()
    {
        const double level = 72498;
        var centre = new Vector3D(131072);
        var size = new Vector3I(262144);
        var grid = new TangentGrid(Vector3D.UnitY, level, 32, 9);
        Func<bool> current = () => true;
        SavedVoxelTerrain.RangeModified shoreEdit = (ref BoundingBoxI box) =>
            box.Min.Y <= centre.Y + level + 25 && box.Max.Y >= centre.Y + level - 8;
        Func<Vector3D, double> procedural = d =>
        {
            double u = grid.UV(d).X;
            return level + (u < 3 ? -20 : u < 4 ? 2 + 2 * (u - 3) : 30);
        };
        var shore = new SavedVoxelTerrain(centre, size, level - 100, shoreEdit, p =>
        {
            var rel = (Vector3D)p - centre;
            var uv = grid.UV(rel);
            double h = rel.Length() - level;
            if (uv.X < 3) return h <= -20 ? (byte)255 : (byte)0;
            if (uv.X >= 5 || uv.Y < 4 || uv.Y >= 5 || (rel.X == 0 && rel.Z == 0))
                return h <= 30 ? (byte)255 : (byte)0;
            return h <= -5 || (h >= 22 && h <= 25) ? (byte)255 : (byte)0;
        }, current);
        Vector3D underCliff = grid.Dir(4.25, 4.5);
        double floor = shore.HeightAtLevel(underCliff, procedural(underCliff), level);
        Check(floor > level - 6 && floor < level - 3,
            "v0.2.17 sea-plane column finds the carved floor below a +25 m overhang");

        Func<Vector3D, bool> core = d => grid.UV(d).X < 3;
        for (int mode = 0; mode < 2; mode++)
        {
            var lake = SheetLakes.BuildManifestTerrain(grid, procedural, level,
                mode == 0 ? null : core, mode == 0 ? null : core, false, shore, current);
            lake.PrepareGpuAndShore();
            int cliff = 4 + 4 * grid.N;
            bool continuous = true;
            // Walk all 2 m samples and test the actual 4 m mask bit used at each point.
            for (int fx = 2 * lake.Sub; fx < 5 * lake.Sub; fx++)
            {
                double u = (fx + .5) / lake.Sub, v = 4.5;
                int x = (int)u, bit = 32 + (int)((u - x) * 8);
                ulong mask = BitConverter.ToUInt64(lake.GpuWetBytes, (x + 4 * grid.N) * 8);
                continuous &= WaterBody.Covered(lake, u, v) && (mask & (1UL << bit)) != 0;
            }
            Check(continuous && !lake.Wet[cliff] && lake.Ground[cliff] >= 29 && lake.Cross[cliff]
                && lake.FineBlock[cliff] != 0 && BitConverter.ToUInt64(lake.GpuWetBytes, cliff * 8) == ulong.MaxValue,
                "v0.2.17 " + (mode == 0 ? "custom" : "manifest")
                + " sea has no dry bits from open sea across the ribbon into the steep cliff cell");
        }

        var isolated = SheetLakes.BuildOceanTile(grid, d =>
        {
            var uv = grid.UV(d);
            if (uv.X < 2) return level - 20;
            bool pit = uv.X >= 3 && uv.X < 4 && uv.Y >= 4 && uv.Y < 5;
            bool centreOnly = Math.Abs(uv.X - 3.5) < .01 && Math.Abs(uv.Y - 4.5) < .01;
            return pit && !centreOnly ? level - 5 : level + 3;
        }, level, (x, y) => x == 3 && y == 4);
        isolated.PrepareGpuAndShore();
        Check(!WaterBody.Covered(isolated, 3.25, 4.5)
            && BitConverter.ToUInt64(isolated.GpuWetBytes, (3 + 4 * grid.N) * 8) == 0,
            "v0.2.17 an edited submerged halo without a wet neighbor stays dry on CPU and GPU");

        var cave = new SavedVoxelTerrain(centre, size, level - 100, shoreEdit, p =>
        {
            double h = p.Y - centre.Y - level;
            return h == 0 ? (byte)128 : h < -8 ? (byte)255 : (byte)0;
        }, current);
        Check(cave.HeightAtLevel(Vector3D.UnitY, level + 2, level + .75) >= level + .75,
            "v0.2.17 solid level voxel above a cave stays dry even at a fractional sea radius");

        int reads = 0;
        var platform = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => box.Min.Y <= centre.Y + level + 100 && box.Max.Y >= centre.Y + level + 100,
            p => { reads++; return p.Y == centre.Y + level + 100 ? (byte)255 : (byte)0; }, current);
        Check(platform.HeightAtLevel(Vector3D.UnitY, level - 20, level) == level - 20 && reads == 0,
            "v0.2.17 a floating voxel platform cannot mask untouched sea or trigger content reads");

        var steepBasin = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => box.Min.Y <= centre.Y + level && box.Max.Y >= centre.Y + level,
            p => p.Y <= centre.Y + level + 7 ? (byte)255 : (byte)0, current);
        Check(steepBasin.Height(Vector3D.UnitY, level) == level + 7.5,
            "v0.2.17 basin sampling brackets the real surface above the nominal cliff window");

        // Collapsed uniform-0 carved interior: IsRangeModified returns false for the empty center cell
        // (Keen deleted the MyMicroOctreeLeaf into parent MyOctreeNode data=0), while Intersect returns Disjoint.
        var collapsedSea = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => p.Y <= centre.Y + level - 6 ? (byte)255 : (byte)0, current,
            (ref BoundingBox box) => ContainmentType.Disjoint);
        double collapsedH = collapsedSea.HeightAtLevel(Vector3D.UnitY, level + 18, level);
        var collapsedGrid = new TangentGrid(Vector3D.UnitY, level, 32, 5);
        Check(collapsedH < level - 5 && collapsedSea.AffectsCell(collapsedGrid, 2, 2, d => level + 18, level, false),
            "v0.2.17 collapsed uniform-0 carved block detected via Intersect even when IsRangeModified is false");

        RunV0218CollapsedGapChecks();
    }

    static void RunV0218CollapsedGapChecks()
    {
        const double level = 72498;
        var centre = new Vector3D(131072);
        var size = new Vector3I(262144);
        var grid = new TangentGrid(Vector3D.UnitY, level, 32, 7);
        Func<bool> current = () => true;

        // 1. Zero 1.5 m deadband: procedural between level and level + 1.5 m inside a collapsed empty block
        // must still read voxels and return carved wet ground (no sawtooth strip along old shoreline).
        var shallowStrip = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => p.Y <= centre.Y + level - 3 ? (byte)255 : (byte)0, current,
            (ref BoundingBox box) => ContainmentType.Disjoint);
        double h05 = shallowStrip.HeightAtLevel(Vector3D.UnitY, level + 0.05, level);
        double h10 = shallowStrip.HeightAtLevel(Vector3D.UnitY, level + 1.0, level);
        Check(h05 < level - 2 && h10 < level - 2,
            "v0.2.18 collapsed empty block has zero deadband for procedural +0.05..+1.0 m above sea level");

        // 2. SE 1.211 MyOctreeStorage.Intersect treats box.Max as inclusive (IsInsideInclusiveEnd)
        // and spans 16^3 octree cubes. At x % 16 == 15 right beside a solid 16^3 cube AND only 2 m above
        // a solid carved floor, a 0-size box [p, p] must stay Disjoint and never clip the neighbor or floor.
        bool sawNonZeroBox = false;
        int octreeCalls = 0;
        int floorY = (int)Math.Round(centre.Y + level) - 2;
        int solidWallX = (int)Math.Round(centre.X) + 16; // adjacent 16^3 octree block starts at +16
        SavedVoxelTerrain.RangeContainment octreeIntersect = (ref BoundingBox box) =>
        {
            octreeCalls++;
            if (box.Min != box.Max) sawNonZeroBox = true;
            var min = new Vector3I(box.Min);
            var max = new Vector3I(Vector3.Ceiling(box.Max));
            // Inclusive intersection against either the adjacent 16^3 wall (X >= solidWallX) or shallow floor (Y <= floorY).
            bool hitsWall = max.X >= solidWallX;
            bool hitsFloor = min.Y <= floorY;
            if (!hitsWall && !hitsFloor) return ContainmentType.Disjoint;
            return ContainmentType.Intersects;
        };
        var edgeCarve = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => (p.X >= solidWallX || p.Y <= floorY) ? (byte)255 : (byte)0, current,
            octreeIntersect);
        // Aim at x = solidWallX - 1 (last voxel inside the 16^3 carved cube, x % 16 == 15!).
        Vector3D edgeDir = Vector3D.Normalize(new Vector3D(15.0, level, 0.0));
        double edgeH = edgeCarve.HeightAtLevel(edgeDir, level + 12, level);
        Check(octreeCalls > 0 && !sawNonZeroBox && edgeH < level - 1 && edgeH > level - 3,
            "v0.2.18 exact 0-size Intersect box stays inside 16^3 octree edge (x%16==15) above -2 m floor");

        // 3. SE 1.211 MyOctreeStorage.Intersect returns Intersects (NOT Contains) for collapsed uniform-255 solid fills.
        var filledBlock = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => (byte)255, current,
            (ref BoundingBox box) => ContainmentType.Intersects);
        double filledH = filledBlock.HeightAtLevel(Vector3D.UnitY, level - 10, level);
        double basinFillH = filledBlock.Height(Vector3D.UnitY, level);
        Check(filledH >= level && basinFillH > level + 3,
            "v0.2.18 collapsed uniform-255 solid fill (Intersect == Intersects) overrides sea and basin nominal+3");

        // 4. Partial-cell collapsed carve: only the left 8 m (u in [3.0, 3.25)) of 32 m cell (3, 3) is carved
        // in a collapsed uniform-0 block; cell center (3.5, 3.5) is untouched solid cliff (+20 m).
        Func<Vector3D, double> partialProc = d =>
        {
            double u = grid.UV(d).X;
            return u < 3.0 ? level - 15 : level + 20;
        };
        // A real modified border leaf far away in cell (0, 0), strictly disjoint from cell (3, 3)'s radial frustum.
        Vector3D leafCentre = centre + grid.Dir(0.5, 0.5) * level;
        var modifiedLeaf = new BoundingBoxI(
            Vector3I.Round(leafCentre - new Vector3D(4, 8, 4)),
            Vector3I.Round(leafCentre + new Vector3D(4, 8, 4)));
        var partialTerrain = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) =>
                box.Min.X <= modifiedLeaf.Max.X && box.Max.X >= modifiedLeaf.Min.X
                && box.Min.Y <= modifiedLeaf.Max.Y && box.Max.Y >= modifiedLeaf.Min.Y
                && box.Min.Z <= modifiedLeaf.Max.Z && box.Max.Z >= modifiedLeaf.Min.Z,
            p =>
            {
                var rel = (Vector3D)p - centre;
                var uv = grid.UV(rel);
                double h = rel.Length() - level;
                if (uv.X < 3.0) return h <= -15 ? (byte)255 : (byte)0;
                if (uv.X < 3.25 && uv.Y >= 3.0 && uv.Y < 4.0) return h <= -4 ? (byte)255 : (byte)0;
                return h <= 20 ? (byte)255 : (byte)0;
            },
            current,
            (ref BoundingBox box) =>
            {
                var rel = (Vector3D)box.Min - centre;
                var uv = grid.UV(rel);
                double h = rel.Length() - level;
                // Obey SE 1.211 MyOctreeStorage.Intersect: collapsed uniform-255 returns Intersects, uniform-0 returns Disjoint.
                if (uv.X < 3.0) return h <= -15 ? ContainmentType.Intersects : ContainmentType.Disjoint;
                if (uv.X < 3.25 && uv.Y >= 3.0 && uv.Y < 4.0) return h <= -4 ? ContainmentType.Intersects : ContainmentType.Disjoint;
                return h <= 20 ? ContainmentType.Intersects : ContainmentType.Disjoint;
            });
        Check(!partialTerrain.Affects(grid, 3, 3, 1, 1) && partialTerrain.AffectsCell(grid, 3, 3, partialProc, level, false),
            "v0.2.18 AffectsCell 3x3 probe detects partial-cell collapsed carve missing cell center");
        var partialLake = SheetLakes.BuildManifestTerrain(grid, partialProc, level, null, null, false, partialTerrain, current);
        partialLake.PrepareGpuAndShore();
        Check(WaterBody.Covered(partialLake, 3.125, 3.5) && !WaterBody.Covered(partialLake, 3.5, 3.5),
            "v0.2.18 partial-cell collapsed carve wets the carved edge without wetting the untouched cliff center");

        // 5. Corner collapsed edit with zero IsRangeModified hits on the entire tile (HasCollapsedRegion gate).
        var cornerTerrain = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p =>
            {
                var rel = (Vector3D)p - centre;
                var uv = grid.UV(rel);
                double h = rel.Length() - level;
                return (uv.X < 1.0 && uv.Y < 1.0) ? (h <= -5 ? (byte)255 : (byte)0) : (h <= 20 ? (byte)255 : (byte)0);
            },
            current,
            (ref BoundingBox box) =>
            {
                var rel = (Vector3D)box.Min - centre;
                var uv = grid.UV(rel);
                double h = rel.Length() - level;
                return (uv.X < 1.0 && uv.Y < 1.0)
                    ? (h <= -5 ? ContainmentType.Intersects : ContainmentType.Disjoint)
                    : (h <= 20 ? ContainmentType.Intersects : ContainmentType.Disjoint);
            });
        var cornerLake = SheetLakes.BuildManifestTerrain(grid, d => level + 20, level, null, null, false, cornerTerrain, current);
        Check(cornerLake.Wet[0] && !cornerLake.Wet[grid.N * grid.N / 2],
            "v0.2.18 tile/block HasCollapsedRegion gate catches a corner collapsed edit even when IsRangeModified is false");

        // 6. v0.2.19 regression: SE 1.211 MyPlanetShapeProvider.IntersectBoundingBoxInternal subtracts m_detailScale
        // (up to ~40-60 m) from query.Min.Z, returning Intersects on untouched shallow ocean (0..60 m deep).
        // HasCollapsedRegion must NEVER trip on untouched shallow ocean or +/-1 m shorelines (zero voxel reads),
        // and AffectsCell inside an edited block must verify shallow Intersects via Read so untouched ocean stays false.
        int untouchedReads = 0, shallowReads = 0;
        var shoreNoise = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => { untouchedReads++; return (byte)0; },
            current,
            (ref BoundingBox box) => ContainmentType.Disjoint);
        var fullGrid = new TangentGrid(Vector3D.UnitY, level, 32, 64);
        Check(!shoreNoise.HasCollapsedRegion(fullGrid, 0, 0, fullGrid.N, fullGrid.N, d => level + 1.0, level, false)
            && untouchedReads == 0,
            "v0.2.19 strictMargin prevents untouched +1 m shorelines from tripping block gates");

        var shallowProviderOcean = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => { shallowReads++; return (byte)0; },
            current,
            (ref BoundingBox box) => ContainmentType.Intersects);
        bool regionHit = shallowProviderOcean.HasCollapsedRegion(fullGrid, 0, 0, fullGrid.N, fullGrid.N, d => level - 25.0, level, false);
        int readsAfterRegion = shallowReads;
        bool cellHit = shallowProviderOcean.AffectsCell(fullGrid, 32, 32, d => level - 25.0, level, false);
        Check(!regionHit && readsAfterRegion == 0 && !cellHit && shallowReads <= 1,
            "v0.2.20 untouched 25 m shallow ocean (m_detailScale Intersects) has 0 block reads and at most 1 center verification read");
        int basinReads = 0;
        var shallowProviderBasin = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => { basinReads++; return (byte)0; },
            current,
            (ref BoundingBox box) => ContainmentType.Intersects);
        double untouchedBasinH = shallowProviderBasin.Height(Vector3D.UnitY, level - 25.0);
        Check(untouchedBasinH == level - 25.0 && basinReads <= 1,
            "v0.2.22 untouched basin under m_detailScale Intersects returns procedural in at most one voxel read");

        // 8. v0.2.20 full 500x500 (16 km) Paradise sea-tile timing & frustum isolation check:
        // Inland MES installations at +120 m altitude must NOT trip sea AffectsForMode (+/-80 m band),
        // untouched shallow ocean must NOT trigger downward voxel scans, and 500x500 must finish quickly.
        var bigGrid = new TangentGrid(Vector3D.UnitY, level, 32, 500);
        Vector3D mesPos = centre + bigGrid.Dir(100.5, 100.5) * (level + 150.0);
        var mesLeaf = new BoundingBoxI(Vector3I.Round(mesPos - new Vector3D(16)), Vector3I.Round(mesPos + new Vector3D(16)));
        Vector3D covePos = centre + bigGrid.Dir(250.5, 250.5) * level;
        var coveLeaf = new BoundingBoxI(Vector3I.Round(covePos - new Vector3D(24, 16, 24)), Vector3I.Round(covePos + new Vector3D(24, 16, 24)));
        int bigReads = 0;
        var bigTerrain = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) =>
                (box.Min.X <= mesLeaf.Max.X && box.Max.X >= mesLeaf.Min.X
                    && box.Min.Y <= mesLeaf.Max.Y && box.Max.Y >= mesLeaf.Min.Y
                    && box.Min.Z <= mesLeaf.Max.Z && box.Max.Z >= mesLeaf.Min.Z)
                || (box.Min.X <= coveLeaf.Max.X && box.Max.X >= coveLeaf.Min.X
                    && box.Min.Y <= coveLeaf.Max.Y && box.Max.Y >= coveLeaf.Min.Y
                    && box.Min.Z <= coveLeaf.Max.Z && box.Max.Z >= coveLeaf.Min.Z),
            p =>
            {
                bigReads++;
                var rel = (Vector3D)p - centre;
                var uv = bigGrid.UV(rel);
                double h = rel.Length() - level;
                if (uv.X < 250.0) return h <= -20 ? (byte)255 : (byte)0;
                if (uv.X < 251.0 && uv.Y >= 250.0 && uv.Y < 251.0) return h <= -5 ? (byte)255 : (byte)0;
                return h <= 20 ? (byte)255 : (byte)0;
            },
            current,
            (ref BoundingBox box) =>
            {
                var rel = (Vector3D)box.Min - centre;
                var uv = bigGrid.UV(rel);
                // Untouched shallow ocean returns Intersects (MyPlanetShapeProvider m_detailScale).
                if (uv.X < 250.0) return ContainmentType.Intersects;
                if (uv.X < 251.0 && uv.Y >= 250.0 && uv.Y < 251.0) return ContainmentType.Disjoint;
                return ContainmentType.Intersects;
            },
            level + 256.0);
        Check(!bigTerrain.AffectsForMode(bigGrid, 96, 96, 8, 8, level, false)
            && bigTerrain.AffectsForMode(bigGrid, 248, 248, 8, 8, level, false),
            "v0.2.20 sea AffectsForMode (+/-80 m band) ignores +150 m inland installations and hits sea-level cove");
        var swBig = System.Diagnostics.Stopwatch.StartNew();
        var bigLake = SheetLakes.BuildManifestTerrain(bigGrid, d => bigGrid.UV(d).X < 250.0 ? level - 20 : level + 20,
            level, null, null, false, bigTerrain, current);
        swBig.Stop();
        Check(swBig.ElapsedMilliseconds < 2500 && bigReads < 20000 && WaterBody.Covered(bigLake, 250.5, 250.5),
            "v0.2.20 full 500x500 (16 km) sea tile builds in " + swBig.ElapsedMilliseconds + " ms (" + bigReads + " voxel reads) with carved cove wet");

        var shallowFilledMountain = new SavedVoxelTerrain(centre, size, level - 100,
            (ref BoundingBoxI box) => false,
            p => (byte)255,
            current,
            (ref BoundingBox box) => ContainmentType.Intersects);
        Check(shallowFilledMountain.AffectsCell(fullGrid, 32, 32, d => level - 25.0, level, false),
            "v0.2.19 real collapsed uniform-255 fill in 25 m shallow water still detected by AffectsCell");

        // 7. v0.2.19 shader check: preview tile (256 m) coastW blend caps at tileE * 0.25 (64 m) instead of 500 m,
        // keeping the central 128 m at coastW == 0 so carved coves never fade to 10-16% opacity on preview tiles.
        string why;
        const string stub = "struct VsOut { float4 position : SV_Position; uint index : TEXCOORD0; };\n"
            + "StructuredBuffer<BillboardData> BillboardBuffer;\n"
            + "VsOut __vertex_shader(uint i) { BillboardBuffer[vertex.index]; BillboardBuffer[vertex.index]; BillboardBuffer[vertex.index]; }\n"
            + "void __pixel_shader(VsOut vertex) {}\n";
        string shaderSrc = GpuShader.Make(stub, out why);
        Check(shaderSrc != null && shaderSrc.Contains("float coastEdge = min(500.0, max(1.0, tileE * 0.25));")
            && shaderSrc.Contains("smoothstep(0.0, coastEdge,"),
            "v0.2.19 GpuShader caps coastW edge blend to min(500 m, max(1 m, tileE * 0.25)) for 256 m preview tiles");

        // v0.2.22 shader invariants: steep-cliff bed tuck, interior lake clipmap bridge, organic far-lake facets.
        Check(shaderSrc != null
            && shaderSrc.Contains("bool HW_FineGroundAtEx(")
            && shaderSrc.Contains("cliffMask = shoreOn ? smoothstep(0.8, 1.8, cliffSlope) : 0.0;")
            && shaderSrc.Contains("shoreEdgeG = (shoreOn && shoreMinC < 0.0) ? lerp(shoreG, min(shoreG, min(shoreMinC, -0.5)), cliffMask) : shoreG;")
            && shaderSrc.Contains("shoreRunup = lerp(shoreRunup, 0.35, cliffMask);"),
            "v0.2.21 GpuShader tucks steep cliff coverage into Z-depth-tested rock and damps cliff swash flicker");

        Check(shaderSrc != null
            && shaderSrc.Contains("float lakeCover = (bodyId >= 0.5 && eyeD > 250 && knownBed > 0.5)")
            && shaderSrc.Contains("smoothstep(2.0, 6.0, waterDepth)")
            && shaderSrc.Contains("float lakeCover = (vertex.hw_body.x >= 0.5 && eyeD > 250 && inTile && HW_FineBedIn > 2.0)")
            && shaderSrc.Contains("smoothstep(2.0, 6.0, HW_FineBedIn)")
            && shaderSrc.Contains("float cover = bodyId < 0.5 ?")
            && shaderSrc.Contains("float cover = vertex.hw_body.x < 0.5 ?"),
            "v0.2.22 lake tooth bridge is bounded, interior-only and zero at dry shores in VS/PS");
        Check(shaderSrc != null
            && shaderSrc.Contains("bool fineV = HW_FineGroundAtEx(q, coarseRel, gFine, gradFine, vMinC, vMaxC);")
            && shaderSrc.Contains("float gFineEff = vMinC < 0.0 ?")
            && shaderSrc.Contains("HW_FineBedIn = HW_TileBed(qC, coarseRel, shoreOn, shoreEdgeG);")
            && shaderSrc.IndexOf("shoreEdgeG = (shoreOn && shoreMinC", StringComparison.Ordinal)
                < shaderSrc.IndexOf("HW_FineBedIn = HW_TileBed(qC, coarseRel, shoreOn, shoreEdgeG);", StringComparison.Ordinal),
            "v0.2.22 vertex and pixel bed depths retain carved cliff wave detail before shore attenuation");

        string hlsliPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "shaders", "BillboardWater.hlsli");
        if (!System.IO.File.Exists(hlsliPath))
            hlsliPath = System.IO.Path.Combine(Environment.CurrentDirectory, "..", "..", "shaders", "BillboardWater.hlsli");
        if (!System.IO.File.Exists(hlsliPath))
            hlsliPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "WaterCore", "shaders", "BillboardWater.hlsli");
        if (!System.IO.File.Exists(hlsliPath))
            hlsliPath = System.IO.Path.Combine(Environment.CurrentDirectory, "..", "..", "WaterCore", "shaders", "BillboardWater.hlsli");
        string hlsli = System.IO.File.Exists(hlsliPath) ? System.IO.File.ReadAllText(hlsliPath) : "";
        Check(hlsli.Contains("if (HW_BodyIdIn > 0.5) farBlue = 0.0;")
            && hlsli.Contains("float farLakeVar = lerp(0.0012, 0.0055, band) * lakeFar;")
            && hlsli.Contains("float edgeSpan = lerp(0.20, 0.04, cliffF);")
            && hlsli.Contains("float zF = gapF * max(dot(V, up), cliffF * 0.65);"),
            "v0.2.21 BillboardWater.hlsli fixes distant inland-lake farBlue/roughness and grazing cliff HW_SoftEdge");
        int lakePatch = hlsli.IndexOf("float lakeFar = smoothstep(0.08, 0.48, footprint);", StringComparison.Ordinal);
        int lakePatchEnd = lakePatch >= 0 ? hlsli.IndexOf("float farLakeVar =", lakePatch, StringComparison.Ordinal) : -1;
        Check(lakePatch >= 0 && lakePatchEnd > lakePatch
            && hlsli.Substring(lakePatch, lakePatchEnd - lakePatch).Contains("float catX = HW_Noise(catP + float2(0.08, 0.0));")
            && hlsli.Substring(lakePatch, lakePatchEnd - lakePatch).Contains("float catY = HW_Noise(catP + float2(0.0, 0.08));")
            && !hlsli.Substring(lakePatch, lakePatchEnd - lakePatch).Contains("sin(")
            && hlsli.Contains("smoothstep(2.5, 9.0, footprint)"),
            "v0.2.22 inland-lake facets are finite-difference noise without periodic sine stripes");
        string wave4Path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "src", "Water", "GpuWave4.cs");
        if (!System.IO.File.Exists(wave4Path))
            wave4Path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "WaterCore", "src", "Water", "GpuWave4.cs");
        if (!System.IO.File.Exists(wave4Path))
            wave4Path = System.IO.Path.Combine(Environment.CurrentDirectory, "..", "..", "WaterCore", "src", "Water", "GpuWave4.cs");
        string wave4 = System.IO.File.Exists(wave4Path) ? System.IO.File.ReadAllText(wave4Path) : "";
        int bindSea = wave4.IndexOf("internal static void BindSea(", StringComparison.Ordinal);
        int bindBillboards = wave4.IndexOf("internal static void BindBillboards(", StringComparison.Ordinal);
        int packCoat = wave4.IndexOf("static void PackShoreCoat(", StringComparison.Ordinal);
        Check(bindSea >= 0 && bindBillboards > bindSea && packCoat > bindBillboards
            && wave4.Substring(bindSea, wave4.IndexOf("internal static void PublishOceanShore(", bindSea, StringComparison.Ordinal) - bindSea)
                .Contains("SharedResourceKeys.OpaqueDepthPyramid, prev, devicePtr")
            && wave4.Substring(bindBillboards, wave4.IndexOf("internal static void Unbind(", bindBillboards, StringComparison.Ordinal) - bindBillboards)
                .Contains("SharedResourceKeys.OpaqueDepthPyramid, prev, devicePtr")
            && wave4.Substring(packCoat, wave4.IndexOf("static void PackNight(", packCoat, StringComparison.Ordinal) - packCoat)
                .Contains("TryAcquireSharedResource(ShoreCoatStateKey, gen > 0L ? gen - 1L : 0L)")
            && wave4.Contains("long prev = gen > 0L ? gen - 1L : 0L;")
            && wave4.Contains("(IntPtr)devObj == devicePtr && srv != null && !srv.IsDisposed && srv.NativePointer != IntPtr.Zero"),
            "v0.2.22 sea/billboard Hi-Z and shore coat accept previous gen while validating device/live SRV");

        // 10. v0.2.21 lock-free 8-slot ring-buffered GpuFrame + GpuBody pool (0 new frames/bodies/arrays after warmup).
        GpuWater.ReleaseFramePool();
        int ringN = GpuWater.FramePoolSize;
        var slots = new GpuFrame[ringN];
        for (int s = 0; s < ringN; s++) slots[s] = GpuWater.AcquireFrameSlot();
        var wrapSlot = GpuWater.AcquireFrameSlot();
        bool allDistinct = ReferenceEquals(wrapSlot, slots[0]);
        for (int a = 0; a < ringN && allDistinct; a++)
            for (int b = a + 1; b < ringN && allDistinct; b++)
                if (ReferenceEquals(slots[a], slots[b])) allDistinct = false;
        Check(ringN >= 8 && allDistinct,
            "v0.2.21 GpuWater uses " + ringN + " distinct lock-free ring-pooled GpuFrame slots");

        // Warm up 16 bodies per slot and verify exact array/object reuse across 60 simulated frames.
        var savedA = new float[ringN][];
        for (int s = 0; s < ringN; s++)
        {
            slots[s].Reset();
            for (int j = 0; j < 16; j++)
            {
                var b = slots[s].AcquireBody();
                b.Id = j;
                b.Name = "lake " + j;
                if (j == 0) savedA[s] = b.A;
            }
        }
        bool allReused = true;
        for (int tick = 0; tick < 60; tick++)
        {
            var fr = GpuWater.AcquireFrameSlot();
            if (fr.Bodies.Count != 0) allReused = false;
            for (int j = 0; j < 16; j++)
            {
                var b = fr.AcquireBody();
                if (b.Name != null || b.Id != 0f || b.A == null) allReused = false;
                b.Id = j + 1;
            }
            if (fr.BodyPool.Count != 16) allReused = false;
        }
        bool arraysPreserved = true;
        for (int s = 0; s < ringN; s++)
            if (!ReferenceEquals(slots[s].BodyPool[0].A, savedA[s])) arraysPreserved = false;
        var priorSlot0 = slots[0];
        GpuWater.ReleaseFramePool();
        var freshSlot0 = GpuWater.AcquireFrameSlot();
        Check(allReused && arraysPreserved && !ReferenceEquals(freshSlot0, priorSlot0),
            "v0.2.21 GpuFrame/GpuBody pool reuses bodies & wave arrays with zero churn and race-free ReleaseFramePool swap");

        // 11. v0.2.21 deterministic per-lake weather stagger spreads 16 inland lakes across the interval.
        var distinctSlots = new System.Collections.Generic.HashSet<int>();
        bool allInBounds = true;
        for (int bodyId = 0; bodyId < 16; bodyId++)
        {
            double off = LakeWeatherPacing.StaggerOffset(bodyId, 10.0);
            if (off < 0.0 || off >= 10.0) allInBounds = false;
            distinctSlots.Add((int)Math.Round(off * 100.0));
        }
        Check(allInBounds && distinctSlots.Count >= 12,
            "v0.2.21 LakeWeatherPacing.StaggerOffset spreads 16 inland lakes across " + distinctSlots.Count + " distinct slots");
    }
    static void RunV0222LakeShoreChecks()
    {
        const double level = 60000;
        var grid = new TangentGrid(Vector3D.UnitY, level, 8, 9);
        Func<Vector3D, double> rockyBank = d =>
        {
            var uv = grid.UV(d);
            if (uv.X >= 2 && uv.X < 5 && uv.Y >= 2 && uv.Y < 7) return level - 8;
            if (uv.X >= 5 && uv.X < 6 && uv.Y >= 2 && uv.Y < 7)
                return uv.X < 5.25 || uv.X >= 5.875 ? level - 1 : level + 4;
            return level + 12;
        };
        Func<Vector3D, bool> core = d =>
        {
            var uv = grid.UV(d);
            return uv.X >= 2 && uv.X < 5 && uv.Y >= 2 && uv.Y < 7;
        };
        var lake = SheetLakes.BuildBodyTile(grid, rockyBank, level, _ => true, core,
            basin: true, edited: (x, y) => x == 5 && y >= 2 && y < 7);
        lake.PrepareGpuAndShore();
        bool sealedBank = true, dryPits = true;
        for (int y = 3; y <= 5; y++)
        {
            int i = 5 + grid.N * y;
            sealedBank &= lake.Ground[i] > lake.Level && !lake.Wet[i] && lake.Cross[i]
                && WaterBody.Covered(lake, 5.125, y + 0.5)
                && BitConverter.ToUInt64(lake.GpuWetBytes, i * 8) != 0;
            dryPits &= !WaterBody.Covered(lake, 5.875, y + 0.5)
                && !lake.FineWet.Contains((long)(5 * lake.Sub + lake.Sub - 1)
                    + (long)grid.N * lake.Sub * (y * lake.Sub + lake.Sub / 2));
        }
        Check(sealedBank && lake.FineWet.Count > 0,
            "v0.2.22 edited dry-centered rocky basin bank seals fine CPU/GPU shoreline continuously");
        Check(dryPits, "v0.2.22 disconnected carved pits behind dry ridge stay dry");

        // Unedited gentle rim cell (Ground == Level + 0.02, spill == Ground) must never be refused as an open spillway.
        Func<Vector3D, double> gentleRim = d =>
        {
            var uv = grid.UV(d);
            if (uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 6) return level - 5;
            if (uv.X >= 6 && uv.X < 7 && uv.Y >= 4 && uv.Y < 5)
                return uv.X < 6.4 ? level - 0.4 : level + 0.02;
            if (uv.X >= 7 && uv.Y >= 4 && uv.Y < 5) return level - 3;
            return level + 10;
        };
        Func<Vector3D, bool> rimCore = d => { var uv = grid.UV(d); return uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 6; };
        var gentleLake = SheetLakes.BuildBodyTile(grid, gentleRim, level + 5, _ => true, rimCore, basin: true);
        gentleLake.PrepareGpuAndShore();
        int rimIdx = 6 + grid.N * 4;
        Check(!gentleLake.Wet[rimIdx] && gentleLake.Cross[rimIdx]
            && WaterBody.Covered(gentleLake, 6.125, 4.5)
            && BitConverter.ToUInt64(gentleLake.GpuWetBytes, rimIdx * 8) != 0,
            "v0.2.22 unedited gentle rim shore cell (Ground ~= Level + 0.02) preserves fine shoreline coverage");

        string why;
        const string stub = "struct VsOut { float4 position : SV_Position; uint index : TEXCOORD0; };\n"
            + "StructuredBuffer<BillboardData> BillboardBuffer;\n"
            + "VsOut __vertex_shader(uint i) { BillboardBuffer[vertex.index]; BillboardBuffer[vertex.index]; BillboardBuffer[vertex.index]; }\n"
            + "void __pixel_shader(VsOut vertex) {}\n";
        string vsCheck = GpuShader.Make(stub, out why);
        Check(vsCheck != null && vsCheck.Contains("waterDepth = bed; depthX = bed > 0 ? -gdx : 0; depthY = bed > 0 ? -gdy : 0;"),
            "v0.2.22 vertex shader assigns waterDepth = bed and bed slope gradients before HW_Waves and lakeCover");

        // v0.2.23: GpuData.Disc waterline stability (D -> level+ must never collapse rOut toward 0 or NaN)
        const double lakeLevel = 72562.2;
        var lookHoriz = MatrixD.CreateLookAt(Vector3D.Zero, Vector3D.Forward, Vector3D.Up);
        double[] alts = { 1e-12, 1e-7, 1e-4, 0.01, 0.1, 0.5, 5.0, 50.0, 0.0, -0.5 };
        bool discStable = true;
        foreach (double alt in alts)
        {
            float rOut; int rings, s0, drawn;
            GpuData.Disc(new Vector3D(0, -(lakeLevel + alt), 0), lakeLevel, lookHoriz, 0.7, 16.0 / 9.0,
                out rOut, out rings, out s0, out drawn);
            discStable &= !float.IsNaN(rOut) && !float.IsInfinity(rOut)
                && rOut >= 1000f && rings >= 16 && drawn > 0;
        }
        float r50; int r50Rings, r50S0, r50Drawn;
        GpuData.Disc(new Vector3D(0, -(lakeLevel + 50.0), 0), lakeLevel, lookHoriz, 0.7, 16.0 / 9.0,
            out r50, out r50Rings, out r50S0, out r50Drawn);
        double exact50 = lakeLevel * Math.Acos(lakeLevel / (lakeLevel + 50.0));
        Check(discStable && Math.Abs(r50 - exact50) < 0.5,
            "v0.2.23 GpuData.Disc preserves >=1 km horizon reach at grazing D -> level+ without NaN/collapse and matches exact horizon at +50 m");

        // v0.2.23: FillCb packs topside -1000 m when off-body camera is physically above b.Level (prevents underside shading on grazing rings),
        // while keeping -1e6f sentinel when below b.Level and preserving exact signed EyeDepth when over the body.
        var cbTest = new float[GpuData.CbFloats];
        var cbFrame = new GpuFrame { EyeDepth = -1e6f };
        int opticYAt = 40 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets * 4 + 4 + 45;
        var dryAboveBody = new GpuBody { Level = lakeLevel, EyeDepth = -1e6f };
        GpuData.FillCb(cbTest, cbFrame, dryAboveBody, new Vector3D(0, -(lakeLevel + 0.05), 0), 3, 64, 64, 0);
        float packedAbove = cbTest[opticYAt];
        GpuData.FillCb(cbTest, cbFrame, dryAboveBody, new Vector3D(0, -(lakeLevel - 5.0), 0), 3, 64, 64, 0);
        float packedBelow = cbTest[opticYAt];
        var overBody = new GpuBody { Level = lakeLevel, EyeDepth = -0.25f };
        GpuData.FillCb(cbTest, cbFrame, overBody, new Vector3D(0, -(lakeLevel + 0.25), 0), 3, 64, 64, 0);
        float packedOver = cbTest[opticYAt];
        Check(packedAbove == -1000f && packedBelow == -1e6f && Math.Abs(packedOver - (-0.25f)) < 1e-5f,
            "v0.2.23 GpuData.FillCb packs topside -1000 m above level off-body, -1e6f below level, and exact EyeDepth over body");

        // v0.2.23: custom /water ocean connectivity filter drops landlocked craters (like Paradise lake 22)
        // while still flooding newly submerged coastal lowlands outside the old manifest ocean mask.
        var customGrid = new TangentGrid(Vector3D.Up, 72497.8, 32.0, 16);
        const double seaLvl = 72497.8;
        Func<Vector3D, double> paradiseCoast = d =>
        {
            var uv = customGrid.UV(d);
            if (uv.X < 4) return seaLvl - 40.0;                                       // original manifest ocean
            if (uv.X < 6 && uv.Y >= 4 && uv.Y < 12) return seaLvl - 5.0;              // newly flooded coastal bay (outside old mask)
            if (uv.X >= 10 && uv.X < 13 && uv.Y >= 6 && uv.Y < 10) return seaLvl - 26.3; // landlocked lake 22 crater pit
            if (uv.X >= 14 && uv.Y >= 1 && uv.Y < 3) return seaLvl - 15.0;            // highland crater straddling east border
            return seaLvl + 65.0;                                                     // +65 m highland rim
        };
        Func<Vector3D, bool> oldOceanMask = d => customGrid.UV(d).X < 4;
        Func<Vector3D, bool> highlandLakeMask = d =>
        {
            var uv = customGrid.UV(d);
            return (uv.X >= 10 && uv.X < 13 && uv.Y >= 6 && uv.Y < 10)
                || (uv.X >= 14 && uv.Y >= 1 && uv.Y < 3);
        };
        var customSeaTile = SheetLakes.BuildOceanTile(customGrid, paradiseCoast, seaLvl, null, null, oldOceanMask, highlandLakeMask);
        customSeaTile.PrepareGpuAndShore();
        int bayCell = 5 + 16 * 8;
        int craterCell = 11 + 16 * 8;
        int borderCraterCell = 15 + 16 * 2;
        Check(customSeaTile.Wet[bayCell]
            && !customSeaTile.Wet[craterCell] && customSeaTile.FineBlock[craterCell] == 0
            && !customSeaTile.Wet[borderCraterCell]
            && BitConverter.ToUInt64(customSeaTile.GpuWetBytes, craterCell * 8) == 0
            && customSeaTile.Note != null && customSeaTile.Note.Contains("dropped"),
            "v0.2.23 custom-sea KeepOpenCustomSea keeps flooded coastal bays while dropping landlocked and border highland lake craters");

        // v0.2.23: mountain plateau tile with zero ocean and only a landlocked crater drops to 0 wet cells.
        var plateauTile = SheetLakes.BuildOceanTile(customGrid, d =>
        {
            var uv = customGrid.UV(d);
            return uv.X >= 6 && uv.X < 10 && uv.Y >= 6 && uv.Y < 10 ? seaLvl - 26.3 : seaLvl + 80.0;
        }, seaLvl, null, null, _ => false, _ => false);
        Check(plateauTile.WetCells == 0 && plateauTile.FineWet.Count == 0,
            "v0.2.23 custom-sea KeepOpenCustomSea empties isolated crater on ocean-free mountain plateau tile");

        // v0.2.23: player-dug voxel canal across a ridge from open ocean into a pit still floods cleanly.
        var canalTile = SheetLakes.BuildOceanTile(customGrid, d =>
        {
            var uv = customGrid.UV(d);
            if (uv.X < 4) return seaLvl - 20.0;
            if (uv.X >= 4 && uv.X < 6 && uv.Y >= 7 && uv.Y < 8)
                return Math.Abs(uv.Y - 7.5) < 0.15 ? seaLvl - 4.0 : seaLvl + 5.0;
            if (uv.X >= 6 && uv.X < 9 && uv.Y >= 6 && uv.Y < 9) return seaLvl - 10.0;
            return seaLvl + 30.0;
        }, seaLvl, (x, y) => x >= 4 && x < 6 && y == 7, null, oldOceanMask, null);
        Check(canalTile.Wet[7 + 16 * 7],
            "v0.2.23 custom-sea KeepOpenCustomSea floods through narrow edited voxel canal connected to open sea");

        // v0.2.23: dropped cell separated from open sea by a thin ridge stays dry even in FineWet/Covered,
        // and an 8x8 preview tile centered inside a highland crater stays empty (no provisional lower lake flash).
        var ridgeTile = SheetLakes.BuildOceanTile(customGrid, d =>
        {
            var uv = customGrid.UV(d);
            if (uv.X < 4.0) return seaLvl - 15.0;
            if (Math.Abs(uv.X - 4.0) < 0.08) return seaLvl + 6.0;
            if (uv.X < 5.0 && uv.Y >= 6 && uv.Y < 10) return seaLvl - 12.0;
            return seaLvl + 40.0;
        }, seaLvl, null, null, oldOceanMask, null);
        ridgeTile.PrepareGpuAndShore();
        int behindRidgeCell = 4 + 16 * 8;
        var previewGrid = new TangentGrid(Vector3D.Up, seaLvl, 32.0, 8);
        var previewInCrater = SheetLakes.BuildOceanTile(previewGrid, _ => seaLvl - 26.3, seaLvl, null, null, _ => false, _ => true);
        Check(!ridgeTile.Wet[behindRidgeCell] && !WaterBody.Covered(ridgeTile, 4.5, 8.5)
            && BitConverter.ToUInt64(ridgeTile.GpuWetBytes, behindRidgeCell * 8) == 0
            && previewInCrater.WetCells == 0,
            "v0.2.23 dropped ridge-separated cell stays dry in FineWet/Covered/GPU and 8x8 crater preview stays empty");

        // v0.2.23: PlanetWater.StillOn / BelowBedrock rejects core-trapped grids while preserving seabed and <=500 m caves.
        var bylenMan = new Manifest
        {
            R = 200000.0, MinRadius = 194000.0, SeaRadius = 194000.0, SeaOwner = 1,
            MaskW = 4, MaskH = 2, Mask = new byte[] { 0xFF },
            Lakes = new Manifest.Lake[0], LakeOwner = new byte[0]
        };
        WaterSample coreSample, caveSample, seabedSample, cliffFloorSample;
        bool coreHit = PlanetWater.StillOn(bylenMan, 1.0, Vector3D.Zero, 0.0, Vector3D.UnitY * 91.2, out coreSample);
        bool mantleHit = PlanetWater.StillOn(bylenMan, 1.0, Vector3D.Zero, 0.0, Vector3D.UnitY * 193400.0, out coreSample);
        bool caveHit = PlanetWater.StillOn(bylenMan, 1.0, Vector3D.Zero, 0.0, Vector3D.UnitY * 193600.0, out caveSample);
        bool seabedHit = PlanetWater.StillOn(bylenMan, 1.0, Vector3D.Zero, 717.8, Vector3D.UnitY * 194000.1, out seabedSample);
        var noMinMan = new Manifest
        {
            R = 74000.0, MinRadius = 0.0, SeaRadius = 72497.8, SeaOwner = 1,
            MaskW = 4, MaskH = 2, Mask = new byte[] { 0xFF },
            Lakes = new Manifest.Lake[0], LakeOwner = new byte[0]
        };
        bool noMinCore = PlanetWater.StillOn(noMinMan, 1.0, Vector3D.Zero, 0.0, Vector3D.UnitY * 192.7, out cliffFloorSample);
        bool noMinSea = PlanetWater.StillOn(noMinMan, 1.0, Vector3D.Zero, 0.0, Vector3D.UnitY * 71780.1, out cliffFloorSample);
        Check(!coreHit && !mantleHit && caveHit && seabedHit && !noMinCore && noMinSea
            && !PlanetWater.BelowBedrock(72490.0, Math.Min(72497.8, 73100.0), 72497.8),
            "v0.2.23 PlanetWater.StillOn/BelowBedrock rejects core-trapped grids while preserving seabed, 400 m caves, and overhang water");

        // v0.2.24: inland-lake water's-edge parity with main ocean (4 m cells, Sub=2)
        const double r = 60000;
        var centre = new Vector3D(65536);
        var size = new Vector3I(131072);
        Func<bool> current = () => true;
        var lake4Grid = new TangentGrid(Vector3D.UnitY, r, 4, 10);
        Func<Vector3D, double> lakeProc = d =>
        {
            var uv = lake4Grid.UV(d);
            if (uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 7) return r - 6.0;
            return r + 10.0;
        };
        Func<Vector3D, bool> lakeCore4 = d => { var uv = lake4Grid.UV(d); return uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 7; };
        var overhangBox = new BoundingBoxI(
            Vector3I.Round(centre + new Vector3D(-64, r - 20, -64)),
            Vector3I.Round(centre + new Vector3D(64, r + 24, 64)));
        SavedVoxelTerrain.RangeModified overhangMod = (ref BoundingBoxI box) =>
            box.Min.X <= overhangBox.Max.X && box.Max.X >= overhangBox.Min.X
            && box.Min.Y <= overhangBox.Max.Y && box.Max.Y >= overhangBox.Min.Y
            && box.Min.Z <= overhangBox.Max.Z && box.Max.Z >= overhangBox.Min.Z;
        var overhangTerrain = new SavedVoxelTerrain(centre, size, r - 40, overhangMod, p =>
        {
            var rel = (Vector3D)p - centre;
            var d = Vector3D.Normalize(rel);
            var uv = lake4Grid.UV(d);
            double hRel = rel.Length() - r;
            if (uv.X >= 6 && uv.X < 7 && uv.Y >= 4 && uv.Y < 6 && uv.X < 6.45)
                return (hRel <= -3.0 || (hRel >= 4.0 && hRel <= 10.0)) ? (byte)255 : (byte)0;
            return rel.Length() <= lakeProc(d) ? (byte)255 : (byte)0;
        }, current);
        var overhangLake = SheetLakes.BuildManifestTerrain(lake4Grid, lakeProc, r, _ => true, lakeCore4, true, overhangTerrain, current);
        overhangLake.PrepareGpuAndShore();
        int overhangCell = 6 + 10 * 5;
        Check(!overhangLake.Wet[overhangCell] && overhangLake.Cross[overhangCell]
            && WaterBody.Covered(overhangLake, 6.25, 5.5)
            && BitConverter.ToUInt64(overhangLake.GpuWetBytes, overhangCell * 8) != 0,
            "v0.2.24 inland lake fine shoreline uses HeightAtLevel after ClosedBasin so carved overhangs seal cleanly");

        Func<Vector3D, double> cliffLakeGround = d =>
        {
            var uv = lake4Grid.UV(d);
            if (uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 7) return r - 6.0;
            if (uv.X >= 6 && uv.X < 7 && uv.Y >= 4 && uv.Y < 5)
            {
                bool atCenter = Math.Abs(uv.X - 6.5) < 0.05 && Math.Abs(uv.Y - 4.5) < 0.05;
                return atCenter ? r + 0.15 : r - 0.4;
            }
            if (uv.X >= 6 && uv.X < 7 && uv.Y >= 5 && uv.Y < 6)
                return r - 0.6 + (uv.X - 6.0) * 4.0 * 2.8;
            if (uv.X >= 2 && uv.X < 3 && uv.Y >= 5 && uv.Y < 6)
                return r + 3.5;
            return r + 10.0;
        };
        Func<Vector3D, bool> tightNear = d => lake4Grid.UV(d).X < 6.0;
        var cliffLake = SheetLakes.BuildBodyTile(lake4Grid, cliffLakeGround, r, tightNear, lakeCore4, basin: true);
        cliffLake.PrepareGpuAndShore();
        int allSubCell = 6 + 10 * 4;
        int steepCliffCell = 6 + 10 * 5;
        int dryWallCell = 2 + 10 * 5;
        Check(!cliffLake.Wet[allSubCell] && cliffLake.Cross[allSubCell]
            && WaterBody.Covered(cliffLake, 6.25, 4.25)
            && BitConverter.ToUInt64(cliffLake.GpuWetBytes, allSubCell * 8) != 0,
            "v0.2.24 inland lake dry-centered cls==1 cell outside coarse near mask with all-submerged fine samples seals CPU/GPU");
        Check(!cliffLake.Wet[steepCliffCell] && cliffLake.Cross[steepCliffCell]
            && !WaterBody.Covered(cliffLake, 6.25, 5.25)
            && BitConverter.ToUInt64(cliffLake.GpuWetBytes, steepCliffCell * 8) != 0
            && !cliffLake.Cross[dryWallCell] && BitConverter.ToUInt64(cliffLake.GpuWetBytes, dryWallCell * 8) == 0,
            "v0.2.24 steep >65 deg lake cliff-toe gets render-only FineTuck/GPU seal without physics leak while dry wall stays 0UL");

        VoxelShorePatch.PatchResult livePatch;
        bool patched = VoxelShorePatch.ApplyVoxelHeights(cliffLake, 5, 6, 4, 5, (fx, fy) =>
        {
            int cx = fx / cliffLake.Sub, cy = fy / cliffLake.Sub;
            if (cx == 5) return -4.0f;
            return cx == 6 && cy == 5 ? 0.8f : float.NaN;
        }, out livePatch);
        long tuckKey = (long)(6 * cliffLake.Sub) + (long)(10 * cliffLake.Sub) * (5 * cliffLake.Sub);
        Check(patched && livePatch != null && !livePatch.Wet[allSubCell] && !livePatch.Wet[steepCliffCell] && livePatch.Cross[steepCliffCell]
            && livePatch.FineTuck != null && livePatch.FineTuck.Contains(tuckKey),
            "v0.2.24 live VoxelShorePatch preserves FineTuck/Cross on adjacent +0.8 m bank without promoting unedited Wet=false cell");
        VoxelShorePatch.ApplyResultOnGameThread(cliffLake, livePatch);
        VoxelShorePatch.PatchResult fillPatch;
        bool filled = VoxelShorePatch.ApplyVoxelHeights(cliffLake, 5, 6, 4, 6, (fx, fy) =>
        {
            int cx = fx / cliffLake.Sub, cy = fy / cliffLake.Sub;
            return (cx == 5 || (cx == 6 && cy == 4)) ? 4.0f : float.NaN;
        }, out fillPatch);
        Check(filled && fillPatch != null && !fillPatch.FineTuck.Contains(tuckKey) && !fillPatch.Cross[steepCliffCell],
            "v0.2.24 live VoxelShorePatch prunes stale unedited FineTuck and clears Cross when adjacent wet water is filled with rock");

        // --- v0.2.25: FFT clock-runahead / pause / slow-sim PLL + remaining inland lake shoreline edge cases ---
        {
            FftSeaDrive.EndSession();
            GpuData.ResetLiveFrac();
            var ownerLake = new WaterLake { Name = "lake 23", Body = 23, PlanetId = 1 };
            double sim = 0.0, mono = 100.0;
            bool monotonic = true, stayedLocked = true, neverStalled = true;
            double prevPres = double.NegativeInfinity;
            var s0 = FftSeaDrive.TestRingSlot(0);
            var s1 = FftSeaDrive.TestRingSlot(1);
            var s2 = FftSeaDrive.TestRingSlot(2);
            s0.Owner = ownerLake; s1.Owner = ownerLake; s2.Owner = ownerLake;
            s0.Stamp = 201; s0.Time = 0.0;
            s1.Stamp = 202; s1.Time = 0.033;
            var curPair = new FftSea.Pair { Prev = s0, Cur = s1, StampA = 201, StampB = 202 };
            GpuData.TestMono = mono;
            GpuData.TickPresent(sim);
            GpuData.SelectDrawPair(curPair, 201, 202);
            for (int step = 0; step < 1000; step++)
            {
                mono += 0.3; sim += 0.27;
                GpuData.TestMono = mono;
                GpuData.TickPresent(sim);
                if (GpuData.PresentT + 1e-12 < prevPres) monotonic = false;
                if (Math.Abs(GpuData.PresentT - sim) > 0.5) stayedLocked = false;
                prevPres = GpuData.PresentT;
            }
            for (int step = 0; step < 100; step++)
            {
                mono += 0.1;
                GpuData.TestMono = mono;
                GpuData.TickPresent(sim);
                if (GpuData.PresentT + 1e-12 < prevPres) monotonic = false;
                if (GpuData.PresentT - sim > 0.5) stayedLocked = false;
                prevPres = GpuData.PresentT;
            }
            double bNow; bool resync; int waitMs;
            bool deferAhead = FftSeaDrive.ShouldDeferOrResync(sim, GpuData.PresentT, true, GpuData.PresentT + 0.017, GpuData.PresentT + 0.05, 0.023, out bNow, out resync, out waitMs) && !resync && waitMs >= 1 && waitMs <= 5;
            bool deferUnconsumed = FftSeaDrive.ShouldDeferOrResync(sim, GpuData.PresentT, true, GpuData.PresentT + 0.008, GpuData.PresentT + 0.020, 0.023, out bNow, out resync, out waitMs) && !resync && waitMs >= 1;
            bool resyncFar = !FftSeaDrive.ShouldDeferOrResync(sim, GpuData.PresentT, true, GpuData.PresentT + 0.967, GpuData.PresentT + 1.0, 0.023, out bNow, out resync, out waitMs) && resync;
            s1.Stamp = 301; s1.Time = GpuData.PresentT + 5.0;
            s2.Stamp = 302; s2.Time = GpuData.PresentT + 5.033;
            var jumped = new FftSea.Pair { Prev = s1, Cur = s2, StampA = 301, StampB = 302 };
            var recovered = GpuData.SelectDrawPair(jumped, 301, 302);
            neverStalled = ReferenceEquals(recovered, jumped) && GpuData.PresentT >= s1.Time - 1e-9;
            GpuData.ResetLiveFrac();
            GpuData.TestMono = 0;
            Check(monotonic && stayedLocked && deferAhead && deferUnconsumed && resyncFar && neverStalled,
                "v0.2.25 FFT PLL tracks simSpeed=0.90 and Esc pauses without 5 s drift-snap freeze; worker defers/resyncs and SelectDrawPair recovers behind-stall");

            Func<double, double, double, bool> runClosedLoop = (simSpeed, timerQ, pauseSec) =>
            {
                FftSeaDrive.EndSession();
                GpuData.ResetLiveFrac();
                double nowT = 197376.0, workerWake = 0.0;
                FftSea.Pair published = null, prevShownPair = null;
                long stampSeq = 400;
                int slotIdx = 0, uploads = 0, clamps = 0, back = 0;
                double maxJump = 0.0, prevShown = double.NaN, lastMs = 9.0;
                float maxFrac = 0f;
                for (int ms = 0; ms < 10000; ms++)
                {
                    double m = 100.0 + ms / 1000.0;
                    bool paused = pauseSec > 0 && ms >= 3000 && ms < 3000 + (int)(pauseSec * 1000);
                    if (ms % 17 == 0 && !paused) nowT += 0.017 * simSpeed;
                    if (m >= workerWake)
                    {
                        bool same = published != null && published.Cur != null;
                        double stepMs = Math.Max(33.0, Math.Min(80.0, lastMs));
                        double stepS = Math.Max(0.008, stepMs / 1000.0);
                        double buildLead = Math.Max(0.012, Math.Min(stepS - 0.004, (Math.Max(4.0, Math.Min(33.0, lastMs)) + 14.0) / 1000.0));
                        double prevT = same && published.Prev != null ? published.Prev.Time : double.NaN;
                        double bn; bool rs; int wm;
                        if (FftSeaDrive.ShouldDeferOrResync(nowT, GpuData.PresentT, same, prevT, same ? published.Cur.Time : double.NaN, buildLead, out bn, out rs, out wm))
                            workerWake = m + Math.Ceiling(wm / timerQ) * timerQ / 1000.0;
                        else
                        {
                            if (rs) same = false;
                            double tNext = same ? published.Cur.Time + stepS : bn + stepS;
                            if (tNext < bn + buildLead) tNext = bn + stepS;
                            var slot = FftSeaDrive.TestRingSlot(slotIdx++ % FftSeaDrive.RingSlots);
                            slot.Owner = ownerLake; slot.Time = tNext; slot.Stamp = ++stampSeq;
                            published = new FftSea.Pair { Prev = same ? published.Cur : null, Cur = slot, StampA = same ? published.Cur.Stamp : 0, StampB = slot.Stamp };
                            lastMs = (ms >= 5000 && ms < 5100) ? 50.0 : 9.0;
                            workerWake = m + lastMs / 1000.0;
                        }
                    }
                    if (ms % 8 == 0)
                    {
                        GpuData.TestMono = m;
                        GpuData.TickPresent(nowT);
                        if (published != null)
                        {
                            var sel = GpuData.SelectDrawPair(published, published.StampA, published.StampB);
                            if (sel != null && !ReferenceEquals(sel, prevShownPair)) { uploads++; prevShownPair = sel; }
                            float fr = GpuData.FracFor(sel);
                            if (fr > maxFrac) maxFrac = fr;
                            if (fr >= 1.99f) clamps++;
                            if (sel != null && sel.Cur != null)
                            {
                                double t0 = sel.Prev != null ? sel.Prev.Time : sel.Cur.Time;
                                double sp = sel.Cur.Time > t0 ? sel.Cur.Time - t0 : 0.033;
                                double shown = t0 + fr * sp;
                                if (!double.IsNaN(prevShown) && ms > 500 && !paused)
                                {
                                    double d = shown - prevShown;
                                    if (d < -1e-6) back++;
                                    if (d > maxJump) maxJump = d;
                                }
                                prevShown = shown;
                            }
                        }
                    }
                }
                GpuData.ResetLiveFrac();
                GpuData.TestMono = 0;
                double activeFrac = (10.0 - pauseSec) / 10.0;
                int minUploads = (int)(250 * simSpeed * activeFrac);
                return uploads >= minUploads && maxFrac <= 1.25f && clamps == 0 && back == 0 && maxJump <= 0.025;
            };
            Check(runClosedLoop(0.98, 1.0, 0.0) && runClosedLoop(0.95, 15.6, 0.0) && runClosedLoop(0.80, 15.6, 0.0) && runClosedLoop(0.98, 15.6, 3.0),
                "v0.2.26 closed-loop FFT worker+PLL maintains ~30 Hz*simSpeed cadence across 0.98/0.95/0.80, 15.6 ms timer jitter, 50 ms build spike & 3 s pause with 0 clamps and 0 snaps");
        }

        {
            Func<Vector3D, double> rimEditedGround = d =>
            {
                var uv = lake4Grid.UV(d);
                if (uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 7) return r - 6.0;
                if (uv.X >= 6 && uv.X < 7 && uv.Y >= 4 && uv.Y < 6)
                    return uv.X < 6.4 ? r - 0.5 : r + 0.02;
                if (uv.X >= 4 && uv.X < 5 && uv.Y < 3) return r;
                return r + 10.0;
            };
            var rimEditedLake = SheetLakes.BuildBodyTile(lake4Grid, rimEditedGround, r + 12.0, _ => true, lakeCore4,
                basin: true, edited: (x, y) => (x == 6 && (y == 4 || y == 5)) || (x == 4 && y <= 2));
            rimEditedLake.PrepareGpuAndShore();
            int shoreCellA = 6 + 10 * 4;
            int shoreCellB = 6 + 10 * 5;
            int drainRimCell = 4 + 10 * 2;
            Check(!rimEditedLake.Wet[shoreCellA] && rimEditedLake.Cross[shoreCellA]
                && !rimEditedLake.Wet[shoreCellB] && rimEditedLake.Cross[shoreCellB]
                && WaterBody.Covered(rimEditedLake, 6.25, 4.25)
                && BitConverter.ToUInt64(rimEditedLake.GpuWetBytes, shoreCellA * 8) != 0
                && BitConverter.ToUInt64(rimEditedLake.GpuWetBytes, shoreCellB * 8) != 0
                && !rimEditedLake.Wet[drainRimCell] && !rimEditedLake.Cross[drainRimCell]
                && BitConverter.ToUInt64(rimEditedLake.GpuWetBytes, drainRimCell * 8) == 0,
                "v0.2.25 rim-lowered edited shoreline strip (2x Ground~=Level+0.02) seals while 3-cell open spillway stays 0UL");
        }

        {
            Func<Vector3D, double> ridgeAndCove = d =>
            {
                var uv = lake4Grid.UV(d);
                if (uv.X >= 3 && uv.X < 6 && uv.Y >= 3 && uv.Y < 7) return r - 6.0;
                if (uv.X >= 6 && uv.X < 7 && uv.Y >= 5 && uv.Y < 6)
                    return r + 1.8 + (uv.X - 6.0) * 4.0;
                if (uv.X >= 6 && uv.X < 8 && uv.Y >= 3 && uv.Y < 4)
                    return uv.Y < 3.45 ? r - 1.2 : r + 4.0;
                if (uv.X >= 2 && uv.X < 3 && uv.Y >= 5 && uv.Y < 6)
                    return r + 3.5;
                return r + 10.0;
            };
            var rcLake = SheetLakes.BuildBodyTile(lake4Grid, ridgeAndCove, r, _ => true, lakeCore4,
                basin: true, edited: (x, y) => (x == 6 || x == 7) && y == 3);
            rcLake.PrepareGpuAndShore();
            int ridgeCell = 6 + 10 * 5;
            int wallCell = 2 + 10 * 5;
            int cove1 = 6 + 10 * 3;
            int cove2 = 7 + 10 * 3;
            int dryOutside = 7 + 10 * 5;
            Check(!rcLake.Wet[ridgeCell] && rcLake.Cross[ridgeCell]
                && !WaterBody.Covered(rcLake, 6.25, 5.25)
                && BitConverter.ToUInt64(rcLake.GpuWetBytes, ridgeCell * 8) != 0
                && !rcLake.Cross[wallCell] && BitConverter.ToUInt64(rcLake.GpuWetBytes, wallCell * 8) == 0,
                "v0.2.25 steep rocky ridge cls==1 cell (+1.8 m edge) seals via render-only FineTuck while +3.5 m wall stays 0UL");
            Check(!rcLake.Wet[cove1] && rcLake.Cross[cove1] && WaterBody.Covered(rcLake, 6.25, 3.25)
                && !rcLake.Wet[cove2] && rcLake.Cross[cove2] && WaterBody.Covered(rcLake, 7.25, 3.25)
                && BitConverter.ToUInt64(rcLake.GpuWetBytes, cove2 * 8) != 0
                && !rcLake.Cross[dryOutside] && BitConverter.ToUInt64(rcLake.GpuWetBytes, dryOutside * 8) == 0,
                "v0.2.25 multi-cell (2-cell deep) carved/edited inland cove seals continuously across cls==1 and cls==2 while unedited cls==2 stays 0UL");

            VoxelShorePatch.PatchResult steepPatch;
            bool spOk = VoxelShorePatch.ApplyVoxelHeights(rcLake, 5, 6, 5, 5, (fx, fy) =>
            {
                int cx = fx / rcLake.Sub;
                return cx == 5 ? -4.0f : 2.0f;
            }, out steepPatch);
            long ridgeFk = (long)(6 * rcLake.Sub) + (long)(10 * rcLake.Sub) * (5 * rcLake.Sub);
            Check(spOk && steepPatch != null && !steepPatch.Wet[ridgeCell] && steepPatch.Cross[ridgeCell]
                && steepPatch.FineTuck != null && steepPatch.FineTuck.Contains(ridgeFk),
                "v0.2.25 live VoxelShorePatch preserves FineTuck/Cross on steep +2.0 m drilled rocky bank");
        }
    }

}
