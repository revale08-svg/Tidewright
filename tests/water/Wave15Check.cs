// Phase 1.5 Wave 2: sea-tile FFT hold, dry-tile fetch floor, shallow spectral transmission, roughness Fresnel, sliding-strip reuse.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using System.Threading;
using HopelessWater;
using HopelessWorlds;
using VRageMath;

static partial class Wave15Check
{
    static int _fail;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) _fail++; }

    static readonly Regex _usingCtxDevice = new Regex(@"using\s*\(\s*var\s+\w+\s*=\s*\w+\.Device\s*\)", RegexOptions.Compiled);

    static readonly Regex Register = new Regex(@"\bregister\s*\(\s*([stbu])\s*(\d+)\s*\)", RegexOptions.IgnoreCase);

    static void CheckRegisters(string path, string source)
    {
        foreach (Match match in Register.Matches(source))
        {
            int slot;
            if (!int.TryParse(match.Groups[2].Value, out slot) || slot >= 128 ||
                (slot == 15 && match.Groups[1].Value.Equals("s", StringComparison.OrdinalIgnoreCase)))
                Check(false, path + ": forbidden shader binding " + match.Value);
        }
    }

    static void CheckRenderSafety()
    {
        string srcRoot = null;
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        foreach (var root in new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "src")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "src")),
            Path.GetFullPath(Path.Combine("water", "src")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src")),
            Path.GetFullPath(Path.Combine("..", "..", "src")),
        })
        {
            if (Directory.Exists(root)) { srcRoot = root; break; }
        }
        Check(srcRoot != null, "water/src root for Device disposal source guard");
        if (srcRoot == null) return;
        int before = _fail;
        string shaders = Path.Combine(srcRoot, "..", "shaders");
        foreach (string file in Directory.GetFiles(shaders, "*.hlsl*", SearchOption.AllDirectories))
            CheckRegisters(file, File.ReadAllText(file));
        int hits = 0;
        foreach (var file in Directory.GetFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            CheckRegisters(file, text);
            if (_usingCtxDevice.IsMatch(text))
            {
                Check(false, "using-dispose context.Device in " + Path.GetFileName(file));
                hits++;
            }
            if (text.IndexOf(".Device.Dispose()", StringComparison.Ordinal) >= 0)
            {
                Check(false, "explicit .Device.Dispose() in " + Path.GetFileName(file));
                hits++;
            }
        }
        Check(_fail == before && Pixels.ShadowSamplerSlot == 14 && Pixels.VertexShadowSamplerSlot == 15,
            "custom HLSL and embedded kernels use registers < 128; water PS s14, Keen VS s15");
        if (hits == 0)
            Check(true, "zero using(...context.Device) / .Device.Dispose() patterns in water/src");
    }

    static string ReadSrc(params string[] rel)
    {
        foreach (var prefix in new[] { "", Path.Combine("water"), Path.Combine("tools", "RevaleTidewright-Pulsar", "water"), Path.Combine("..", "..") })
        {
            string p = Path.GetFullPath(Path.Combine(prefix, Path.Combine(rel)));
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        return "";
    }

    static void CheckV0227()
    {
        FftSeaDrive.Stop();
        double oldBuilds = FftSeaDrive.Builds, oldLastMs = FftSeaDrive.LastMs;
        FftSeaDrive.Builds = 0;
        FftSeaDrive.NoteBuildMs(68.7);
        Check(FftSeaDrive.LastMs == 68.7 && FftSeaDrive.PaceMs == FftSeaDrive.TargetMs
            && Math.Max(FftSeaDrive.TargetMs, Math.Min(80.0, FftSeaDrive.PaceMs)) == FftSeaDrive.TargetMs,
            "v0.2.27 first-field JIT outlier remains telemetry, not worker cadence");
        FftSeaDrive.NoteBuildMs(62.0);
        Check(FftSeaDrive.PaceMs == FftSeaDrive.TargetMs, "second JIT field cannot stretch cadence");
        FftSeaDrive.NoteBuildMs(41.0);
        Check(Math.Abs(FftSeaDrive.PaceMs - (0.75 * FftSeaDrive.TargetMs + 0.25 * 41.0)) < 1e-8,
            "steady worker build time enters EMA after two JIT fields");
        FftSeaDrive.Stop();
        Check(FftSeaDrive.PaceMs == FftSeaDrive.TargetMs, "worker stop resets pacing");
        FftSeaDrive.Builds = oldBuilds; FftSeaDrive.LastMs = oldLastMs;

        var sea = new WaterLake { Body = -1 };
        var lake = new WaterLake { Body = 23 };
        var field = new FftField { Owner = sea, Stamp = 71 };
        field.L[0] = 128f;
        var pair = new FftSea.Pair { Cur = field, StampB = 71 };
        var ocean = new GpuBody { Lake = sea, Fft = pair, FftScale = 1f };
        var shared = new GpuBody { Lake = lake, Fft = pair, FftScale = 0.2f };
        Check(GpuWater.PairOwned(ocean) && GpuWater.PairOwned(shared)
            && GpuWater.SameDrawInput(shared.Fft, 0, 71, ocean.Fft, 0, 71)
            && !GpuWater.SameDrawInput(shared.Fft, 0, 72, ocean.Fft, 0, 71)
            && !GpuWater.PairOwned(new GpuBody { Lake = lake, Fft = pair, FftScale = 0f }),
            "ocean and FFT-sharing lake retain ownership and reuse one stamped draw selection");

        GpuData.ResetLiveFrac();
        GpuData.TestMono = 1000.0;
        var frame = new GpuFrame { Time = 200000.125 };
        GpuData.TickPresent(frame.Time);
        GpuData.TestMono += 1.0 / 120.0;
        GpuData.TickPresent(frame.Time);
        var analytic = new GpuBody { Id = 24, WaveCount = 1 };
        analytic.A[3] = 1f; analytic.B[1] = 6f;
        var cb = new float[GpuData.CbFloats];
        GpuData.FillCb(cb, frame, analytic, Vector3D.Zero, 3, 1, 1, 0);
        double expectedPhase = 1.0 - 6.0 * (GpuData.PresentT - frame.Time);
        float wrapped = (float)(GpuData.PresentT % 4096.0);
        Check(Math.Abs(cb[43] - expectedPhase) < 1e-5 && analytic.Fft == null,
            "analytic inland lake advances wave phase each 120 Hz render frame at 200000 s");
        Check(cb[39] == wrapped && Math.Pow(2.0, Math.Floor(Math.Log(wrapped, 2.0)) - 23.0) < 0.0005
            && Math.Abs(4096.0 / 1.6 - 2560.0) < 1e-9,
            "HW_Bd2.w wraps at 4096 s with <0.5 ms float ULP and integral spray lifetimes");
        GpuData.FillCb(cb, frame, null, Vector3D.Zero, 0, 0, 0, 0);
        Check(cb[39] == wrapped, "null-body constant buffer uses the same wrapped present time");
        GpuData.ResetLiveFrac();
    }

    // a Fourier field whose cascade 0 is h = hAmp sin(2 pi x / 128), Dx = dxAmp cos(2 pi x / 128) (and its Jxx), the others flat
    static FftField SineField(double hAmp, double dxAmp, long stamp, double time)
    {
        var f = new FftField { Stamp = stamp, Time = time, Rms = 0.4f };
        f.L[0] = f.L[1] = f.L[2] = 128f; f.LambdaMin[0] = f.LambdaMin[1] = f.LambdaMin[2] = 1f;
        int N = FftField.N;
        for (int c = 0; c < FftField.Cascades; c++)
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    double ph = 2 * Math.PI * i / N;
                    int a = f.Index(c, 0, i, j), b = f.Index(c, 1, i, j);
                    if (c == 0)
                    {
                        f.Half[a] = FftSea.ToHalf((float)(dxAmp * Math.Cos(ph)));
                        f.Half[a + 2] = FftSea.ToHalf((float)(hAmp * Math.Sin(ph)));
                        f.Half[b + 2] = FftSea.ToHalf((float)(-dxAmp * 2 * Math.PI / 128 * Math.Sin(ph)));
                    }
                    f.Half[b + 3] = 0;
                }
        return f;
    }

    static float Smooth(float a, float b, float x)
    {
        float t = x <= a ? 0f : x >= b ? 1f : (x - a) / (b - a);
        return t * t * (3f - 2f * t);
    }

    static Vector3 Transmit(float zM, float viewPath)
    {
        float w = Smooth(12f, 60f, zM);
        var sigma = Vector3.Lerp(new Vector3(0.45f, 0.12f, 0.08f), new Vector3(0.40f, 0.06f, 0.02f), w);
        return new Vector3((float)Math.Exp(-sigma.X * viewPath), (float)Math.Exp(-sigma.Y * viewPath), (float)Math.Exp(-sigma.Z * viewPath));
    }

    static double ShownTime(FftSea.Pair p, float frac)
    {
        if (p == null || p.Cur == null) return 0;
        double t0 = p.Prev != null ? p.Prev.Time : p.Cur.Time;
        double t1 = p.Cur.Time;
        return t0 + frac * (t1 - t0);
    }

    // ---- performance regressions (2026-12-14): quantized spectrum cache + in-place pool, swell double buffer, bit-cast, lake clip determinism
    static bool SameCascadeTex(FftField a, FftField b)
    {
        for (int j = 0; j < 2 * FftField.N; j++)
            for (int i = 0; i < 3 * FftField.N; i++)
                for (int q = 0; q < 4; q++)
                {
                    int id = 4 * (j * FftField.TexW + i) + q;
                    if (a.Tex[id] != b.Tex[id]) return false;
                }
        return true;
    }

    static bool BytesEq(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static void PerfRegressions()
    {
        Console.WriteLine("perf: FftSea spectrum pool");
        var owner = new object();
        var A = WaveSpectrum.Build(12, 50000, 9.81, 0.7, 5);
        var Aj = WaveSpectrum.Build(12, 50000, 9.81, 0.7 + 0.004, 5);          // 0.23 degrees of wind drift
        var Af = WaveSpectrum.Build(12, 50000, 9.81, 0.7 + 0.5, 5);
        var bld = new FftSea.Builder();
        var F = new FftField();
        bld.Build(owner, A, null, 1, 0, 1.0, F);
        Check(bld.SlotsBuilt == 1, "first build computes one spectrum set");
        bld.Build(owner, Aj, null, 1, 0, 2.0, F);
        Check(bld.SlotsBuilt == 1, "wind angle jitter under 0.5 deg is a spectrum cache hit (no recompute)");
        bld.Build(owner, Af, null, 1, 0, 3.0, F);
        Check(bld.SlotsBuilt == 2, "a 0.5 rad wind turn is a miss");
        var k0 = FftSea.SpectrumKey.Make(A, 0, 100.0); var k1 = FftSea.SpectrumKey.Make(Aj, 0, 100.0);
        var wrapLo = WaveSpectrum.Build(12, 50000, 9.81, -Math.PI + 0.001, 5); var wrapHi = WaveSpectrum.Build(12, 50000, 9.81, Math.PI + 0.001, 5);
        Check(k0.Equals(k1) && k0.GetHashCode() == k1.GetHashCode(), "SpectrumKey: equal keys hash equal");
        Check(FftSea.SpectrumKey.Make(wrapLo, 0, 100.0).Equals(FftSea.SpectrumKey.Make(wrapHi, 0, 100.0)), "SpectrumKey wraps the wind angle (-pi+e and pi+e are one direction)");

        // churn far more distinct sets than the pool has slots, then blend two: the result must equal a fresh builder's
        WaveSet[] sets = new WaveSet[12];
        for (int k = 0; k < sets.Length; k++) sets[k] = WaveSpectrum.Build(8 + k * 0.5, 50000, 9.81, 0.3 + 0.4 * k, 7);
        for (int k = 0; k < sets.Length; k++) bld.Build(owner, sets[k], k > 0 ? sets[k - 1] : null, 0.5, 0, 4.0 + k, F);
        var Bn = sets[3]; var Ao = sets[9];
        bld.Build(owner, Ao, null, 1, 0, 20.0, F);
        var pooled = new FftField(); bld.Build(owner, Bn, Ao, 0.5, 0, 21.0, pooled);
        var fresh = new FftField(); new FftSea.Builder().Build(owner, Bn, Ao, 0.5, 0, 21.0, fresh);
        Check(SameCascadeTex(pooled, fresh), "blend old->now after pool evictions equals a fresh builder's (no clobbered spectrum)");
        var pooled2 = new FftField(); bld.Build(owner, Ao, null, 1, 0, 22.0, pooled2);
        var fresh2 = new FftField(); new FftSea.Builder().Build(owner, Ao, null, 1, 0, 22.0, fresh2);
        Check(SameCascadeTex(pooled2, fresh2), "a set evicted and recomputed in place gives the same sea as a fresh one");

        AppDomain.MonitoringIsEnabled = true;
        for (int k = 0; k < 8; k++) bld.Build(owner, WaveSpectrum.Build(9 + k, 50000, 9.81, 0.1 + k, 11), null, 1, 0, 30.0 + k, F);   // pool full
        int built0 = bld.SlotsBuilt;
        long m0 = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        for (int k = 0; k < 6; k++) bld.Build(owner, WaveSpectrum.Build(20 + k, 50000, 9.81, 1.0 + k, 13), null, 1, 0, 50.0 + k, F);
        long grown = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - m0;
        Check(bld.SlotsBuilt - built0 == 6 && grown < 3L * 1024 * 1024, "6 cache misses on a full pool allocate < 3 MB (was ~12 MB of spectra), allocated " + (grown / 1024) + " KB");

        Console.WriteLine("perf: SwellField ping-pong and empty basin");
        var basin = new HopelessHydro.Basin(160, 2.0);
        for (int j = 40; j < 120; j++) for (int i = 40; i < 120; i++) basin.D[i + 160 * j] = (long)(2.0 / HopelessHydro.Basin.Tick);
        var sw = new HopelessHydro.Swell(); sw.Configure(12, 0.3, 20000, 9.81);
        var field = new HopelessHydro.SwellField();
        field.Compute(basin, 12, sw, 2.0, null, null);
        var h1 = field.Hs; var u1 = field.Ue; var h1Copy = (float[])h1.Clone(); var u1Copy = (float[])u1.Clone();
        Check(sw.On && field.Wet == 6400 && field.MaxHs > 0 && field.Sea == 6400, "SwellField: a wet basin has wet columns and a wave height (wet " + field.Wet + ")");
        field.Compute(basin, 12, sw, 2.0, null, null);
        var h2 = field.Hs; var u2 = field.Ue;
        Check(!ReferenceEquals(h1, h2) && !ReferenceEquals(u1, u2), "SwellField: a compute never writes the arrays a reader holds");
        bool held = true; for (int c = 0; c < h1.Length; c++) if (h1[c] != h1Copy[c] || u1[c] != u1Copy[c]) { held = false; break; }
        bool same = true; for (int c = 0; c < h1.Length; c++) if (h1[c] != h2[c] || u1[c] != u2[c]) { same = false; break; }
        Check(held && same, "SwellField: the published arrays are intact and a repeat compute fills equal ones");
        field.Compute(basin, 12, sw, 2.0, null, null);
        Check(ReferenceEquals(field.Hs, h1) && ReferenceEquals(field.Ue, u1), "SwellField: two buffers ping-pong (no new arrays)");
        for (int c = 0; c < basin.D.Length; c++) basin.D[c] = 0;
        field.Compute(basin, 12, sw, 2.0, null, null);
        bool zero = true; for (int c = 0; c < field.Hs.Length; c++) if (field.Hs[c] != 0 || field.Ue[c] != 0) { zero = false; break; }
        Check(zero && field.Wet == 0 && field.MaxHs == 0 && double.IsNaN(field.MeanUeSea) && double.IsNaN(field.MeanUeRiver), "SwellField: an empty basin publishes zeroed fields (fast path), stale wet data cleared");
        basin.D[5 + 160 * 5] = (long)(2.0 / HopelessHydro.Basin.Tick);
        field.Compute(basin, 12, sw, 2.0, null, null);
        Check(field.Wet == 1 && field.Ue[5 + 160 * 5] > 0, "SwellField: a single wet column is not skipped");

        Console.WriteLine("perf: GpuWake bit cast");
        int[] bits = { 0, 1, -1, 7, -5, int.MinValue, int.MaxValue, 0x7f7fffff, 0x00000001, 0x3f800000, unchecked((int)0xff800000) };
        bool castOk = true;
        foreach (int v in bits) if (!BytesEq(BitConverter.GetBytes(GpuWake.IntFloatBits.ToFloat(v)), BitConverter.GetBytes(v))) castOk = false;
        Check(castOk, "IntFloatBits.ToFloat keeps every int's bits (same as BitConverter)");
        var cor = new int[GpuWake.Levels, 2]; var shf = new int[GpuWake.Levels, 2];
        for (int l = 0; l < GpuWake.Levels; l++) { cor[l, 0] = 10 * l - 3; cor[l, 1] = -7 * l; shf[l, 0] = l - 1; shf[l, 1] = 5 - 3 * l; }
        var cbNew = GpuWake.StepCb(cor, shf, false, 0.016f, 9.81f, 3, null, 2, 5f, 1f, 30f, true);
        var dirty = new float[cbNew.Length]; for (int i = 0; i < dirty.Length; i++) dirty[i] = 123f;
        var cbInto = GpuWake.StepCbInto(dirty, cor, shf, false, 0.016f, 9.81f, 3, null, 2, 5f, 1f, 30f, true);
        bool cbSame = ReferenceEquals(cbInto, dirty) && cbInto.Length == cbNew.Length;
        for (int i = 0; cbSame && i < cbNew.Length; i++) if (!BytesEq(BitConverter.GetBytes(cbNew[i]), BitConverter.GetBytes(cbInto[i]))) cbSame = false;
        Check(cbSame, "StepCbInto over a dirty reused buffer equals a fresh StepCb");

        Console.WriteLine("perf: LakeClip determinism");
        Vector3D qa = Vector3D.Normalize(new Vector3D(1, -0.01, -0.01)), qb = Vector3D.Normalize(new Vector3D(1, 0.01, -0.01)),
                 qc = Vector3D.Normalize(new Vector3D(1, 0.01, 0.01)), qd = Vector3D.Normalize(new Vector3D(1, -0.01, 0.01));
        Func<Vector3D, int> none = dd => 0;
        var q1 = new System.Collections.Generic.List<Vector3D>(); var q2 = new System.Collections.Generic.List<Vector3D>();
        Func<Vector3D, double> half = dd => dd.Y > 0 ? 900.0 : 1100.0;
        int d1 = LakeClip.Emit(qa, qb, qc, qd, 1000.0, 1, half, none, q1);
        int d2 = LakeClip.Emit(qa, qb, qc, qd, 1000.0, 1, half, none, q2);
        bool seq = q1.Count == q2.Count && d1 == d2;
        for (int i = 0; seq && i < q1.Count; i++) if (q1[i] != q2[i]) seq = false;
        Check(seq && q1.Count > 0 && q1.Count % 4 == 0 && d1 > 0, "LakeClip.Emit is deterministic for a settled ground (a cached result equals a recompute); parts dropped " + d1);
        bool capped = false;
        var q3 = new System.Collections.Generic.List<Vector3D>();
        LakeClip.Emit(qa, qb, qc, qd, 1000.0, 1, dd => { capped = true; return double.NaN; }, none, q3);
        Check(capped && q3.Count == 4, "LakeClip.Emit with unanswered ground lookups draws the whole cell (so it is a cell that must not be cached)");
    }

    static void CheckFineBlockOrder(SheetLake tile, string name)
    {
        int n = tile.Grid.N, mid = n / 2;
        var byBlock = new int[tile.FineBlocks];
        int seen = 0, classes = 0, lastClass = 0, lastDistance = -1;
        bool ordered = tile.FineBlock != null;
        if (ordered)
        {
            for (int i = 0; i < tile.FineBlock.Length; i++)
                if (tile.FineBlock[i] > 0) { byBlock[tile.FineBlock[i] - 1] = i; seen++; }
            foreach (int i in byBlock)
            {
                int x = i % n, y = i / n, dx = x - mid, dy = y - mid;
                int cls = SheetLakes.FineClass(tile, x, y, false), d = dx * dx + dy * dy;
                ordered &= cls != 0 && (cls > lastClass || (cls == lastClass && d >= lastDistance));
                classes |= 1 << cls;
                lastClass = cls;
                lastDistance = d;
            }
        }
        Check(ordered && seen == byBlock.Length && classes == 0b1110, name + ": atlas orders all three classes, nearest first");
    }

    struct WallFixture : RoomWallCells.IWallOccupancy
    {
        internal Dictionary<Vector3I, RoomWallCells.BlockSeal> Blocks;
        public RoomWallCells.BlockSeal At(Vector3I cell)
        {
            RoomWallCells.BlockSeal seal;
            return Blocks.TryGetValue(cell, out seal) ? seal : RoomWallCells.BlockSeal.Empty;
        }
    }

    static void CheckRoomWalls()
    {
        var inner = new Vector3I(0, 0, 0);
        var machine = new Vector3I(-1, 0, 0);
        var outerHalf = new Vector3I(-2, 0, 0);
        var interior = new Vector3I(1, 0, 0);
        var window = new Vector3I(0, 0, 1);
        var air = new HashSet<Vector3I> { inner };
        var walls = new HashSet<Vector3I>();
        var occupancy = new WallFixture { Blocks = new Dictionary<Vector3I, RoomWallCells.BlockSeal>
        {
            [machine] = RoomWallCells.BlockSeal.FullSeal,
            [outerHalf] = RoomWallCells.BlockSeal.FullSeal,
            [interior] = RoomWallCells.BlockSeal.Occupied,
            [window] = RoomWallCells.BlockSeal.Occupied,
            [new Vector3I(2, 0, 0)] = RoomWallCells.BlockSeal.Occupied,
            [new Vector3I(1, 1, 0)] = RoomWallCells.BlockSeal.Occupied,
            [new Vector3I(1, -1, 0)] = RoomWallCells.BlockSeal.Occupied,
            [new Vector3I(1, 0, 1)] = RoomWallCells.BlockSeal.Occupied,
            [new Vector3I(1, 0, -1)] = RoomWallCells.BlockSeal.Occupied
        }};
        RoomWallCells.ExpandRoomWallCells(air, walls, 10, occupancy);
        Check(walls.SetEquals(new[] { machine, interior }) && !walls.Contains(window) && !walls.Contains(outerHalf)
            && air.SetEquals(new[] { inner }), "surface mask adds the airtight face and boxed-in block, not the exposed window or outer half; room air unchanged");
        RoomWallCells.ExpandRoomWallCells(air, walls, 1, occupancy);
        Check(walls.Count == 1 && walls.Contains(machine), "room wall expansion stops at the available cell budget");
    }

    static void CheckV0213VoxelAndWind()
    {
        var dir = Vector3D.UnitX;
        var corner = new Vector3D(88, -16, -16);
        var min = Vector3I.Zero;
        var size = new Vector3I(40, 32, 32);
        var voxels = new byte[size.X * size.Y * size.Z];
        // Open sea-level column; a cave ceiling 20 m above cannot dry this water.
        for (int x = 0; x < size.X; x++)
            for (int y = 0; y < size.Y; y++)
                for (int z = 0; z < size.Z; z++)
                    voxels[x + size.X * (y + size.Y * z)] = (byte)(x < 10 || x >= 32 ? 255 : 0);
        double ground;
        Check(VoxelShorePatch.SampleColumnNearLevel(min, size, corner, voxels, Vector3D.Zero, dir, 100, out ground)
            && ground < 100 && ground > 97, "v0.2.13 voxel column finds seabed below level, ignores overhead cave ceiling");
        var grid = new TangentGrid(Vector3D.UnitX, 100, 4, 4);
        var lake = new SheetLake { Grid = grid, Level = 0, Sub = 2, Ground = new float[16],
            Wet = new bool[16], Ring = new bool[16], Band = new bool[16] };
        lake.Wet[5] = true;
        for (int y = 2; y < 4; y++) for (int x = 2; x < 4; x++) lake.FineWet.Add(x + 8L * y);
        VoxelShorePatch.PatchResult patch;
        Check(VoxelShorePatch.ApplyVoxelHeights(lake, 1, 2, 1, 1,
            (x, y) => x < 4 ? -1f : (x == 4 ? -2f : 3f), out patch)
            && patch.FineWet.Contains(4 + 8L * 2) && !patch.FineWet.Contains(5 + 8L * 2),
            "v0.2.13 connected excavation floods and added rock dries");
        VoxelShorePatch.ApplyResultOnGameThread(lake, patch);
        Check(lake.TerrainVersion == 1 && lake.GpuFineAtlasBytes != null, "v0.2.13 shore swap bumps terrain version and packs atlas");
        var pit = new SheetLake { Grid = grid, Level = 0, Sub = 2, Ground = new float[16],
            Wet = new bool[16], Ring = new bool[16], Band = new bool[16] };
        pit.Wet[0] = true; pit.FineWet.Add(0);
        VoxelShorePatch.PatchResult isolated;
        VoxelShorePatch.ApplyVoxelHeights(pit, 3, 3, 3, 3, (x, y) => -3f, out isolated);
        Check(isolated == null || !isolated.Wet[15], "v0.2.13 isolated inland pit stays dry");
        double lo = 1, hi = 0;
        for (int t = 0; t < 2500; t += 10) { double c = CalmWind.CalmCycle01(dir, t); lo = Math.Min(lo, c); hi = Math.Max(hi, c); }
        Check(lo < .25 && hi > .6, "v0.2.13 calm cycle reaches glassy trough and breeze");
        int gen = CalmWind.OverrideGen;
        CalmWind.SetOverride(CalmWind.CalmPresetU10);
        Check(CalmWind.OverrideGen == gen + 1 && Math.Abs(CalmWind.LakeWind(dir, 0, 1, double.NaN) - .3) < 1e-6,
            "v0.2.13 wind override applies 0.3 m/s and bumps generation");
        Check(Math.Abs(CalmWind.OceanWind(dir, 0, 1, double.NaN) - .3) < 1e-6,
            "v0.2.13 override also controls non-manifest ocean wind");
        CalmWind.ClearOverride();
        var stormBelt = new Vector3D(Math.Cos(50 * Math.PI / 180), Math.Sin(50 * Math.PI / 180), 0);
        Check(CalmWind.OceanWind(stormBelt, 500, 1, double.NaN) >= 21,
            "v0.2.13 ocean wind retains 50-degree storm belt");
        double stillLake = double.MaxValue, stormLake = 0, stillSea = double.MaxValue;
        for (int t = 0; t < 2500; t += 10)
        {
            stillLake = Math.Min(stillLake, CalmWind.LakeWind(dir, t, 1, double.NaN));
            stormLake = Math.Max(stormLake, CalmWind.LakeWind(dir, t, 1.8, double.NaN));
            stillSea = Math.Min(stillSea, CalmWind.OceanWind(dir, t, 1, double.NaN));
        }
        Check(stillLake <= .5 && stormLake > 6 && stillSea < CalmWind.OceanWind(dir, 0, 2, double.NaN),
            "v0.2.13 clear lake and ocean calm while storms drive lake waves");

        // v0.2.13 hotfix: custom /water ocean <ratio> on a manifest planet inland (outside baked OceanNear mask)
        var inlandMan = new Manifest
        {
            SeaOwner = 1, SeaRadius = 71780.0,
            MaskW = 8, MaskH = 8, Mask = new byte[8 * 8],
            LakeW = 8, LakeH = 8, LakeIds = new ushort[8 * 8],
            Lakes = new Manifest.Lake[0], LakeOwner = new byte[0]
        };
        inlandMan.Mask[0] = 1; // north pole only; equator/south pole is dry in baked manifest mask
        var eqDir = Vector3D.UnitX;
        Check(SheetLakes.HasCustomSeaLevel(inlandMan, 717.8) && !SheetLakes.HasCustomSeaLevel(inlandMan, 0.0),
            "v0.2.13 HasCustomSeaLevel detects shifted /water ocean on sea-manifest planet");
        Check(SheetLakes.ShouldSkipPrimeSavedOcean(true, inlandMan, eqDir)
            && !SheetLakes.ShouldSkipPrimeSavedOcean(true, inlandMan, eqDir, 717.8),
            "v0.2.13 PrimeSavedOcean runs inland when /water ocean shifts sea level above manifest");
        var stockInland = SheetLakes.ScanBodies(inlandMan, eqDir, 71780.0, skipSea: false, customSea: false);
        var customInland = SheetLakes.ScanBodies(inlandMan, eqDir, 71780.0, skipSea: false, customSea: true);
        Check(!stockInland.Any(w => w.Body == -1) && customInland.Any(w => w.Body == -1),
            "v0.2.13 ScanBodies emits Body=-1 inland under custom /water ocean while stock manifest stays masked");
        var inlandOcean = SheetLakes.BuildOceanTile(new TangentGrid(eqDir, 71780.0, 32.0, 8), d => 72000.0, 72497.8);
        Check(inlandOcean.WetCells == 64 && inlandOcean.MaxDepth > 490f,
            "v0.2.13 unmasked BuildOceanTile floods inland terrain below raised /water ocean level");

        // v0.2.13 fix: drowned lakes below active sea level & submerged lower bodies must never draw sky reflections underwater
        double activeSea = SheetLakes.ActiveSeaLevel(inlandMan, 1.0, 717.8);
        Check(Math.Abs(activeSea - 72497.8) < 1e-4
            && SheetLakes.IsLakeSubmergedUnderSea(72456.4, activeSea)
            && !SheetLakes.IsLakeSubmergedUnderSea(72651.8, activeSea),
            "v0.2.13 ActiveSeaLevel/IsLakeSubmergedUnderSea classifies drowned vs highland lakes");
        var mixedMan = new Manifest
        {
            SeaOwner = 1, SeaRadius = 71780.0,
            MaskW = 8, MaskH = 8, Mask = new byte[8 * 8],
            LakeW = 8, LakeH = 8, LakeIds = new ushort[8 * 8],
            Lakes = new[]
            {
                new Manifest.Lake { Level = 71700.0, Area = 2e6 }, // drowned below active sea
                new Manifest.Lake { Level = 72000.0, Area = 2e6 }, // highland above active sea
            },
            LakeOwner = new byte[] { 1, 1 }
        };
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                mixedMan.LakeIds[y * 8 + x] = (ushort)(x < 4 ? 1 : 2);
        var filteredScan = SheetLakes.ScanBodies(mixedMan, Vector3D.UnitY, 71780.0, false, true, activeSea, 1.0, 717.8);
        Check(!filteredScan.Any(w => w.Body == 0) && filteredScan.Any(w => w.Body == 1),
            "v0.2.13 ScanBodies skips drowned manifest lakes while preserving highland lakes");
        var underSeaFrame = new GpuFrame { EyeDepth = 4.0f };
        var seaBody = new GpuBody { Id = 0f, Level = 72497.8, Name = "the sea", EyeDepth = 4.0f };
        var drownedBody = new GpuBody { Id = 44f, Level = 72456.4, Name = "lake 19250", EyeDepth = -1e6f };
        var highlandBody = new GpuBody { Id = 60f, Level = 72651.8, Name = "lake 19400", EyeDepth = -1e6f };
        Check(!GpuWater.ShouldSkipBody(underSeaFrame, seaBody, 72497.8, 72497.8)
            && GpuWater.ShouldSkipBody(underSeaFrame, drownedBody, 72497.8, 72497.8)
            && !GpuWater.ShouldSkipBody(underSeaFrame, highlandBody, 72497.8, 72497.8),
            "v0.2.13 GpuWater.ShouldSkipBody skips drowned lakes under sea while keeping active sea and highland lakes");
        var underHighlandFrame = new GpuFrame { EyeDepth = 3.5f };
        var seaBelowHighland = new GpuBody { Id = 0f, Level = 72497.8, Name = "the sea", EyeDepth = -1e6f };
        var aboveFrame = new GpuFrame { EyeDepth = -5.0f };
        Check(GpuWater.ShouldSkipBody(underHighlandFrame, seaBelowHighland, 72497.8, 72651.8)
            && !GpuWater.ShouldSkipBody(aboveFrame, seaBelowHighland, 72497.8, double.NaN)
            && GpuWater.ShouldSkipBody(aboveFrame, drownedBody, 72497.8, double.NaN),
            "v0.2.13 GpuWater.ShouldSkipBody hides lower bodies when submerged in highland lake and hides drowned lakes from above");
    }

    static int Main(string[] args)
    {
        if (args != null && args.Contains("--v0216"))
        {
            string seBinFast = @"z:\steam\steamapps\common\SpaceEngineers\Bin64";
            ResolveEventHandler rFast = (s, e) =>
            {
                string name = new System.Reflection.AssemblyName(e.Name).Name + ".dll";
                string candidate = Path.Combine(seBinFast, name);
                return File.Exists(candidate) ? System.Reflection.Assembly.LoadFrom(candidate) : null;
            };
            AppDomain.CurrentDomain.AssemblyResolve += rFast;
            try { RunV0216SavedTerrainChecks(); }
            finally { AppDomain.CurrentDomain.AssemblyResolve -= rFast; }
            Console.WriteLine(_fail == 0 ? "Wave15Check --v0216: all passed" : "Wave15Check --v0216: " + _fail + " FAILED");
            return _fail == 0 ? 0 : 1;
        }
        Wave15ShaderChecks.CompileVariants(Check);
        CheckV0213VoxelAndWind();
        Console.WriteLine("Wave15Check: FFT hold, fetch floor, spectral bed, sliding strip");
        PerfRegressions();
        CheckV0227();
        FftSeaDrive.Hold = true;
        var wet = new WaterLake { Body = -1, Name = "sea wet" };
        var rebuilt = new WaterLake { Body = -1, Name = "sea rebuilt" };
        var drySheet = new SheetLake { WetCells = 0 };
        var dry = new WaterLake { Body = -1, Name = "sea dry", Sheet = drySheet };
        var pond = new WaterLake { Body = 4, Name = "pond" };
        var field = new FftField();
        field.Owner = wet;
        field.Time = 1;
        field.L[0] = field.L[1] = field.L[2] = 128f;
        field.LambdaMin[0] = field.LambdaMin[1] = field.LambdaMin[2] = 1f;
        field.Rms = 0.4f;
        var prev = new FftField();
        prev.Time = 0;
        prev.L[0] = prev.L[1] = prev.L[2] = 128f;
        var pair = new FftSea.Pair { Prev = prev, Cur = field };
        FftSeaDrive.Use(pair);
        Check(ReferenceEquals(FftSeaDrive.For(wet), pair), "For returns the field owned by this sea");
        Check(ReferenceEquals(FftSeaDrive.For(rebuilt), pair), "a new sea lake keeps the published sea pair across a tile rebuild");
        Check(FftSeaDrive.For(pond) == null, "a lake does not inherit the sea pair");
        wet.Liquid = Liquids.WaterKind;
        wet.Waves = WaveSpectrum.Build(5, SheetLakes.SeaFetch, 9.81, 0, 1);
        var manLake = new WaterLake { Body = 2, Name = "manifest lake", Liquid = Liquids.WaterKind, Waves = WaveSpectrum.Build(5, 400, 9.81, 0, 3) };
        float manScale;
        Check(ReferenceEquals(FftSeaDrive.ForShared(manLake, out manScale), pair), "ForShared returns the sea pair for a same-planet water lake");
        var customOcean = new WaterLake { Body = -2, Name = "ocean 1", Liquid = Liquids.WaterKind, Waves = WaveSpectrum.Build(6, SheetLakes.SeaFetch, 9.81, 0, 11) };
        float customScale;
        Check(ReferenceEquals(FftSeaDrive.ForShared(customOcean, out customScale), pair) && customScale > 0,
            "v0.2.13 non-manifest ocean shares sea FFT field");
        Check(GpuWater.OpticFor(null, -2, "ocean 1", Vector3D.UnitX) > 0,
            "v0.2.13 non-manifest ocean receives water optics");
        Check(manScale >= 0.05f && manScale <= 1.35f, "ForShared scale is proportional within 0.05..1.35");
        var calmPond = new WaterLake { Body = 3, Name = "calm puddle", Liquid = Liquids.WaterKind, Waves = WaveSpectrum.Build(0.2, 20, 9.81, 0, 4) };
        Check(GpuWater.OpticFor(null, 101, "ice lake 101", Vector3D.UnitX) >= 0,
            "v0.2.13 ice lake carries explicit glacial optics");
        float calmScale;
        Check(FftSeaDrive.ForShared(calmPond, out calmScale) == null, "ForShared skips tiny calm pond (<0.05 ratio) instead of forcing large ocean waves");
        Check(FftSeaDrive.For(pond) == null, "For(pond) still returns null after ForShared");
        float pondScale;
        Check(FftSeaDrive.ForShared(pond, out pondScale) == null, "ForShared without Waves still returns null");
        var dryField = new FftField();
        dryField.Owner = dry;
        dryField.Time = 3;
        dryField.L[0] = dryField.L[1] = dryField.L[2] = 8f;
        FftSeaDrive.Use(new FftSea.Pair { Cur = dryField, Prev = dryField });
        Check(ReferenceEquals(FftSeaDrive.For(dry), pair), "a dry sea tile keeps the last wet sea field");
        Check(ReferenceEquals(FftSeaDrive.For(rebuilt), pair), "a wet sea still does not take the dry field");

        Check(WaveSpectrum.RejectSeaFetch(-1, 0, 100000), "WetCells 0 rejects a sea fetch");
        Check(WaveSpectrum.RejectSeaFetch(-2, 40, 18), "fetch under 200 m rejects a sea fetch");
        Check(!WaveSpectrum.RejectSeaFetch(-1, 80, 100000), "a wet open-sea fetch is kept");
        Check(!WaveSpectrum.RejectSeaFetch(3, 0, 12), "a lake is not held to the sea floor");
        double held = WaveSpectrum.HoldSeaFetch(-2, 0, 18, SheetLakes.SeaFetch, double.NaN);
        Check(held == SheetLakes.SeaFetch, "a dry boot tile holds the manifest sea fetch, not 18 m");
        var tiny = WaveSpectrum.Build(5, 18, 9.81, 0, 1);
        var open = WaveSpectrum.Build(5, SheetLakes.SeaFetch, 9.81, 0, 1);
        Check(tiny.Hs < 0.05 && open.Hs > 0.2, "18 m fetch collapses Hs; the held sea fetch does not (" + tiny.Hs.ToString("0.000") + " vs " + open.Hs.ToString("0.000") + ")");

        float nv = 1f;
        float path = 0.5f / Math.Max(nv, 0.15f);
        var shallow = Transmit(0.5f, path);
        Check(shallow.X > 0.60f && shallow.Y > 0.60f && shallow.Z > 0.60f, "0.5 m nadir transmission stays above 60% (" + shallow.X.ToString("0.00") + ")");
        var deep = Transmit(15f, 15f / Math.Max(nv, 0.15f));
        Check(deep.X < deep.Z && deep.X < 0.05f && deep.Z > deep.Y, "15 m extinguishes red before blue (" + deep.X.ToString("0.000") + " / " + deep.Y.ToString("0.000") + " / " + deep.Z.ToString("0.000") + ")");

        string hlsl = args.Length > 0 ? args[0] : "";
        if (hlsl.Length == 0 || !File.Exists(hlsl))
        {
            foreach (var hpath in new[] {
                Path.GetFullPath(Path.Combine("water", "shaders", "BillboardWater.hlsli")),
                Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "shaders", "BillboardWater.hlsli")),
                Path.GetFullPath(Path.Combine("..", "..", "shaders", "BillboardWater.hlsli")),
                Path.GetFullPath(Path.Combine("..", "..", "..", "shaders", "BillboardWater.hlsli")) })
                if (File.Exists(hpath)) { hlsl = hpath; break; }
        }
        Check(File.Exists(hlsl), "shader file " + hlsl);
        string src = File.Exists(hlsl) ? File.ReadAllText(hlsl) : "";
        Check(src.Contains("HW_FLOOR = 0.0") && src.Contains("HW_MURK = 1.0") && src.Contains("HW_COLUMN = 1.65") && src.Contains("HW_TINT = 1.0"), "water floor is clear and methane keeps the 1.65 column");
        Check(src.Contains("HW_SIG_COAST = float3(0.45, 0.12, 0.08)") && src.Contains("HW_SIG_DEEP = float3(0.40, 0.06, 0.02)"), "shader spectral extinction matches the coast-to-deep pair");
        Check(src.Contains("float viewPath = thickM;") && src.Contains("zM < 24.0") && src.Contains("smoothstep(20.0, 24.0, zM)"), "SOFT_PARTICLE path is not divided by nv, and scene copy stops by 24 m");
        Check(src.Contains("HW_FLOOR_CH4 = 0.45") && src.Contains("HW_FLOOR_BLOOM = 0.55"), "methane and bloom floors stay locked");
        Check(src.Contains("float longDamp = lerp(1.0, 1.0 - smoothstep(1.8, 5.0, lambda), lakeCalm)")
            && src.Contains("float2 gs = vis * longDamp * (s * cp / fold) * d")
            && src.Contains("float minMip = lerp(0.0, lerp(1.25, 2.0, rainVis), lakeQuiet)")
            && src.Contains("mipped ? max(rough * 3.0, minMip) : 0.0")
            && src.Contains("farSlopeVis *= 1.0 - 0.55 * saturate(rain * 2.5) * (1.0 - calm01)"),
            "calm inland long-wave damping, rainy far slope and SkyCloudOcta mip floor remain in the compiled shader");

        int full = GpuSurf.N * GpuSurf.N;
        Check(GpuSurfDrive.SlideSamples(GpuSurfDrive.Strip, 0) == 16384, "a 64-cell slide is 16384 new samples");
        var saved = GpuWakeDepth.Ground;
        var grid = new TangentGrid(Vector3D.Up, 1000, 2, 8);
        int reads = 0;
        GpuWakeDepth.Ground = (c, d) =>
        {
            reads++;
            var uv = grid.UV(d);
            return 800.0 + 0.02 * uv.X * grid.Cell + 2.5 * Math.Sin(uv.Y * 0.11);
        };
        GpuSurfDrive.Reset();
        GpuSurfDrive.Inline = true;
        GpuSurfDrive.Off = false;
        var lake = new WaterLake { Sheet = new SheetLake { Grid = grid }, Centre = Vector3D.Zero, Body = -1 };
        GpuSurfDrive.Tick(lake, "sea", 1000, 0, 0);
        Check(!GpuSurfDrive.OceanSolverEnabled && reads == 0 && GpuSurfDrive.Published == null,
            "the default ocean solver does not sample or publish a shore window");
        GpuSurfDrive.OceanSolverEnabled = true;
        GpuSurfDrive.Tick(lake, "sea", 1000, 0, 0);
        var first = GpuSurfDrive.Published;
        int firstReads = reads;
        reads = 0;
        GpuSurfDrive.Tick(lake, "sea", 1000, 128, 0);
        var second = GpuSurfDrive.Published;
        GpuWakeDepth.Ground = saved;
        Check(first != null && second != null && firstReads == full && reads <= full / 4 && second.Samples <= full / 4, "Tick recenter reuses at least 75% (" + reads + " reads)");
        int bad = 0;
        if (second != null)
        {
            for (int jj = 0; jj < GpuSurf.N; jj++)
                for (int ii = 0; ii < GpuSurf.N; ii++)
                {
                    double x = (second.Ci + ii + 0.5) * GpuSurfDrive.Dx, y = (second.Cj + jj + 0.5) * GpuSurfDrive.Dx;
                    var uv = grid.UV(grid.Dir(x / grid.Cell, y / grid.Cell));
                    float expect = (float)(800.0 + 0.02 * uv.X * grid.Cell + 2.5 * Math.Sin(uv.Y * 0.11) - 1000.0);
                    if (Math.Abs(second.Bed[ii + GpuSurf.N * jj] - expect) > 1e-3f) bad++;
                }
        }
        Check(bad == 0 && second != null && first != null && second.Ci - first.Ci == GpuSurfDrive.Strip, "recentered bed matches the analytic slope+sine and shifts one strip (bad " + bad + ")");

        GpuSurfDrive.Reset();
        GpuSurfDrive.Inline = true;
        GpuSurfDrive.Off = false;
        GpuWakeDepth.Ground = (c, d) => { reads++; var uv = grid.UV(d); return 800.0 + 0.02 * uv.X * grid.Cell + 2.5 * Math.Sin(uv.Y * 0.11); };
        GpuSurfDrive.Tick(lake, "walk", 1000, 0, 0);
        reads = 0;
        GpuSurfDrive.Tick(lake, "walk", 1000, 2, 0);
        GpuSurfDrive.Tick(lake, "walk", 1000, 20, 0);
        GpuSurfDrive.Tick(lake, "walk", 1000, 100, 0);
        Check(reads == 0, "walking 2 m, 20 m and 100 m does not rebuild the bed (" + reads + " reads)");
        int steps = 0, worst = 0, jumpBad = 0;
        GpuSurfDrive.Window caught = GpuSurfDrive.Published;
        for (int step = 0; step < 8; step++)
        {
            reads = 0;
            GpuSurfDrive.Tick(lake, "walk", 1000, 300, 0);
            caught = GpuSurfDrive.Published;
            if (reads == 0) break;
            if (reads > worst) worst = reads;
            if (reads > full / 4) jumpBad++;
            steps++;
            if (caught != null)
            {
                for (int jj = 0; jj < GpuSurf.N; jj++)
                    for (int ii = 0; ii < GpuSurf.N; ii++)
                    {
                        double x = (caught.Ci + ii + 0.5) * GpuSurfDrive.Dx, y = (caught.Cj + jj + 0.5) * GpuSurfDrive.Dx;
                        var uv = grid.UV(grid.Dir(x / grid.Cell, y / grid.Cell));
                        float expect = (float)(800.0 + 0.02 * uv.X * grid.Cell + 2.5 * Math.Sin(uv.Y * 0.11) - 1000.0);
                        if (Math.Abs(caught.Bed[ii + GpuSurf.N * jj] - expect) > 1e-3f) jumpBad++;
                    }
            }
        }
        reads = 0;
        GpuSurfDrive.Tick(lake, "walk", 1000, 320, 0);
        GpuWakeDepth.Ground = saved;
        Check(steps >= 1 && steps <= 4 && worst <= full / 4 && jumpBad == 0 && reads == 0, "a +300 m jump catches up in strips then a 20 m walk is quiet (steps " + steps + ", worst " + worst + ", walk " + reads + ", bad " + jumpBad + ")");
        GpuSurfDrive.OceanSolverEnabled = false;
        GpuSurfDrive.Reset();

        var cb = new float[GpuData.CbFloats];
        var frame = new GpuFrame { Time = 1f };
        var body = new GpuBody { Fft = pair, FftCamX = 10, FftCamY = 10, FftHold = true, FftFrac = 0.25f };
        GpuData.FillCb(cb, frame, body, Vector3D.Zero, 3, 1, 1, 0, pair, 0.25f, true, true);
        int ro = 40 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets * 4 + 4;
        Check(cb[ro + 28] == 1f && Math.Abs(cb[ro + 29] - 0.25f) < 1e-5f && cb[ro + 30] == 0f, "a held sea field keeps HW_FftT.x = 1 and freezes Frac");
        GpuData.FillCb(cb, frame, body, Vector3D.Zero, 3, 1, 1, 0, pair, 0.5f, false, false);
        Check(cb[ro + 28] == 0f, "failed pin with no held texture sets HW_FftT.x = 0 (FFT off, no b.Fft fallback)");
        frame.Time = 2f;
        GpuData.FillCb(cb, frame, body, Vector3D.Zero, 3, 1, 1, 0, pair, 0.25f, true, false);
        Check(cb[ro + 28] == 1f && Math.Abs(cb[ro + 30] - 1f) < 1e-5f, "live FFT FillCb uses selected pair, not a rejected b.Fft hold");
        Check(Math.Abs(cb[ro + 45] + 1e6f) < 1f, "missing EyeDepth is sent as an out-of-band sentinel, not 0");
        body.FftScale = 0.8f;
        GpuData.FillCb(cb, frame, body, Vector3D.Zero, 3, 1, 1, 0, pair, 0.25f, true, true);
        Check(Math.Abs(cb[ro + 49] - 0.8f) < 1e-5f, "HW_MouthN.y packs FftScale with no cbuffer size change");
        Vector4 rainBd0, rainBd1; float rainPh; float rainFlow;
        GpuData.FarCodes(Vector3D.Up, 5, Liquids.WaterKind, 0, out rainBd0, out rainBd1, out rainPh, 15);
        Check(Look.DecodeRain(rainBd1.Y, out rainFlow) == 15, "FarCodes packs rain level 15 on liquid water");
        GpuData.FarCodes(Vector3D.Up, 5, Liquids.MethaneKind, 0, out rainBd0, out rainBd1, out rainPh, 15);
        Check(Look.DecodeRain(rainBd1.Y, out rainFlow) == 0, "FarCodes methane rejects rain");
        Check(Math.Abs(SheetLakes.BodyFetch(new Manifest { Lakes = new Manifest.Lake[0] }, -1, 1.0) - SheetLakes.SeaFetch) < 1e-6, "manifest sea BodyFetch is 100 km");
        var lakeMan = new Manifest { Lakes = new[] { new Manifest.Lake { Area = 90000 } } };
        Check(Math.Abs(SheetLakes.BodyFetch(lakeMan, 0, 2.0) - Math.Sqrt(90000) * 2.0) < 1e-6, "manifest lake BodyFetch is sqrt(Area)*k");

        field.Stamp = 11; prev.Stamp = 10;
        pair.StampA = 10; pair.StampB = 11;
        FftSeaDrive.TestBeginWrite(field);
        Check(!FftSeaDrive.TryPinRender(prev, field, 10, 11), "TryPinRender rejects the slot while it is being written");
        FftSeaDrive.UnpinRender();
        FftSeaDrive.TestPublishUnlock(pair, field);
        Check(!FftSeaDrive.WritingBusy, "publish clears _writing before the worker sleep");
        System.Threading.Thread.Sleep(1);
        Check(FftSeaDrive.TryPinRender(prev, field, 10, 11), "TryPinRender succeeds on the published pair while the worker would be sleeping");
        FftSeaDrive.UnpinRender();

        {
            var jobSheet = new SheetLake { WetCells = 80 };
            var jobLake = new WaterLake { Body = -1, Name = "worker-pin", Sheet = jobSheet, Waves = WaveSpectrum.Build(5, 100000, 9.81, 0, 1) };
            var ready = new ManualResetEvent(false);
            var go = new ManualResetEvent(false);
            FftSeaDrive.OnBeforePacingSleep = delegate
            {
                ready.Set();
                go.WaitOne(8000);
            };
            FftSeaDrive.Hold = false;
            WaterBody.Time = 1.0;
            FftSeaDrive.BeginFrame();
            FftSeaDrive.Consider(jobLake, Vector3D.Zero);
            FftSeaDrive.EndFrame();
            bool hit = ready.WaitOne(45000);
            var live = FftSeaDrive.For(jobLake);
            bool pinned = false;
            if (hit && live != null && live.Cur != null)
            {
                long sa = live.StampA != 0 ? live.StampA : (live.Prev != null ? live.Prev.Stamp : 0);
                long sb = live.StampB != 0 ? live.StampB : live.Cur.Stamp;
                pinned = FftSeaDrive.TryPinRender(live.Prev, live.Cur, sa, sb);
                FftSeaDrive.UnpinRender();
            }
            go.Set();
            FftSeaDrive.OnBeforePacingSleep = null;
            FftSeaDrive.Hold = true;
            FftSeaDrive.Stop();
            Check(hit && pinned && !FftSeaDrive.WritingBusy, "real worker TryPinRender succeeds while parked in OnBeforePacingSleep");
        }

        GpuData.ResetLiveFrac();
        GpuData.TestMono = 1.0;
        pair.Prev.Time = 0; pair.Cur.Time = 1.0 / 30.0;
        float lastF = -1;
        bool advancing = true;
        for (int i = 0; i < 3; i++)
        {
            GpuData.TestMono = 1.0 + i / 60.0;
            float fr = GpuData.LiveFftFrac(pair, 0);
            if (i > 0 && fr <= lastF + 1e-6f) advancing = false;
            lastF = fr;
        }
        Check(advancing && lastF > 0.04f && lastF <= 1f + 1e-5f, "repeated sim timestamps still advance Frac (" + lastF.ToString("0.000") + ")");

        GpuData.ResetLiveFrac();
        GpuData.TestMono = 10.0;
        pair.Prev.Time = 0; pair.Cur.Time = 1.0 / 30.0;
        pair.StampA = 10; pair.StampB = 11;
        float mid = GpuData.LiveFftFrac(pair, 1.0 / 60.0);
        var next = new FftField { Stamp = 12, Time = 2.0 / 30.0, Owner = field.Owner };
        var rolled = new FftSea.Pair { Prev = pair.Cur, Cur = next, StampA = 11, StampB = 12 };
        GpuData.TestMono = 10.0 + 1.0 / 60.0;
        float after = GpuData.LiveFftFrac(rolled, 2.0 / 60.0);
        GpuData.TestMono = 10.0 + 2.0 / 60.0;
        float after1 = GpuData.LiveFftFrac(rolled, 3.0 / 60.0);
        Check(after >= 0f && after1 + 1e-6f >= after && after1 <= 2f, "pair rollover does not reverse Frac (" + mid.ToString("0.000") + " -> " + after.ToString("0.000") + " -> " + after1.ToString("0.000") + ")");

        // Ring reuse across rollover: while _showPair holds two real Ring slots until _presentT catches up, TakeFree never recycles them;
        // failed handoff (incoming busy/torn) preserves the existing display lease, and successful handoff frees the old slot.
        {
            FftSeaDrive.EndSession();
            GpuData.ResetLiveFrac();
            var r0 = FftSeaDrive.TestRingSlot(0);
            var r1 = FftSeaDrive.TestRingSlot(1);
            var r2 = FftSeaDrive.TestRingSlot(2);
            r0.Stamp = 101; r0.Time = 0.0; r0.Owner = field.Owner;
            r1.Stamp = 102; r1.Time = 0.033; r1.Owner = field.Owner;
            r2.Stamp = 103; r2.Time = 0.066; r2.Owner = field.Owner;
            var pOld = new FftSea.Pair { Prev = r0, Cur = r1, StampA = 101, StampB = 102 };
            var pNew = new FftSea.Pair { Prev = r1, Cur = r2, StampA = 102, StampB = 103 };
            GpuData.TestMono = 20.0;
            GpuData.TickPresent(0.010);
            var sel0 = GpuData.SelectDrawPair(pOld, 101, 102);
            GpuData.TestMono = 20.008;
            GpuData.TickPresent(0.010);
            var sel1 = GpuData.SelectDrawPair(pNew, 102, 103); // still < 0.033 -> keeps pOld leased
            bool recycled = false;
            for (int k = 0; k < FftSeaDrive.RingSlots * 2; k++)
            {
                var taken = FftSeaDrive.TestTakeFreeAndClear(pNew);
                if (ReferenceEquals(taken, r0) || ReferenceEquals(taken, r1)) recycled = true;
            }
            // Interleaving: even when _presentT >= 0.033, if incoming is currently _writing, old lease is preserved (not dropped).
            GpuData.TestMono = 20.040;
            GpuData.TickPresent(0.040);
            FftSeaDrive.TestBeginWrite(r2);
            var selBusy = GpuData.SelectDrawPair(pNew, 102, 103);
            bool stillProtected = !ReferenceEquals(FftSeaDrive.TestTakeFreeAndClear(pNew), r0);
            FftSeaDrive.TestPublishUnlock(pNew, r2);
            var sel2 = GpuData.SelectDrawPair(pNew, 102, 103); // now succeeds atomically while pinned and frees r0
            bool r0Freed = false;
            for (int k = 0; k < FftSeaDrive.RingSlots * 2; k++)
                if (ReferenceEquals(FftSeaDrive.TestTakeFreeAndClear(pNew), r0)) r0Freed = true;
            GpuData.ResetLiveFrac();
            Check(ReferenceEquals(sel0, pOld) && ReferenceEquals(sel1, pOld) && !recycled
                && ReferenceEquals(selBusy, pOld) && stillProtected && ReferenceEquals(sel2, pNew) && r0Freed,
                "rollover display lease protects _showPair ring slots across busy interleaving until handoff then frees old slot");
        }

        GpuData.ResetLiveFrac();
        GpuData.TestMono = 40.0;
        pair.Prev.Time = 0; pair.Cur.Time = 1.0 / 30.0; pair.StampA = 10; pair.StampB = 11;
        float dF0 = GpuData.LiveFftFrac(pair, 0.01);
        double shown0 = ShownTime(GpuData.ShownPair, dF0);
        GpuData.TestMono = 40.0 + 1.0 / 120.0;
        float dF1 = GpuData.LiveFftFrac(rolled, 1.0);
        double shown1 = ShownTime(GpuData.ShownPair, dF1);
        bool keptOld = GpuData.ShownPair != null && GpuData.ShownPair.StampB == 11;
        GpuData.TestMono = 40.0 + 1.0 / 30.0;
        float dF2 = GpuData.LiveFftFrac(rolled, 1.0);
        double shown2 = ShownTime(GpuData.ShownPair, dF2);
        Check(keptOld && shown1 + 1e-9 >= shown0 && shown1 < rolled.Prev.Time - 1e-6 && shown2 + 1e-9 >= shown1,
            "displayedT advances with no backward jump and no forward snap across pair rollover (" + shown0.ToString("0.000") + " -> " + shown1.ToString("0.000") + " -> " + shown2.ToString("0.000") + ")");

        GpuData.ResetLiveFrac();
        GpuData.TestMono = 30.0;
        pair.Prev.Time = 0; pair.Cur.Time = 1.0 / 30.0; pair.StampA = 10; pair.StampB = 11;
        GpuData.LiveFftFrac(pair, 0.01);
        double p0 = GpuData.PresentT;
        GpuData.TestMono = 30.0 + 1.0 / 60.0;
        GpuData.LiveFftFrac(rolled, 0.02);
        double p1 = GpuData.PresentT;
        GpuData.TestMono = 30.0 + 2.0 / 60.0;
        GpuData.LiveFftFrac(rolled, 0.0);
        double p2 = GpuData.PresentT;
        Check(p1 + 1e-12 >= p0 && p2 + 1e-12 >= p1, "absolute _presentT is monotonic across rollover, repeated sim, and falling sim jitter (" + p0.ToString("0.000") + " -> " + p1.ToString("0.000") + " -> " + p2.ToString("0.000") + ")");

        GpuData.ResetLiveFrac();
        GpuData.TestMono = 20.0;
        pair.Prev.Time = 0; pair.Cur.Time = 1.0 / 30.0; pair.StampA = 10; pair.StampB = 11;
        float late0 = GpuData.LiveFftFrac(pair, 1.0 / 30.0);
        GpuData.TestMono = 20.5;
        float late1 = GpuData.LiveFftFrac(pair, 1.0 / 30.0);
        Check(late1 >= late0 - 1e-5f && late1 <= 2f + 1e-5f, "a late build holds Frac without a reverse snap (" + late0.ToString("0.000") + " -> " + late1.ToString("0.000") + ")");

        int n = 16;
        var foam = new float[n * n];
        var scratch = new float[n * n];
        foam[5 + n * 5] = 1f;
        FftSea.SmoothFoam3(foam, scratch, n);
        bool isolated = foam[5 + n * 5] > 0.99f && foam[4 + n * 5] < 1e-4f && foam[6 + n * 5] < 1e-4f;
        Check(!isolated && foam[5 + n * 5] < 1f && foam[4 + n * 5] > 0 && foam[5 + n * 4] > 0, "separable foam blur removes a 1-texel spike");
        Check(FftSea.BreakAmount(1, 0.5) == 0 && FftSea.BreakAmount(0.4, 0.5) == 1 && FftSea.BreakAmount(0.47, 0.5) > 0 && FftSea.BreakAmount(0.47, 0.5) < 1, "breaking foam is a fractional ramp, not a hard cell");

        string gpuSrc = "";
        foreach (var gpath in new[] {
            Path.GetFullPath(Path.Combine("water", "src", "Water", "GpuShader.cs")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src", "Water", "GpuShader.cs")),
            Path.GetFullPath(Path.Combine("..", "..", "src", "Water", "GpuShader.cs")),
            Path.GetFullPath(Path.Combine("..", "..", "..", "src", "Water", "GpuShader.cs")) })
            if (File.Exists(gpath)) { gpuSrc = File.ReadAllText(gpath); break; }
        Check(gpuSrc.Contains("0.5 / N"), "HW_FftLeanAt centers UVs on the texel");

        HopelessWorlds.UnderwaterState.Clear();
        Check(HopelessWorlds.UnderwaterState.Peek()[0] == 0, "unload zeros the underwater timestamp");
        var hue = new Vector3(0.07f, 0.4f, 1f);
        var sig = HopelessWorlds.UnderwaterState.OrdinarySigma(0.5);
        HopelessWorlds.UnderwaterState.Publish(0.2, 2.0 * 0.4, 60000, 44, hue, sig);
        var u = AppDomain.CurrentDomain.GetData(HopelessWorlds.UnderwaterState.Key) as double[];
        Check(u != null && u.Length == 12 && u[0] > 0 && Math.Abs(u[1] - 0.2) < 1e-9 && u[2] == 0.8 && u[3] > 0 && u[3] < 1 && u[5] == 44, "HopelessWorlds.Underwater/1 is a live double[12]");
        Check(Math.Abs(sig.X - 0.45f) < 0.02f && sig.Z > sig.Y * 0.4f, "shallow ordinary sigma is coastal (red drops first, turquoise remains)");
        var deepSig = HopelessWorlds.UnderwaterState.OrdinarySigma(80);
        Check(Math.Abs(deepSig.X - 0.40f) < 1e-4f && Math.Abs(deepSig.Z - 0.02f) < 1e-4f, "deep ordinary sigma is Jerlov deep");
        Vector3 packHue, packSig;
        WaterOptics.CoastalDeep(WaterOptics.Of(WaterOptics.Default), 80, out packHue, out packSig);
        Check(Math.Abs(packSig.X - 0.40f) < 1e-4f && packHue.LengthSquared() > 0, "CoastalDeep packs hue+sigma from one helper");
        object oldSky = AppDomain.CurrentDomain.GetData(HopelessWorlds.UnderwaterState.SkyKey);
        try
        {
            double cloud, fog, sunVis;
            AppDomain.CurrentDomain.SetData(HopelessWorlds.UnderwaterState.SkyKey, new double[] { double.NaN, 0.9, 0.9, 0.1 });
            HopelessWorlds.UnderwaterState.ReadSky(out cloud, out fog, out sunVis);
            Check(sunVis == 1 && cloud == 0, "SkyState NaN timestamp is rejected");
            AppDomain.CurrentDomain.SetData(HopelessWorlds.UnderwaterState.SkyKey, new double[] { 1e12, 0.9, 0.9, 0.1 });
            HopelessWorlds.UnderwaterState.ReadSky(out cloud, out fog, out sunVis);
            Check(sunVis == 1, "SkyState future/negative age is rejected");
        }
        finally { AppDomain.CurrentDomain.SetData(HopelessWorlds.UnderwaterState.SkyKey, oldSky); }

        var opticFr = new GpuFrame();
        GpuWater.PackOpticSky(opticFr);
        Check(opticFr.AtmoStrength == 0f && opticFr.CloudCov == 0f, "no planet and no SkyState packs vacuum optic (cloud 0, atmo 0)");
        object skySlot = AppDomain.CurrentDomain.GetData(HopelessWorlds.UnderwaterState.SkyKey);
        try
        {
            double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            AppDomain.CurrentDomain.SetData(HopelessWorlds.UnderwaterState.SkyKey, new double[] { now, 0.41, 0.2, 0.8 });
            double cLive, fLive, sLive;
            Check(HopelessWorlds.UnderwaterState.TryReadSky(out cLive, out fLive, out sLive) && Math.Abs(cLive - 0.41) < 1e-9, "TryReadSky accepts a fresh SkyState cloud slot");
            var packed = new GpuFrame();
            GpuWater.PackOpticSky(packed);
            Check(Math.Abs(packed.CloudCov - 0.41f) < 1e-6f && packed.AtmoStrength == 0f, "HW_Optic.z follows live SkyState[1] even without a planet");
            var opticCb = new float[GpuData.CbFloats];
            packed.EyeDepth = 2.5f;
            packed.AtmoStrength = 1f;
            GpuData.FillCb(opticCb, packed, null, Vector3D.Zero, 0, 0, 0, 0);
            int opticRo = 40 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets * 4 + 4;
            Check(Math.Abs(opticCb[opticRo + 45] - 2.5f) < 1e-6f && Math.Abs(opticCb[opticRo + 46] - 0.41f) < 1e-6f && Math.Abs(opticCb[opticRo + 47] - 1f) < 1e-6f,
                "FillCb writes HW_Optic.yzw as eye depth, cloud coverage, atmoStrength");
        }
        finally { AppDomain.CurrentDomain.SetData(HopelessWorlds.UnderwaterState.SkyKey, skySlot); }

        string hlsli = "";
        foreach (var hpath in new[] {
            Path.GetFullPath(Path.Combine("water", "shaders", "BillboardWater.hlsli")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "shaders", "BillboardWater.hlsli")),
            Path.GetFullPath(Path.Combine("..", "..", "shaders", "BillboardWater.hlsli")),
            Path.GetFullPath(Path.Combine("..", "..", "..", "shaders", "BillboardWater.hlsli")) })
            if (File.Exists(hpath)) { hlsli = File.ReadAllText(hpath); break; }
        Check(hlsli.Contains("SampleIBL(Ts, 3.5") && hlsli.Contains("HW_SnellWindowSky") && !hlsli.Contains("SampleIBL(Ts, 1.0"),
            "Snell's window uses blurred IBL mip 3.5, not sharp nebula mip 1");
        int snellStart = hlsli.IndexOf("float3 HW_SnellWindowSky(", StringComparison.Ordinal);
        int snellEnd = snellStart < 0 ? -1 : hlsli.IndexOf("#ifdef SOFT_PARTICLE", snellStart, StringComparison.Ordinal);
        string snell = snellEnd > snellStart ? hlsli.Substring(snellStart, snellEnd - snellStart) : "";
        Check(snell.Contains("if (hasOcta > 0.5) return min(max(octa * saturate(frame_.Light.ambientSpecularFactor), 0.0), 10.0);")
            && snell.IndexOf("if (hasOcta > 0.5)", StringComparison.Ordinal) < snell.IndexOf("SampleIBL(Ts, 3.5", StringComparison.Ordinal)
            && !snell.Contains("octa * frame_.Light.ambientSpecularFactor")
            && snell.Contains("float3 procAtmoSky"),
            "t100 octa uses saturate(ambientSpecularFactor) across day and night (no 2.4x blowup); IBL/procedural sky stays fallback");
        int undersideStart = hlsli.IndexOf("float3 Tr = refract(-V, -Nr, HW_Ln);", StringComparison.Ordinal);
        int undersideEnd = undersideStart < 0 ? -1 : hlsli.IndexOf("return float4(rgb, alpha);", undersideStart, StringComparison.Ordinal);
        string underside = undersideEnd > undersideStart ? hlsli.Substring(undersideStart, undersideEnd - undersideStart) : "";
        Match skyBlend = Regex.Match(underside, @"if\s*\(skyBehind\)\s*\{(?<sky>[^{}]*)\}\s*else\s*\{");
        string opaque = skyBlend.Groups["sky"].Value;
        Check(underside.Contains("float3 sky = 0, sunGlint = 0, moonGlint = 0;")
            && underside.Contains("sky = HW_SnellWindowSky(Tr, Ts, L, up);")
            && underside.Contains("float tirWeight = lerp(1.0, F, transW);")
            && opaque.Contains("rgb = tirWeight * lit + (1.0 - tirWeight) * sky + sunGlint;")
            && opaque.Contains("alpha = 1.0;")
            && Regex.IsMatch(underside, @"rgb = rgb \* \(1 - fogT\) \+ fogC \* fogT;\s*alpha = 1\.0;"),
            "sky-backed underside has initialized sky, Fresnel/TIR blend and opaque water-column fog (no pre-atmosphere leak)");
        Check(hlsli.Contains("float2 uv = float2(dot(Tr, t1), dot(Tr, t2)) / (trUp + 0.30)") && !hlsli.Contains("tng / tn")
            && hlsli.Contains("1.0 - smoothstep(0.02, 0.32, sunElev)") && !hlsli.Contains("smoothstep(0.32, 0.02, sunElev)"),
            "Snell cloud UV is perspective-planar and sunsetW uses ordered smoothstep");
        Check(hlsli.Contains("HW_P_BRIGHT = 0.50") && hlsli.Contains("HW_P_SIZE = 0.32") && hlsli.Contains("HW_MoteZenith") && hlsli.Contains("min(HW_FogGradient(s), 2.0)"),
            "mote zenith is capped at 2 and brightness/size are 1-2 px plankton");
        Check(hlsli.Contains("static const float HW_FOG_UP = 30.0") && hlsli.Contains("HW_WaterColumnExtra") && hlsli.Contains("HW_HG(dot(V, L), 0.65)"),
            "fog zenith table stays 30 and midwater column glow is HG 0.65 with no extra fetches");
        Check(gpuSrc.Contains("HW_CloudCovIn = saturate(HW_Optic.z)") && gpuSrc.Contains("HW_AtmoIn = saturate(HW_Optic.w)"),
            "GPU pixel copies HW_Optic.zw into the shared shader");
        Check(gpuSrc.Contains("HW_EyeDepthIn = HW_Optic.y"),
            "GPU pixel copies HW_Optic.y into HW_EyeDepthIn");
        Check(hlsli.Contains("bool HW_EyeUnder(float3 V, float3 up)")
            && hlsli.Contains("(HW_EyeDepthIn > -1e5) ? (HW_EyeDepthIn > 0.002) : (dot(V, up) < 0)")
            && hlsli.Contains("bool eyeUnder = HW_EyeUnder(V, up)")
            && hlsli.Contains("if (!eyeUnder)")
            && hlsli.Contains("if (HW_EyeUnder(V, up))"),
            "waterline side is uniform HW_EyeUnder (packed depth, sentinel falls back to dot(V, up))");
        Check(hlsli.Contains("float nv = max(dot(N, V), 0.02)"),
            "topside grazing faces keep nv = max(dot(N, V), 0.02)");
        Check(hlsli.Contains("if(!room && (eyeDepth <= 0.002 || !HW_UnderIsWater(frame_.Fog.density)))")
            && hlsli.Contains("smoothstep(0.0, 0.15, max(eyeDepth, 0.0))"),
            "open wash veil rejects air / untagged fog at <= 2 mm and ramps 0..0.15 m");
        Check(!hlsli.Contains("sin(uv.x * 38.0") && !hlsli.Contains("curtains = bands") && hlsli.Contains("HW_HG(dot(V, L), 0.65)"),
            "midwater column has no periodic sin() bands; HG solar scatter remains");
        Check(!hlsli.Contains("HW_UnderShafts") && !hlsli.Contains("HW_ShaftFocus") && !hlsli.Contains("HW_SpeckCaustic")
            && hlsli.Contains("HW_UnderGodrays") && hlsli.Contains("HW_SampleOctaEnv") && hlsli.Contains("HW_SampleCloudShadowDual")
            && hlsli.Contains("HW_WaterHiZSSR") && hlsli.Contains("register(t100)") && hlsli.Contains("register(t101)") && hlsli.Contains("register(t102)"),
            "Wave 4D retired fake shafts; octa t100, Hi-Z t101, cloud t102 and real godrays are wired");
        Check(hlsli.Contains("if (!HW_EyeUnder(V, up)) return 0") && hlsli.Contains("HW_CrestFocus") && hlsli.Contains("moonCol")
            && hlsli.Contains("uint mipScale = 1u << mip"),
            "godrays early-out above water, FFT/ridge crest focus, moon shafts, PUL-77 Hi-Z addressing");
        var casc = new float[24];
        casc[0] = 10f; casc[1] = 20f; casc[4] = 30f; casc[5] = 40f;
        casc[12] = 1f; casc[16] = 0f; casc[17] = 1f;
        casc[20] = 100f; casc[21] = 200f; casc[22] = 300f;
        GpuWave4.RebaseCascade(casc, new Vector3D(5, 0, 0), new Vector3D(0, 0, 0));
        Check(Math.Abs(casc[0] - 5f) < 1e-4f && Math.Abs(casc[20] - 95f) < 1e-4f && Math.Abs(casc[4] - 25f) < 1e-4f,
            "prev-frame t102 rebase subtracts double camera delta from CSNear.xy and CSPlanetCtr");
        Check(GpuData.CbFloats == 4 * (10 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets + 1 + 3 + 1 + 4 + 1 + 1 + 1 + 1 + 1 + 2 * GpuMouths.Max + GpuWave4.Float4Count),
            "Wave 4D cascade/env/SSR scalars pack into existing HW_Gpu b12 (no new CB slot)");
        Check(GpuWave4.Offset == GpuData.HeadFloats && GpuData.HeadVectors == 124 && GpuWave4.Float4Count == 11 &&
            GpuData.E1At == 12 && GpuData.FftAt == 396 && GpuData.FftTAt == 408 && GpuData.CbFloats * sizeof(float) == 135 * 16 && GpuData.CbFloats * sizeof(float) == 2160 &&
            GpuWave4.Offset + 40 == 134 * 4,
            "HW_Gpu b12 pins the FFT basis, FFT metadata, Wave 4D tail (HW_W4PhaseAnchor at vector 134) and total size");
        var cameraFirst = new Vector3D(45000000.125, -37, 29);
        var cameraLatest = new Vector3D(45000000.375, -42, 31);
        Vector3D cameraRead;
        GpuWave4.RecordCamera(10L, cameraFirst);
        bool readFirst = GpuWave4.CameraAt(10L, out cameraRead) && cameraRead == cameraFirst;
        GpuWave4.RecordCamera(10L, cameraLatest);
        Check(readFirst && GpuWave4.CameraAt(10L, out cameraRead) && cameraRead == cameraLatest,
            "camera ring overwrites all coordinates for the same frame generation");
        Check(GpuWave4.SsrEnabled && HopelessWorlds.TidewrightConfig.SsrEnabled, "water Hi-Z SSR defaults on in renderer and user config");

        string visSrc = "", moveSrc = "", gpuWaterSrc = "";
        foreach (var vpath in new[] {
            Path.GetFullPath(Path.Combine("water", "src", "Water", "RevaleVisualSupport.cs")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src", "Water", "RevaleVisualSupport.cs")),
            Path.GetFullPath(Path.Combine("..", "..", "src", "Water", "RevaleVisualSupport.cs")) })
            if (File.Exists(vpath)) { visSrc = File.ReadAllText(vpath); break; }
        foreach (var mpath in new[] {
            Path.GetFullPath(Path.Combine("water", "src", "Water", "MovingSurface.cs")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src", "Water", "MovingSurface.cs")),
            Path.GetFullPath(Path.Combine("..", "..", "src", "Water", "MovingSurface.cs")) })
            if (File.Exists(mpath)) { moveSrc = File.ReadAllText(mpath); break; }
        foreach (var wpath in new[] {
            Path.GetFullPath(Path.Combine("water", "src", "Water", "GpuWater.cs")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src", "Water", "GpuWater.cs")),
            Path.GetFullPath(Path.Combine("..", "..", "src", "Water", "GpuWater.cs")) })
            if (File.Exists(wpath)) { gpuWaterSrc = File.ReadAllText(wpath); break; }
        Check(visSrc.Contains("if (!window && water.Depth <= DisplayedSea.UnderwaterEpsilon) return") && !visSrc.Contains("Math.Abs(water.Depth) < 0.45") && DisplayedSea.UnderwaterEpsilon == 0.002f,
            "UnderwaterTint is not emitted at or above the shared 0.002 m epsilon and no longer uses |Depth|<0.45");
        Check(moveSrc.Contains("w.Depth > DisplayedSea.UnderwaterEpsilon") && !moveSrc.Contains("w.Depth > 0.03") && !moveSrc.Contains("immerse > 0.02")
            && moveSrc.Contains("DisplayedSea.VisualAt(cam.Position)"),
            "CPU underwater fog gate is Depth > 0.002 on the displayed surface, matching HW_EyeUnder");
        Check(!gpuWaterSrc.Contains("r < level && !Under"),
            "GPU ocean mesh is not culled by mean radius in a wave trough");
        Check(!gpuWaterSrc.Contains("using (var dev = context.Device)"),
            "BindRoomBillboards must not using-dispose context.Device (SharpDX poisons shared DeviceContext)");
        CheckRenderSafety();
        HopelessWorlds.UnderwaterState.Publish(-0.11, 0.8, 60000, 44, hue, sig);
        var uLine = HopelessWorlds.UnderwaterState.Peek();
        Check(uLine[3] > 0 && uLine[3] < 0.05, "HopelessWorlds.Underwater/1 immerse still blends at -0.11 m");
        HopelessWorlds.UnderwaterState.Publish(0.20, 0.8, 60000, 44, hue, sig);
        uLine = HopelessWorlds.UnderwaterState.Peek();
        Check(uLine[3] > 0.5 && uLine[3] < 1.0, "HopelessWorlds.Underwater/1 immerse ramps through +0.20 m");
        string surfaceLakeSrc = ReadSrc("src", "Water", "SurfaceLake.cs");
        Check(gpuWaterSrc.Contains("L.PrepareGpuAndShore()") && surfaceLakeSrc.Contains("int pad = System.Math.Max(1, ShorePad);") && surfaceLakeSrc.Contains("(b * S) / 8 - pad;"), "Tile() / PrepareGpuAndShore() uses explicit SheetLake.ShorePad dilation");
        Check(gpuWaterSrc.Contains("ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, tile != null ? tile[1] : null);") && gpuWaterSrc.Contains("foreach (int s in UnbindSlots)"), "VS t43 TileWetSlot bound and finally unbind via UnbindSlots");
        string gpuShaderSrc = "";
        foreach (var spath in new[] {
            Path.GetFullPath(Path.Combine("water", "src", "Water", "GpuShader.cs")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src", "Water", "GpuShader.cs")),
            Path.GetFullPath(Path.Combine("..", "..", "src", "Water", "GpuShader.cs")) })
            if (File.Exists(spath)) { gpuShaderSrc = File.ReadAllText(spath); break; }
        Check(gpuShaderSrc.Length > 0, "GpuShader.cs loaded for VS shoreline order check");
        int fineIdx = gpuShaderSrc.IndexOf("HW_FineShoreD(q, coarseRel, bed)", StringComparison.Ordinal);
        int fftIdx = gpuShaderSrc.IndexOf("fftA = HW_FftShelf(shoreD)", StringComparison.Ordinal);
        int capIdx = gpuShaderSrc.IndexOf("float capH = 0.78 * shoreD;", StringComparison.Ordinal);
        Check(fineIdx > 0 && fftIdx > fineIdx && capIdx > fftIdx && !gpuShaderSrc.Contains("nearDry3") && !gpuShaderSrc.Contains("bool wetCenter = HW_TileWetBitAt(q);"),
            "continuous fine shore calm (HW_FineShoreD, isotropic) runs before HW_FftShelf & capH with no 4/8/12 m cardinal wet-bit stair");
        // ---- 0.1.3 regressions
        {
            string prog = ReadSrc("src", "Worlds", "ShaderProgress.cs");
            Check(prog.Contains("new StringBuilder(\"Shaders Compiling\"") && prog.Contains("\"Shaders Compiling  \" + done + \" / \" + total") && !prog.Contains("Compiling water shaders"),
                "the shader progress screen says \"Shaders Compiling\" (and \"Shaders Compiling  n / m\")");

            // displayed pair + presentation clock + chop vs the latest published pair
            var dOld = SineField(0.0, 0.8, 101, 0); var dNew = SineField(2.0, 0.8, 102, 1);
            var dPair = new FftSea.Pair { Prev = dOld, Cur = dNew, StampA = 101, StampB = 102 };
            var dLake = new WaterLake { Body = -1, Name = "displayed" };
            double xe = 32.0;
            double hLag = dLake.SurfaceDisplayed(xe, 5, 0, dPair, 0.0, 1.0, -1), hNew = dLake.SurfaceDisplayed(xe, 5, 0, dPair, 1.0, 1.0, -1);
            double lo = 0, hi = 128;                                   // brute-force Newton: x0 + 0.8 cos(2 pi x0 / 128) = xe
            for (int it = 0; it < 80; it++) { double midX = 0.5 * (lo + hi); if (midX + 0.8 * Math.Cos(2 * Math.PI * midX / 128) < xe) lo = midX; else hi = midX; }
            double expect = 2.0 * Math.Sin(2 * Math.PI * lo / 128);
            Check(Math.Abs(hLag) < 2e-3 && Math.Abs(hNew - expect) < 0.02 && hNew - hLag > 1.0,
                "displayed-pair lag: frac 0 shows the older field (" + hLag.ToString("0.000") + " m), frac 1 the newer with the chop inverted (" + hNew.ToString("0.000") + " vs " + expect.ToString("0.000") + ")");
            Check(Math.Abs(dLake.SurfaceDisplayed(xe, 5, 0, dPair, 1.0, 0.5, -1) - 0.5 * hNew) < 0.1, "the shared pair's FftScale scales the displayed sea");

            var eg = new TangentGrid(Vector3D.Up, 60000.0, 32.0, 8);
            var eGround = new float[64]; for (int gi = 0; gi < 64; gi++) eGround[gi] = -100f;
            var eLake = new WaterLake { Body = -1, Name = "eye sea", Centre = Vector3D.Zero, Sheet = new SheetLake { Grid = eg, Level = 0f, Ground = eGround } };
            var otherLake = new WaterLake { Body = -1, Name = "other sea", Centre = Vector3D.Zero, Sheet = eLake.Sheet };
            Vector3D eUp = eg.Dir(4.5, 4);   // plane x = 144 m: a quarter wave past the period, so the sine is near its crest
            Func<double, WaterSample> eyeSample = rad => new WaterSample { Hit = true, Owner = eLake, Centre = Vector3D.Zero, Up = eUp, SurfaceRadius = 60000.0, Wave = 0, Depth = 60000.0 - rad };
            Vector3D probe = eUp * 60000.0;
            var pl = eLake.Plane(probe);
            double wave0 = eLake.SurfaceDisplayed(pl.X, pl.Y, 0, dPair, 1.0, 1.0, 100.0);
            DisplayedSea.TestTick = 1000;
            DisplayedSea.Clear();
            DisplayedSea.Publish(eLake, dPair, 1.0f, 1.0f);
            double rAbove = 60000.0 + wave0 - 0.0015, rBelow = 60000.0 + wave0 - 0.0035;
            var vAbove = DisplayedSea.Visual(eUp * rAbove, eyeSample(rAbove), 0);
            var vBelow = DisplayedSea.Visual(eUp * rBelow, eyeSample(rBelow), 0);
            Check(Math.Abs(wave0) > 0.3 && Math.Abs(vAbove.Depth - 0.0015) < 5e-4 && !DisplayedSea.Submerged(vAbove.Depth) && Math.Abs(vBelow.Depth - 0.0035) < 5e-4 && DisplayedSea.Submerged(vBelow.Depth),
                "0.002 m waterline crossing on the displayed surface: +1.5 mm is air, +3.5 mm is water (wave " + wave0.ToString("0.000") + " m, where the published sea says " + eyeSample(rAbove).Depth.ToString("0.000") + " m)");
            Check(Math.Abs(vBelow.Depth - eyeSample(rBelow).Depth) > 0.3, "the drawn crest changes the eye's side where the sim-clock sample does not");
            var vDry = DisplayedSea.Visual(eUp * (60000.0 + wave0 + 2), eyeSample(60000.0 + wave0 + 2), 0);
            Check(!DisplayedSea.Submerged(vDry.Depth) && !DisplayedSea.Submerged(DisplayedSea.UnderwaterEpsilon) && DisplayedSea.Submerged(0.0021),
                "dry air stays unfogged (depth <= 0.002 is not submerged)");
            var sAny = eyeSample(rBelow);
            sAny.Owner = otherLake;
            Check(DisplayedSea.Visual(eUp * rBelow, sAny, 0).Depth == sAny.Depth, "a snapshot of another body is ignored (falls back to WaterBody.At's sample)");
            DisplayedSea.TestTick = 1600;
            Check(DisplayedSea.Visual(eUp * rBelow, eyeSample(rBelow), 0).Depth == eyeSample(rBelow).Depth, "a snapshot older than 500 ms falls back");
            DisplayedSea.TestTick = 1000;
            dNew.Stamp = 999;
            Check(DisplayedSea.Visual(eUp * rBelow, eyeSample(rBelow), 0).Depth == eyeSample(rBelow).Depth, "a recycled pair (stamp changed) falls back");
            dNew.Stamp = 102;
            DisplayedSea.Clear();
            Check(DisplayedSea.Visual(eUp * rBelow, eyeSample(rBelow), 0).Depth == eyeSample(rBelow).Depth, "no snapshot after Clear (session end)");
            DisplayedSea.TestTick = 0;

            // the global coast-height field: dry land is never water, the tooth bridge only over deep water
            Func<Vector3D, double> planet = d => 60000.0 + (d.Y > 0.3 ? 40.0 : d.Y > 0.1 ? 700.0 : -50.0);
            var coast = new ushort[CoastField.W * CoastField.H];
            bool baked = CoastField.Bake(planet, 60000.0, coast, System.Threading.CancellationToken.None);
            int landWet = 0, seaDry = 0;
            for (int k = 0; k < 400; k++)
            {
                double lat = (0.4 + 0.5 * (k % 20) / 20.0) * 1.2, lon = k * 0.37;           // y = sin(lat) > 0.3 .. : continent
                var dl = new Vector3D(Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Cos(lon));
                if (dl.Y > 0.35 && CoastField.Cover(CoastField.Sample(coast, dl), 0f) > 0f) landWet++;
                var ds = new Vector3D(Math.Cos(-0.5) * Math.Sin(lon), Math.Sin(-0.5), -Math.Cos(-0.5) * Math.Cos(lon));
                if (CoastField.Cover(CoastField.Sample(coast, ds), 0f) < 1f) seaDry++;
            }
            float mount = CoastField.Sample(coast, new Vector3D(0, 0.2, -Math.Sqrt(1 - 0.04)));
            Check(baked && landWet == 0 && seaDry == 0 && Math.Abs(mount - 128f) < 0.2f,
                "coast field: dry land (+40 m) has zero coverage (landWet " + landWet + "), open sea full (seaDry " + seaDry + "), +700 m clamps to +128 (" + mount.ToString("0.0") + ")");
            Check(CoastField.ToothScale(40f) == 0f && CoastField.ToothScale(0.3f) == 0f && CoastField.ToothScale(-1f) < 0.2f && CoastField.ToothScale(-20f) == 1f
                && CoastField.Cover(0f, 0f) == 1f && CoastField.Cover(0.6f, 0f) == 0f && CoastField.Cover(-3f, 0f) == 1f,
                "no tooth bridge or coverage over dry land; full bridge only over deep water");
            var cts = new System.Threading.CancellationTokenSource(); cts.Cancel();
            Check(!CoastField.Bake(planet, 60000.0, new ushort[CoastField.W * CoastField.H], cts.Token), "a cancelled coast bake reports false (session end)");
            Check(gpuShaderSrc.Contains("Texture2D<float> HW_CoastH : register(t110)") && gpuShaderSrc.Contains("Texture2D<uint> HW_FineIdx : register(t111)") && gpuShaderSrc.Contains("Texture2D<float> HW_FineAtlas : register(t112)")
                && gpuShaderSrc.Contains("cover *= coastTooth;") && gpuShaderSrc.Contains("if (coastCov >= 0.0) { HW_WetCover = coastCov; return coastCov > 0.004; }")
                && gpuShaderSrc.Contains("HW_GpuWet(vertex, coastCov, coastW, shoreCov) && !HW_DrySurface(p)") && gpuShaderSrc.Contains("accumTarget *= HW_WetCover;")
                && gpuShaderSrc.Contains("HW_FINE_ROW = 64u") && GpuData.FineRow == 64,
                "HW_GpuWet reads the coast field bilinear while ready (the mask only while baking), the tooth is scaled by it, dry hull test on the sphere-corrected p");

            // the fine shore atlas (2 m ground over the level) and the slots
            var fgrid = new TangentGrid(Vector3D.Up, 60000.0, 32.0, 10);
            var fine = SheetLakes.BuildBodyTile(fgrid, d => fgrid.UV(d).X < 3.0 ? 59996.0 : 60005.0, 60000.0, d => true, d => fgrid.UV(d).X < 3.0, basin: false);
            int cw = 3 + 10 * 5, cd = 2 + 10 * 5;
            bool atlasOk = fine.FineBlocks > 0 && fine.FineBlock != null && fine.FineBlock[cw] > 0 && fine.FineBlock[cd] > 0 && fine.Sub == 16;
            if (atlasOk)
            {
                int fw = GpuData.FineRow * fine.Sub; int b1 = fine.FineBlock[cw] - 1, b2 = fine.FineBlock[cd] - 1;
                float dryV = FftSea.HalfTable[fine.FineAtlas[(b1 / GpuData.FineRow * fine.Sub + 3) * fw + (b1 % GpuData.FineRow) * fine.Sub + 5]];
                float seaV = FftSea.HalfTable[fine.FineAtlas[(b2 / GpuData.FineRow * fine.Sub + 3) * fw + (b2 % GpuData.FineRow) * fine.Sub + 5]];
                atlasOk = Math.Abs(dryV - 5f) < 0.01f && Math.Abs(seaV + 4f) < 0.01f;
            }
            Check(atlasOk && fine.FineWet.Count > 0 && fine.FineTuck != null, "fine-shore atlas keeps the 2 m ground over the level (+5 m beach, -4 m shelf) beside the unchanged FineWet / FineTuck");
            Check(gpuShaderSrc.Contains("if (!bitW && shoreCov >= 0.0) return false;") && gpuShaderSrc.Contains("lerp(0.18, 0.46")
                && gpuShaderSrc.Contains("fwidth(shoreEdgeG)"),
                "the 2 m fine shore feathers animated run-up without extending the dilated tile wet mask");
            Check(GpuShader.CoastSlot == 110 && GpuShader.FineIdxSlot == 111 && GpuShader.FineAtlasSlot == 112
                && gpuWaterSrc.Contains("GpuShader.CoastSlot, GpuShader.FineIdxSlot, GpuShader.FineAtlasSlot };") && gpuWaterSrc.Contains("NullFineSlots(ctx);"),
                "new SRVs t110/t111/t112 (< 128, clear of t40-t57, t65-t108) are unbound via UnbindSlots and after the body loop");
            var cb013 = new float[GpuData.CbFloats];
            var fb = new GpuBody { CoastOn = true, FineSub = 16 };
            GpuData.FillCb(cb013, new GpuFrame { Time = 1f }, fb, Vector3D.Zero, 0, 1, 1, 0);
            int ro013 = 40 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets * 4 + 4;
            Check(cb013[ro013 + 50] == 1f && cb013[ro013 + 51] == 16f && GpuData.CbFloats * sizeof(float) == 2160,
                "coast-ready flag and fine sub pack into spare HW_MouthN.zw lanes; b12 stays 135 x 16 = 2160 B");
            Check(gpuWaterSrc.IndexOf("using (var", StringComparison.Ordinal) < 0 || !_usingCtxDevice.IsMatch(gpuWaterSrc),
                "no using(ctx.Device) in the new GPU code; PS s14 / VS s15 unchanged (" + Pixels.ShadowSamplerSlot + "/" + Pixels.VertexShadowSamplerSlot + ")");
        }

        // ShorePad discriminator: planetary oceans = 2, authored/default/basin lakes = 1
        var coveGrid = new TangentGrid(Vector3D.Up, 60000.0, 32.0, 10);
        Vector3D wetHalf = coveGrid.Dir(2.5, 5.0);
        Vector3D coveSpot = coveGrid.Dir(4.15, 5.15);
        var coveTile = SheetLakes.BuildOceanTile(coveGrid, d =>
        {
            if ((d - coveSpot).Length() * 60000.0 < 5.0) return 59997.0;
            var uv = coveGrid.UV(d);
            if (uv.X < 3.0) return 59996.0; // shallow ocean shelf (-4 m)
            if (uv.X < 4.0) return 60001.0; // +1.0 m dry beach strip
            return 60005.0;                 // dry coastal plain (+5 m)
        }, 60000.0);
        Check(coveTile.ShorePad == 2 && new SheetLake().ShorePad == 1,
            "ShorePad is 2 for BuildOceanTile and 1 for authored/default SheetLake");
        var manifestSea = SheetLakes.BuildBodyTile(coveGrid, d => coveGrid.UV(d).X < 3.0 ? 59996.0 : 60005.0, 60000.0, d => true, d => coveGrid.UV(d).X < 3.0, basin: false);
        var manifestBasin = SheetLakes.BuildBodyTile(coveGrid, d => coveGrid.UV(d).X < 3.0 ? 59996.0 : 60005.0, 60000.0, d => true, d => coveGrid.UV(d).X < 3.0, basin: true);
        Check(manifestSea.ShorePad == 2 && manifestBasin.ShorePad == 1,
            "BuildBodyTile sets ShorePad=2 for manifest open sea and 1 for closed basin");
        // Narrow <32m cove inside dry-centered near-coast cell (x=4, 2 cells from wet x=2 -> boundary==false, coveProbe==true)
        Check(coveTile.Band[4 + 10 * 5] && coveTile.FineWet.Count > 0,
            "narrow <32m cove inside near-coast dry-centered cell is captured in Band & FineWet");
        // Performance bound: interior shallow shelf (-4m) & distant dry coastal plain (+5m) MUST NOT enter Band!
        Check(!coveTile.Band[0 + 10 * 5] && !coveTile.Band[9 + 10 * 5],
            "interior shallow ocean (-4m) and distant dry coastal plain (+5m) stay out of Band (zero render-thread stall)");
        // Physics vs render tuck separation: +1.0 m dry beach is NOT in FineWet (WaterBody.Covered stays false), ONLY in FineTuck!
        long dryBeachFk = (long)(3 * coveTile.Sub + 8) + (long)coveTile.Grid.N * coveTile.Sub * (5 * coveTile.Sub + 8);
        Check(!coveTile.FineWet.Contains(dryBeachFk) && coveTile.FineTuck != null && coveTile.FineTuck.Contains(dryBeachFk),
            "+1.0 m dry beach excluded from physics FineWet (excavation safe) and captured only in render-only FineTuck");
        long pid = unchecked((long)0xFEDCBA9876543210UL);
        var oceanMeta = new float[GpuWave4.OceanMetaFloats];
        GpuWave4.FillOceanMeta(oceanMeta, pid, 61000.5f, 0.4f, 0.33f);
        Check(GpuWave4.DecodePlanetId(oceanMeta) == pid, "OceanShoreState 64-bit PlanetId 3-chunk roundtrip");
        var legacyMeta = new float[7];
        GpuWave4.FillOceanMeta(legacyMeta, pid, 61000.5f, 0.4f, 0.33f);
        float omega = GpuWave4.SwashOmega(0.33f);
        double period = 2 * Math.PI / omega;
        float phase = GpuWave4.SwashPhase01(1.75 * period, omega);
        GpuWave4.FillOceanMeta(oceanMeta, pid, 61000.5f, 0.4f, 0.33f, phase, omega);
        bool prefix = true;
        for (int i = 0; i < legacyMeta.Length; i++) prefix &= oceanMeta[i] == legacyMeta[i];
        Check(oceanMeta.Length == 9 && prefix && GpuWave4.DecodePlanetId(legacyMeta) == pid
            && legacyMeta[2] == 61000.5f && legacyMeta[3] == 0.4f && legacyMeta[4] == 0.33f && legacyMeta[5] == 1f
            && Math.Abs(oceanMeta[7] - 0.75f) < 1e-6f && Math.Abs(oceanMeta[8] - 0.849f) < 1e-6f
            && Math.Abs(GpuWave4.SwashPhase01(-0.25 * period, omega) - 0.75f) < 1e-6f,
            "OceanShoreState retains its seven-float prefix and publishes wrapped phase and angular speed");
        Check(GpuWave4.OceanEligible(-1, pid, 61000.5f), "Body == -1 planetary ocean is eligible");
        Check(GpuWave4.OceanEligible(-2, "ocean 123", pid, 61000.5f), "Body == -2 saved /water ocean tile is eligible");
        Check(!GpuWave4.OceanEligible(0, pid, 61000.5f) && !GpuWave4.OceanEligible(4, pid, 61000.5f), "Body >= 0 inland lakes are rejected");
        Check(!GpuWave4.OceanEligible(-2, "lake 1", pid, 61000.5f) && !GpuWave4.OceanEligible(-2, null, pid, 61000.5f), "Body == -2 non-ocean names are rejected");
        Check(!GpuWave4.OceanEligible(-1, 0L, 61000.5f) && !GpuWave4.OceanEligible(-1, pid, 50f), "PlanetId 0 and stillSeaRadiusM <= 100 are rejected");
        GpuWave4.RevokeOceanShore();
        Check(!GpuWave4.OceanShorePublished, "RevokeOceanShore clears published flag");
        var shoreCb = new float[GpuData.CbFloats];
        GpuWave4.PackDisabled(shoreCb);
        Check(shoreCb[GpuWave4.Offset + 38] == 0f, "HW_W4Night.z defaults to 0 without ShoreCoatState");
        GpuWave4.ApplyShoreCoat(shoreCb, new float[] { 1f, 0.75f });
        Check(Math.Abs(shoreCb[GpuWave4.Offset + 38] - 0.75f) < 1e-6f, "ShoreCoatState packs clamped strength into HW_W4Night.z");
        GpuWave4.ApplyShoreCoat(shoreCb, new float[] { 0.4f, 1f });
        Check(shoreCb[GpuWave4.Offset + 38] == 0f, "stale ShoreCoatState (flag <= 0.5) packs 0");
        GpuWave4.ApplyShoreCoat(shoreCb, null);
        Check(shoreCb[GpuWave4.Offset + 38] == 0f, "absent ShoreCoatState packs 0");
        {
            // HW_W4PhaseAnchor at Silona's 58,464 km: the double-precision camera-minus-anchor stays small and continuous
            var silCam = new Vector3D(39283358.36, 2965609.30, 43197619.02);
            GpuWave4.ResetPhaseAnchor();
            Vector4 paA = GpuWave4.ComputePhaseAnchorOffset(silCam);
            Check(Math.Abs(paA.X) <= 2048.5f && Math.Abs(paA.Y) <= 2048.5f && Math.Abs(paA.Z) <= 2048.5f && paA.W == 1f,
                "phase anchor at Silona's 58,464 km snaps centered within +-2048 m and is valid (w = 1)");
            Vector4 paB = GpuWave4.ComputePhaseAnchorOffset(silCam + new Vector3D(10.0, 0, 0));
            Check(Math.Abs((paB.X - paA.X) - 10f) < 1e-3f && Math.Abs(paB.Y - paA.Y) < 1e-3f && Math.Abs(paB.Z - paA.Z) < 1e-3f,
                "phase anchor is sub-millimetre continuous over a 10 m move (no 4 m world_offset ULP staircase)");
            Vector4 paFar = GpuWave4.ComputePhaseAnchorOffset(silCam + new Vector3D(12000.0, 0, 0));
            Check(paFar.W == 1f && Math.Abs(paFar.X) <= 2048.5f && Math.Abs(paFar.X - (paA.X + 12000f)) > 8000f,
                "phase anchor re-anchors once the camera is more than 8192 m from it");
            GpuWave4.ResetPhaseAnchor();
            Vector4 paAgain = GpuWave4.ComputePhaseAnchorOffset(silCam);
            Check(paAgain.X == paA.X && paAgain.Y == paA.Y && paAgain.Z == paA.Z && paAgain.W == 1f, "ResetPhaseAnchor re-snaps to the same anchor for the same camera");
            Vector4 paNan = GpuWave4.ComputePhaseAnchorOffset(new Vector3D(double.NaN, 0, 0));
            Vector4 paInf = GpuWave4.ComputePhaseAnchorOffset(new Vector3D(0, double.PositiveInfinity, 0));
            Check(paNan.X == 0f && paNan.Y == 0f && paNan.Z == 0f && paNan.W == 0f && paInf.X == 0f && paInf.Y == 0f && paInf.Z == 0f && paInf.W == 0f,
                "phase anchor rejects NaN / Inf cameras as Vector4.Zero (shader falls back to world_offset)");
            var paCb = new float[GpuData.CbFloats];
            GpuWave4.PackDisabled(paCb);
            Check(paCb[GpuWave4.Offset + 43] == 0f, "PackDisabled leaves HW_W4PhaseAnchor.w = 0");
            GpuWave4.PackPhaseAnchor(paCb, silCam);
            Check(paCb[GpuWave4.Offset + 40] == paA.X && paCb[GpuWave4.Offset + 41] == paA.Y && paCb[GpuWave4.Offset + 42] == paA.Z && paCb[GpuWave4.Offset + 43] == 1f,
                "PackPhaseAnchor writes HW_W4PhaseAnchor at tail vector 10");
            GpuWave4.ResetPhaseAnchor();
        }
        {
            // two manifest lakes share the planet's centre: the one under the eye wins, not the first (or the one 9 km away)
            var mlkCentre = new Vector3D(39283358.36, 2965609.30, 43197619.02);
            const double mlkR0 = 60000.0;
            var mlkUp2 = Vector3D.Normalize(new Vector3D(0.9213, -0.2177, -0.3221));
            var mlkT = Vector3D.Normalize(Vector3D.Cross(mlkUp2, Vector3D.Up));
            var mlkUp1 = Vector3D.Normalize(mlkUp2 * mlkR0 + mlkT * 9000.0);
            Func<Vector3D, string, WaterLake> mlkMake = (up, name) =>
            {
                const int mlkN = 64;
                var mlkWet = new bool[mlkN * mlkN];
                for (int i = 0; i < mlkWet.Length; i++) mlkWet[i] = true;
                return new WaterLake { Name = name, Body = 1, Centre = mlkCentre, Waves = new WaveSet(),
                    Sheet = new SheetLake { Grid = new TangentGrid(up, mlkR0, 10.0, mlkN), Wet = mlkWet, WetCells = mlkN * mlkN, Level = 0f } };
            };
            var mlkLake1 = mlkMake(mlkUp1, "lake 1");
            var mlkLake2 = mlkMake(mlkUp2, "lake 2");
            var mlkEye = mlkCentre + mlkUp2 * (mlkR0 - 15.4);
            Check(Math.Abs(FftSeaDrive.DistanceSqToSurface(mlkLake2, mlkEye) - 15.4 * 15.4) < 1e-3
                && FftSeaDrive.DistanceSqToSurface(mlkLake1, mlkEye) > 1e7
                && FftSeaDrive.DistanceSqToSurface(null, mlkEye) == double.MaxValue,
                "DistanceSqToSurface: radial depth over a covered body, tile-edge distance (+1 m^2) for a body 9 km away");
            FftSeaDrive.BeginFrame();
            FftSeaDrive.Consider(mlkLake1, mlkEye);
            FftSeaDrive.Consider(mlkLake2, mlkEye);
            bool mlkSeaOk = ReferenceEquals(FftSeaDrive.Nearest, mlkLake2);
            FftSeaDrive.BeginFrame();
            Check(mlkSeaOk, "FftSeaDrive.Consider picks the lake under the eye (lake 2), not the first one added (lake 1) on a shared planet centre");
            var mlkB1 = new GpuBody { Id = 2, Lake = mlkLake1, Tile = mlkLake1.Sheet, Waves = true };
            var mlkB2 = new GpuBody { Id = 3, Lake = mlkLake2, Tile = mlkLake2.Sheet, Waves = true };
            var mlkList = new System.Collections.Generic.List<GpuBody> { mlkB1, mlkB2 };
            Check(ReferenceEquals(GpuWater.PickWakeBody(mlkList, mlkEye), mlkB2) && GpuWater.PickWakeBody(null, mlkEye) == null,
                "GpuWater.PickWakeBody gives the wake and surface drive to lake 2 under the eye, not lake 1");

            // Overlapping dry/coastal 16 km ocean tile at level = R0 must NOT steal FFT or wake ownership from an inland lake at level = R0 + 15.4
            // when the eye is submerged 15.4 m inside the covered inland lake, or standing on dry land much closer to the inland lake than the ocean coast.
            {
                const int ovOceanN = 500;
                var ovOceanWet = new bool[ovOceanN * ovOceanN];
                int ovOceanWetCount = 0;
                for (int y = 0; y < ovOceanN; y++)
                    for (int x = 400; x < ovOceanN; x++) { ovOceanWet[x + ovOceanN * y] = true; ovOceanWetCount++; }
                var ovOcean = new WaterLake
                {
                    Name = "sea", Body = -1, Centre = mlkCentre, Waves = new WaveSet(),
                    Sheet = new SheetLake { Grid = new TangentGrid(mlkUp2, mlkR0, 32.0, ovOceanN), Wet = ovOceanWet, WetCells = ovOceanWetCount, Level = 0f }
                };
                var ovDryOcean = new WaterLake
                {
                    Name = "dry sea", Body = -1, Centre = mlkCentre, Waves = new WaveSet(),
                    Sheet = new SheetLake { Grid = new TangentGrid(mlkUp2, mlkR0, 32.0, ovOceanN), Wet = new bool[ovOceanN * ovOceanN], WetCells = 0, RingCells = 0, Level = 0f }
                };
                var ovNullWet = new WaterLake
                {
                    Name = "null wet", Body = 2, Centre = mlkCentre, Waves = new WaveSet(),
                    Sheet = new SheetLake { Grid = new TangentGrid(mlkUp2, mlkR0, 10.0, 32), Wet = null, WetCells = 10, Level = 0f }
                };
                const int ovInlandN = 64;
                var ovInlandWet = new bool[ovInlandN * ovInlandN];
                for (int i = 0; i < ovInlandWet.Length; i++) ovInlandWet[i] = true;
                var ovInland = new WaterLake
                {
                    Name = "inland lake", Body = 20, Centre = mlkCentre, Waves = new WaveSet(),
                    Sheet = new SheetLake { Grid = new TangentGrid(mlkUp2, mlkR0, 10.0, ovInlandN), Wet = ovInlandWet, WetCells = ovInlandWet.Length, Level = 15.4f }
                };
                // Eye at r = R0: 15.4 m submerged inside ovInland (covered), directly inside ovOcean's dry interior (coast 150 cells = 4.8 km away)
                var ovSubEye = mlkCentre + mlkUp2 * mlkR0;
                bool ovInlandCov, ovOceanCov, ovDryCov, ovNullCov;
                double dInland = FftSeaDrive.DistanceSqToSurface(ovInland, ovSubEye, out ovInlandCov);
                double dOcean = FftSeaDrive.DistanceSqToSurface(ovOcean, ovSubEye, out ovOceanCov);
                double dDry = FftSeaDrive.DistanceSqToSurface(ovDryOcean, ovSubEye, out ovDryCov);
                double dNull = FftSeaDrive.DistanceSqToSurface(ovNullWet, ovSubEye, out ovNullCov);
                Check(ovInlandCov && Math.Abs(dInland - 15.4 * 15.4) < 1e-3 && !ovOceanCov && dOcean > 1e7 && !ovDryCov && dDry == double.MaxValue && !ovNullCov && dNull == double.MaxValue,
                    "Overlapping dry/coastal ocean tile reports real distance to its wet coast (>1e7 m^2) and empty/null sheets return double.MaxValue without NRE");
                FftSeaDrive.BeginFrame();
                FftSeaDrive.Consider(ovDryOcean, ovSubEye);
                FftSeaDrive.Consider(ovNullWet, ovSubEye);
                FftSeaDrive.Consider(ovOcean, ovSubEye);
                FftSeaDrive.Consider(ovInland, ovSubEye);
                bool ovFftOk = ReferenceEquals(FftSeaDrive.Nearest, ovInland);
                FftSeaDrive.BeginFrame();
                Check(ovFftOk, "FftSeaDrive.Consider picks covered inland lake (15.4 m deep) over overlapping dry/coastal ocean tile at r = R0");
                var ovBodyDry = new GpuBody { Id = 10, Lake = ovDryOcean, Tile = ovDryOcean.Sheet, Waves = true };
                var ovBodyOcean = new GpuBody { Id = 11, Lake = ovOcean, Tile = ovOcean.Sheet, Waves = true };
                var ovBodyInland = new GpuBody { Id = 12, Lake = ovInland, Tile = ovInland.Sheet, Waves = true };
                Check(ReferenceEquals(GpuWater.PickWakeBody(new System.Collections.Generic.List<GpuBody> { ovBodyDry, ovBodyOcean, ovBodyInland }, ovSubEye), ovBodyInland),
                    "GpuWater.PickWakeBody picks covered inland lake over overlapping dry/coastal ocean tile");
                // Eye on dry shore 400 m off inland lake center (80 m past its 320 m half-width), still inside ovOcean's dry interior (coast ~4.4 km away)
                var ovShoreEye = mlkCentre + Vector3D.Normalize(mlkUp2 * mlkR0 + mlkT * 400.0) * mlkR0;
                FftSeaDrive.BeginFrame();
                FftSeaDrive.Consider(ovOcean, ovShoreEye);
                FftSeaDrive.Consider(ovInland, ovShoreEye);
                bool ovShoreOk = ReferenceEquals(FftSeaDrive.Nearest, ovInland);
                FftSeaDrive.BeginFrame();
                Check(ovShoreOk && ReferenceEquals(GpuWater.PickWakeBody(new System.Collections.Generic.List<GpuBody> { ovBodyOcean, ovBodyInland }, ovShoreEye), ovBodyInland),
                    "On dry shore near an inland lake inside an overlapping ocean tile, the nearby inland lake beats the distant ocean coast");
            }
            var edBodyA = new GpuBody { EyeDepth = 15.4f };
            var edBodyB = new GpuBody { EyeDepth = -1e6f };
            var edFrame = new GpuFrame { EyeDepth = 15.4f };
            var edCb = new float[GpuData.CbFloats];
            int edRo = 40 + 3 * GpuShader.MaxWaves * GpuShader.WaveSets * 4 + 4;
            GpuData.FillCb(edCb, edFrame, edBodyA, Vector3D.Zero, 0, 0, 0, 0);
            float edA = edCb[edRo + 45];
            GpuData.FillCb(edCb, edFrame, edBodyB, Vector3D.Zero, 0, 0, 0, 0);
            float edB = edCb[edRo + 45];
            GpuData.FillCb(edCb, edFrame, null, Vector3D.Zero, 0, 0, 0, 0);
            Check(Math.Abs(edA - 15.4f) < 1e-5f && Math.Abs(edB + 1e6f) < 1f && Math.Abs(edCb[edRo + 45] - 15.4f) < 1e-5f,
                "HW_Optic.y is the body's own eye depth: a body the eye is not in gets the sentinel even when the frame's depth is 15.4 m");
        }
        double h2Exhaust = ThrusterJetPhysics.ExhaustSpeed(true, 100000, 1);
        double airExhaust = ThrusterJetPhysics.ExhaustSpeed(false, 100000, 1);
        Check(h2Exhaust == 3600.0 && h2Exhaust > airExhaust, "hydrogen exhaust speed exceeds atmospheric exhaust at close hover");
        Check(Math.Abs(ThrusterJetPhysics.CentreSpeed(100000, 200, 3600) * 2 - ThrusterJetPhysics.CentreSpeed(100000, 100, 3600)) < 1e-10,
            "Pope far-field centre velocity decays as 1/z");
        double wallNear = ThrusterJetPhysics.WallSpeed(2, 1, 10);
        double wallFar = ThrusterJetPhysics.WallSpeed(4, 1, 10);
        Check(wallFar < wallNear, "Poreh wall speed decays monotonically with radius");
        Check(ThrusterJetPhysics.WhitecapCover(5) == 0 && ThrusterJetPhysics.WhitecapCover(20) > 0,
            "Monahan whitecap cover applies the threshold and rises at high wind");
        Check(ThrusterJetPhysics.ObliqueKappa(0) == 0, "vertical jet has zero oblique concentration");
        foreach (double cBeta in new[] { 0.2, 0.5, 0.8, 0.92 })
        {
            double kappa = ThrusterJetPhysics.ObliqueKappa(cBeta);
            Check(Math.Abs(ThrusterJetPhysics.I1(kappa) / ThrusterJetPhysics.I0(kappa) - cBeta) < 1e-3,
                "oblique kappa solves the Bessel ratio for cosBeta=" + cBeta.ToString("0.00"));
        }
        double obliqueKappa = ThrusterJetPhysics.ObliqueKappa(0.85);
        Check(ThrusterJetPhysics.AzimuthalGain(obliqueKappa, 1) > 1.0 && ThrusterJetPhysics.AzimuthalGain(obliqueKappa, -1) < 1.0,
            "oblique azimuthal gain favors down-range direction");
        var verticalStamp = ThrusterJetPhysics.EvaluateStamp(false, 100000, 1, 10, 1, 0, false, 1, 1.225, 1000, 9.81);
        var obliqueStamp = ThrusterJetPhysics.EvaluateStamp(false, 100000, 1, 10, 0.9, 0.85, false, 1, 1.225, 1000, 9.81);
        Check(Math.Abs(verticalStamp.HalfLength - verticalStamp.HalfWidth) < 1e-12 && verticalStamp.DownRangeShift == 0,
            "vertical jet stamp remains symmetric");
        Check(obliqueStamp.HalfLength > obliqueStamp.HalfWidth && obliqueStamp.DownRangeShift > 0,
            "oblique jet stamp elongates and shifts down-range");
        var nearHullStamp = ThrusterJetPhysics.EvaluateStamp(true, 1e7, 1, 2, 1, 0, true, 6, 1.225, 1000, 9.81);
        Check(nearHullStamp.Depth <= 0.24 / 6.0 + 1e-12 && nearHullStamp.Depth > 0,
            "near-hull thruster depression obeys the multi-thruster cap");
        Check(ThrusterJetPhysics.ObliqueKappa(double.NaN) == 0, "ObliqueKappa rejects NaN input cleanly");
        var nanStamp = ThrusterJetPhysics.EvaluateStamp(false, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, false, 0, double.NaN, double.NaN, double.NaN);
        Check(!double.IsNaN(nanStamp.Depth) && !double.IsNaN(nanStamp.OutwashSpeed) && !double.IsNaN(nanStamp.HalfLength),
            "EvaluateStamp sanitizes NaN inputs without propagating NaN");

        Vector3D shotHit, hitUp;
        double down;
        const double shotRadius = 1000.0;
        const double shotDt = 1.0 / 60.0;
        bool verticalHit = WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 999), new Vector3D(0, 0, -120), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down);
        Check(verticalHit && Math.Abs(shotHit.Length() - shotRadius) < 1e-4, "vertical bullet crossing solves the sphere intersection accurately");
        double obliqueDrop = 4.0;
        double obliqueRun = Math.Tan(15.0 * Math.PI / 180.0) * obliqueDrop;
        bool obliqueHit = WaterShotEntry.TryCrossSurface(new Vector3D(obliqueRun, 0, shotRadius - 1), new Vector3D(obliqueRun / shotDt, 0, -obliqueDrop / shotDt), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down);
        Check(obliqueHit && Math.Abs(shotHit.Length() - shotRadius) < 1e-4, "15-degree oblique crossing solves the sphere intersection accurately");
        bool artilleryHit = WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 993.3), new Vector3D(0, 0, -1000), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down);
        Check(artilleryHit && Math.Abs(shotHit.Length() - shotRadius) < 1e-3, "1000 m/s artillery round crossing 16.7 m in one tick lands on the sphere");
        var planetCentre = new Vector3D(123456.0, -78910.0, 54321.0);
        const double planetRadius = 60000.0;
        bool planetHit = WaterShotEntry.TryCrossSurface(planetCentre + new Vector3D(0, planetRadius - 3.0, 0), new Vector3D(120.0, -600.0, 0), shotDt,
            planetCentre, planetRadius, out shotHit, out hitUp, out down);
        Check(planetHit && Math.Abs((shotHit - planetCentre).Length() - planetRadius) < 1e-4 && Math.Abs(down - 600.0) < 1e-2,
            "planetary-radius non-origin crossing preserves precision via Citardauq root");
        Check(!WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 999), new Vector3D(0, 0, double.NegativeInfinity), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down) && !double.IsNaN(shotHit.Z),
            "infinite projectile velocity is rejected without leaving NaN");
        Check(!WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 990), new Vector3D(0, 0, -60), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down), "already-underwater projectile does not count as a new entry");
        Check(!WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 1002), new Vector3D(0, 0, 60), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down), "rising projectile does not count as a downward entry");
        bool aboveWaterHit = WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 1002), new Vector3D(0, 0, -60), shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down);
        Check(!aboveWaterHit, "above-water projectile with an outside endpoint does not count as a crossing");
        Check(!WaterShotEntry.TryCrossSurface(new Vector3D(0, 0, 1000), Vector3D.Zero, shotDt,
            Vector3D.Zero, shotRadius, out shotHit, out hitUp, out down), "zero-velocity projectile is rejected");
        double bulletDepth, bulletRadius, bulletSplashSpeed, bulletSplashRadius;
        double missileDepth, missileRadius, missileSplashSpeed, missileSplashRadius;
        WaterShotEntry.ComputeImpact(200, 150, false, out bulletDepth, out bulletRadius, out bulletSplashSpeed, out bulletSplashRadius);
        WaterShotEntry.ComputeImpact(200, 150, true, out missileDepth, out missileRadius, out missileSplashSpeed, out missileSplashRadius);
        Check(missileDepth > bulletDepth && missileRadius > bulletRadius, "missile impact produces a larger crater than a bullet");
        double nanDepth, nanRadius, nanSplashSpeed, nanSplashRadius;
        WaterShotEntry.ComputeImpact(double.NaN, double.PositiveInfinity, false, out nanDepth, out nanRadius, out nanSplashSpeed, out nanSplashRadius);
        Check(!double.IsNaN(nanDepth) && !double.IsNaN(nanSplashSpeed) && nanDepth > 0, "ComputeImpact sanitizes NaN/Infinity speeds");

        // SE 1.211 MyProjectiles swapped (Origin, Position) resolver + 4-tier weapon calibration + underwater detonation plumes
        {
            var muzzle = new Vector3D(0, 1020, 0);
            var cur = new Vector3D(0, 995, 0);
            var vel = new Vector3D(0, -600, 0);
            Vector3D resCur, resMuzzle;
            // SE 1.211 swapped order: info.Position == muzzle, info.Origin == cur
            WaterShotEntry.ResolveProjectileEndpoints(muzzle, cur, vel, out resCur, out resMuzzle);
            Check(resCur == cur && resMuzzle == muzzle, "ResolveProjectileEndpoints unswaps SE 1.211 MyProjectiles (Position=muzzle, Origin=current)");
            // Future fixed Keen order: info.Position == cur, info.Origin == muzzle
            WaterShotEntry.ResolveProjectileEndpoints(cur, muzzle, vel, out resCur, out resMuzzle);
            Check(resCur == cur && resMuzzle == muzzle, "ResolveProjectileEndpoints also preserves unswapped future Keen order");
            // Zero displacement and NaN velocity default safely to SE 1.211 swapped order without NaN propagation
            WaterShotEntry.ResolveProjectileEndpoints(muzzle, muzzle, vel, out resCur, out resMuzzle);
            Check(resCur == muzzle && resMuzzle == muzzle, "ResolveProjectileEndpoints handles zero-displacement frame-0 shots");
            WaterShotEntry.ResolveProjectileEndpoints(muzzle, cur, new Vector3D(double.NaN, -600, 0), out resCur, out resMuzzle);
            Check(resCur == cur && resMuzzle == muzzle, "ResolveProjectileEndpoints defaults safely on NaN velocity");

            Vector3D segHit, segUp;
            double segDown;
            Check(WaterShotEntry.TryCrossSurfaceSegment(new Vector3D(0, 0, 1005), new Vector3D(0, 0, 992), new Vector3D(0, 0, -600),
                Vector3D.Zero, shotRadius, out segHit, out segUp, out segDown) && Math.Abs(segHit.Length() - shotRadius) < 1e-4,
                "TryCrossSurfaceSegment catches shallow-water removal segment crossing");

            var flareImp = WaterShotEntry.ComputeImpact(100, 80, true, 1, 0);
            var rifleImp = WaterShotEntry.ComputeImpact(600, 500, false, 170, 0);
            var autoImp = WaterShotEntry.ComputeImpact(800, 600, false, 500, 0);
            var rocketImp = WaterShotEntry.ComputeImpact(200, 180, true, 45, 4);
            var artyImp = WaterShotEntry.ComputeImpact(500, 400, true, 800, 3);
            var torpImp = WaterShotEntry.ComputeImpact(150, 120, true, 2000, 15);
            Check(flareImp.CraterRadius < rifleImp.CraterRadius && rifleImp.CraterRadius < autoImp.CraterRadius && autoImp.CraterRadius < rocketImp.CraterRadius && rocketImp.CraterRadius < artyImp.CraterRadius && artyImp.CraterRadius <= torpImp.CraterRadius,
                "weapon impact craters scale monotonically from flare -> rifle -> autocannon -> rocket -> artillery -> torpedo");
            Check(rifleImp.WhitecapRate * (1.0 / 60.0) >= 0.45 && rocketImp.WhitecapRate * (1.0 / 60.0) >= 0.85,
                "single-frame whitecap burst rate yields visible st.z foam after GpuWake's * dt factor");
            Check(rocketImp.CraterRadius >= 1.5 && artyImp.CraterRadius >= 2.2,
                "rocket and artillery craters meet Level 1 (dx=1.0 m) W_Shape 1.5*dx floor without area-dilution collapse");

            Vector3D blastSurf, blastUp;
            ShotImpact blastImp;
            Check(WaterShotEntry.TryComputeExplosionImpact(new Vector3D(0, 0, 997), 4.0, Vector3D.Zero, shotRadius, out blastSurf, out blastUp, out blastImp)
                && Math.Abs(blastSurf.Length() - shotRadius) < 1e-4 && blastImp.CraterDepth > 1.0 && blastImp.SplashSpeed > 20.0,
                "shallow underwater rocket detonation emits a strong water-column geyser and shockwave crater");
            Check(WaterShotEntry.TryComputeExplosionImpact(new Vector3D(0, 0, 1002), 4.0, Vector3D.Zero, shotRadius, out blastSurf, out blastUp, out blastImp)
                && blastImp.CraterDepth > 0.5,
                "low airburst/waterline hull detonation depresses the water surface below");
            Check(!WaterShotEntry.TryComputeExplosionImpact(new Vector3D(0, 0, 900), 4.0, Vector3D.Zero, shotRadius, out blastSurf, out blastUp, out blastImp),
                "deep abyss detonation (100 m under) emits no false surface geyser");
            Check(!WaterShotEntry.TryComputeExplosionImpact(new Vector3D(0, 0, 1050), 4.0, Vector3D.Zero, shotRadius, out blastSurf, out blastUp, out blastImp),
                "high-altitude mid-air missile expiration emits no false surface geyser");
            Check(!WaterShotEntry.TryComputeExplosionImpact(new Vector3D(double.NaN, 0, 997), double.PositiveInfinity, Vector3D.Zero, shotRadius, out blastSurf, out blastUp, out blastImp),
                "TryComputeExplosionImpact rejects NaN/Infinity inputs cleanly");

            // GpuWater.WakeCentre: persistent thruster/hull pressure stamps must never be yanked by distant 1-frame shot craters;
            // impulse-only stamps (e.g. player shooting from shore/jetpack) still anchor Level 0 when no persistent stamps exist.
            var wakeTestLake = new WaterLake { Name = "wake-anchor-test" };
            var thrusterStamp = new WakeStamp
            {
                A = new Vector4(0f, 0f, 2f, 2f),
                B = new Vector4(1f, 0f, 0.35f, 0f),
                C = new Vector4(2f, 0.4f, 1f, 0f)
            };
            var distantBlastStamp = new WakeStamp
            {
                A = new Vector4(150f, 0f, 3.25f, 3.25f),
                B = new Vector4(1f, 0f, 0f, -2.1f),
                C = new Vector4(75f, 0.7f, 0.95f, 0f)
            };
            var anchorWithThruster = GpuWater.WakeCentre(wakeTestLake, new System.Collections.Generic.List<WakeStamp> { thrusterStamp, distantBlastStamp }, new Vector2D(0, 0));
            Check(Math.Abs(anchorWithThruster.X) < 1e-6 && Math.Abs(anchorWithThruster.Y) < 1e-6,
                "WakeCentre stays pinned on hovering thruster stamps instead of being yanked by distant 1-frame rocket blast");
            var anchorShoreShot = GpuWater.WakeCentre(wakeTestLake, new System.Collections.Generic.List<WakeStamp> { distantBlastStamp }, new Vector2D(0, 0));
            Check(Math.Abs(anchorShoreShot.X - 150.0) < 1e-4 && Math.Abs(anchorShoreShot.Y) < 1e-4,
                "WakeCentre falls back to impulse-only shot stamp when no persistent thruster/hull stamps exist");
            GpuWater.WakeCentre(null, null, Vector2D.Zero);

            // GpuDiffuse D_FStepE classifies drops at r - Rs <= 0.0456 m (phi >= 6/33 for hc = 0.10 m) as flat foam (cls=2) and zeros velocity.
            // Verify BOTH Splashes.Entry crown drops AND delayed Worthington jet drops spawn > hc (0.10 m) above surface so both launch as cls=1 spray.
            var origPlane = HopelessWorlds.Splashes.GpuPlane;
            var origDrop = HopelessWorlds.Splashes.GpuDrop;
            double crownMinLift = double.MaxValue, jetMinLift = double.MaxValue;
            int crownDrops = 0, jetDrops = 0;
            bool inJetPhase = false;
            try
            {
                HopelessWorlds.Splashes.Clear();
                int jetsBefore = HopelessWorlds.Splashes.Jets;
                var surfAt = new Vector3D(0, 0, 60000);
                var surfUp = Vector3D.UnitZ;
                HopelessWorlds.Splashes.GpuPlane = (pa, pu, pr) => 0;
                HopelessWorlds.Splashes.GpuDrop = (rec, pos, pv) =>
                {
                    double lift = pos.Length() - surfAt.Length();
                    if (!inJetPhase) { crownDrops++; if (lift < crownMinLift) crownMinLift = lift; }
                    else { jetDrops++; if (lift < jetMinLift) jetMinLift = lift; }
                };
                HopelessWorlds.Splashes.Entry(surfAt, surfUp, 20.0, 1.2, 9.81);
                inJetPhase = true;
                for (int k = 0; k < 60; k++) HopelessWorlds.Splashes.Step(1.0 / 30.0, 9.81, pt => false);
                Check(crownDrops > 40 && crownMinLift > 0.10 && jetDrops > 10 && jetMinLift > 0.10
                    && HopelessWorlds.Splashes.Jets > jetsBefore && HopelessWorlds.Splashes.Pending == 0,
                    "Splashes.Entry crown (" + crownDrops + " drops, minLift=" + crownMinLift.ToString("0.000") + " m) and Worthington jet (" + jetDrops + " drops, minLift=" + jetMinLift.ToString("0.000") + " m) both spawn > hc (0.10 m)");

                // v0.2.14 regression guard: thruster Spray() and HullEntry() drops must ALSO spawn > hc (0.10 m) above the
                // surface so D_FStepE never freezes them as cls=2 flat foam rings on frame 1, and D_FStepE must end src==3
                // splash drops upon water re-entry instead of freezing them at vw=0 across thruster craters.
                double sprayMinLift = double.MaxValue, hullMinLift = double.MaxValue;
                int sprayDrops = 0, hullDrops = 0;
                HopelessWorlds.Splashes.GpuDrop = (rec, pos, pv) =>
                {
                    double lift = pos.Length() - surfAt.Length();
                    if (lift < sprayMinLift) sprayMinLift = lift;
                    sprayDrops++;
                };
                for (int k = 0; k < 10; k++) HopelessWorlds.Splashes.Spray(surfAt, surfUp, 35.0, 2.5, 1.0 / 60.0);
                Check(sprayDrops > 20 && sprayMinLift > 0.10,
                    "v0.2.14 Splashes.Spray thruster drops (" + sprayDrops + ", minLift=" + sprayMinLift.ToString("0.000") + " m) spawn > hc (0.10 m)");
                HopelessWorlds.Splashes.GpuDrop = (rec, pos, pv) =>
                {
                    double lift = pos.Length() - surfAt.Length();
                    if (lift < hullMinLift) hullMinLift = lift;
                    hullDrops++;
                };
                HopelessWorlds.Splashes.HullEntry(surfAt, surfUp, Vector3D.UnitX, 8.0, 0.5, 9.81);
                Check(hullDrops > 5 && hullMinLift > 0.10,
                    "v0.2.14 Splashes.HullEntry drops (" + hullDrops + ", minLift=" + hullMinLift.ToString("0.000") + " m) spawn > hc (0.10 m)");
                Check(GpuDiffuse.Source.Contains("if (src == 3u && nc != 1u)"),
                    "v0.2.14 GpuDiffuse D_FStepE kills re-entering src==3 splash/thruster drops instead of freezing cls==2 flat foam");
                Check(GpuWake.Source.Contains("jetSwirl") && GpuWake.Source.Contains("saddle"),
                    "v0.2.14 GpuWake W_Prep swirls and churns multi-thruster collision saddles");
            }
            finally
            {
                HopelessWorlds.Splashes.GpuPlane = origPlane;
                HopelessWorlds.Splashes.GpuDrop = origDrop;
                HopelessWorlds.Splashes.Clear();
            }
        }

        string sourceRoot = null;
        string testBase = AppDomain.CurrentDomain.BaseDirectory;
        foreach (var root in new[] {
            Path.GetFullPath(Path.Combine(testBase, "..", "..", "src")),
            Path.GetFullPath(Path.Combine(testBase, "..", "..", "..", "src")),
            Path.GetFullPath(Path.Combine("water", "src")),
            Path.GetFullPath(Path.Combine("tools", "RevaleTidewright-Pulsar", "water", "src")),
            Path.GetFullPath(Path.Combine("..", "..", "src")) })
            if (Directory.Exists(root)) { sourceRoot = root; break; }
        Check(sourceRoot != null, "water/src root for zero-allocation entity-query source guards");
        if (sourceRoot != null)
        {
            string wakeSources = File.ReadAllText(Path.Combine(sourceRoot, "Water", "GpuWakeSources.cs"));
            string buoyancySources = File.ReadAllText(Path.Combine(sourceRoot, "Water", "GridBuoyancy.cs"));
            Check(!wakeSources.Contains("GetTopMostEntitiesInSphere(") && !buoyancySources.Contains("GetTopMostEntitiesInSphere("),
                "wake and buoyancy sources avoid allocating GetTopMostEntitiesInSphere queries");
            Check(wakeSources.Contains("MyGamePruningStructure.GetAllTopMostEntitiesInSphere") &&
                buoyancySources.Contains("MyGamePruningStructure.GetAllTopMostEntitiesInSphere"),
                "wake and buoyancy sources use reusable pruning-structure query lists");
            Check(wakeSources.Contains("MyMissiles.Static") && wakeSources.Contains("GetAllMissilesInSphere"),
                "CollectShots queries MyMissiles.Static.GetAllMissilesInSphere so non-seeking ordnance is captured");
            Check(wakeSources.Contains("ResolveProjectileEndpoints") && wakeSources.Contains("OnProjectileRemoving") && wakeSources.Contains("OnMissileRemoved"),
                "CollectShots resolves SE 1.211 swapped projectile endpoints and hooks removal events for shallow-water and blast impacts");
            Check(wakeSources.Contains("OnProjectileRemoving -= OnProjectileRemoving") && wakeSources.Contains("OnMissileRemoved -= OnMissileRemoved"),
                "GpuWakeSources.EndSession unsubscribes projectile and missile removal hooks 1:1");
            Check(wakeSources.Contains("SafeSurfaceRadius(s, level)"),
                "TryEmitShotSplash lifts splash visuals onto the sanitized moving wave surface");
            Check(!wakeSources.Contains("BitConverter.GetBytes("),
                "GpuWakeSources avoids per-shot BitConverter.GetBytes heap allocations");
            Check(wakeSources.Contains("GameplayFrameCounter") && wakeSources.Contains("MySandboxGame.IsPaused"),
                "CollectShots is gated on unpaused simulation frames to avoid >60 FPS double-splashes and pause spam");
            Check(gpuWaterSrc.Contains("if (holdSeaWake && _wakeCentre.HasValue)") && gpuWaterSrc.Contains("GpuWakeSources.EndSession();"),
                "GpuWater tracks WakeCentre on steady-state ocean frames and calls GpuWakeSources.EndSession on unload");
            Check(!buoyancySources.Contains("Stopwatch.StartNew("),
                "GridBuoyancy avoids per-tick Stopwatch.StartNew heap allocations");
        }

        // Silona orphaned 256 m provisional ocean-tile regression: a lake-only manifest (SeaRadius = NaN) or an inland
        // scan on a sea-bearing manifest must suppress and drop any Kind=="ocean" swimmer tile primed from a saved ratio.
        {
            var lakeOnlyMan = new HopelessWorlds.Manifest
            {
                SeaRadius = double.NaN,
                LakeOwner = new byte[] { 1 },
                MaskW = 4,
                MaskH = 2,
                Mask = new byte[1]
            };
            var coastalMan = new HopelessWorlds.Manifest
            {
                SeaRadius = 60000.0,
                LakeOwner = new byte[] { 1 },
                MaskW = 8,
                MaskH = 8,
                Mask = new byte[] { 0x01, 0, 0, 0, 0, 0, 0, 0 } // only (0,0) north-west cell is ocean
            };
            Vector3D dryDir = Vector3D.Normalize(new Vector3D(0, -1, 0)); // south pole (row 7, far from row 0)
            Vector3D wetDir = Vector3D.Normalize(new Vector3D(-0.1, 0.99, 0.1)); // north pole near (0,0) = ocean
            Check(SheetLakes.ShouldSkipPrimeSavedOcean(true, lakeOnlyMan, dryDir),
                "PrimeSavedOcean skips lake-only manifest (SeaRadius = NaN)");
            Check(!SheetLakes.ShouldSkipPrimeSavedOcean(false, lakeOnlyMan, dryDir),
                "PrimeSavedOcean allows priming when ManifestOn is false");
            Check(!SheetLakes.ShouldSkipPrimeSavedOcean(true, null, dryDir),
                "PrimeSavedOcean allows priming when no manifest exists");
            Check(SheetLakes.ShouldSkipPrimeSavedOcean(true, coastalMan, dryDir),
                "PrimeSavedOcean skips inland location outside manifest ocean mask");
            Check(!SheetLakes.ShouldSkipPrimeSavedOcean(true, coastalMan, wetDir),
                "PrimeSavedOcean keeps priming over manifest ocean mask on sea-bearing planet");

            Check(SheetLakes.ShouldDropProvisionalOcean(true, lakeOnlyMan, false),
                "ShouldDropProvisionalOcean drops provisional ocean on lake-only manifest");
            Check(SheetLakes.ShouldDropProvisionalOcean(true, coastalMan, false),
                "ShouldDropProvisionalOcean drops provisional ocean when inland scan finds no sea");
            Check(!SheetLakes.ShouldDropProvisionalOcean(true, coastalMan, true),
                "ShouldDropProvisionalOcean keeps provisional ocean while manifest sea is in window awaiting Body -1 build");
            Check(!SheetLakes.ShouldDropProvisionalOcean(false, lakeOnlyMan, false),
                "ShouldDropProvisionalOcean does not drop ocean when ManifestOn is false");

            var dummySheet = new SheetLake { Wet = new bool[4] };
            var oceanSite = new Site { Kind = "ocean", Body = -2, State = "built", Note = "provisional", Lake = dummySheet };
            var lakeSite = new Site { Kind = "lake", Body = 20, State = "built", Lake = dummySheet };
            Check(!WaterBody.Drawn(oceanSite, false, true),
                "WaterBody.Drawn suppresses Kind==ocean when manifest has no sea");
            Check(WaterBody.Drawn(lakeSite, false, true),
                "WaterBody.Drawn keeps manifest lakes drawn when manifest has no sea");
            Check(WaterBody.Drawn(oceanSite, false, false),
                "WaterBody.Drawn keeps Kind==ocean on non-manifest planets");
            Check(!WaterBody.Drawn(oceanSite, true, false),
                "WaterBody.Drawn suppresses Kind==ocean once Body -1 sea tile is up");
        }

        {
            double rain01;
            AppDomain.CurrentDomain.SetData(UnderwaterState.SurfacePrecipKey, null);
            Check(!UnderwaterState.TryReadSurfaceRain(out rain01), "TryReadSurfaceRain rejects a missing slot");
            double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            var slot = new double[] { now, 0.8, 0, 1.0 };
            lock (string.Intern(UnderwaterState.SurfacePrecipKey))
                AppDomain.CurrentDomain.SetData(UnderwaterState.SurfacePrecipKey, slot);
            Check(UnderwaterState.TryReadSurfaceRain(out rain01) && Math.Abs(rain01 - 0.8) < 1e-12, "TryReadSurfaceRain reads live liquid rain");
            slot[3] = 0.0;
            Check(!UnderwaterState.TryReadSurfaceRain(out rain01), "TryReadSurfaceRain rejects non-liquid");
            slot[3] = 1.0; slot[1] = double.NaN;
            Check(!UnderwaterState.TryReadSurfaceRain(out rain01), "TryReadSurfaceRain rejects NaN rain");
            slot[1] = 0.4; slot[0] = now - 3.0;
            Check(!UnderwaterState.TryReadSurfaceRain(out rain01), "TryReadSurfaceRain rejects stale rain");
            lock (string.Intern(UnderwaterState.SurfacePrecipKey))
                AppDomain.CurrentDomain.SetData(UnderwaterState.SurfacePrecipKey, null);
        }

        // ---- 0.2.0 regressions: saved /water ocean FineShore + CoastField, Hydro hitch elimination, UnderwaterEnvironmentPass
        {
            var oceanGrid = new TangentGrid(Vector3D.Up, 60000.0, 32.0, 10);
            var oceanTile = SheetLakes.BuildOceanTile(oceanGrid, d =>
            {
                var uv = oceanGrid.UV(d);
                return 60000.0 + (uv.X - 3.5) * 4.0; // smooth sloped beach crossing at x = 3.5
            }, 60000.0);
            Check(oceanTile.FineBlocks > 0 && oceanTile.FineBlock != null && oceanTile.FineAtlas != null && oceanTile.Sub == 16 && oceanTile.Cross != null,
                "v0.2.0 BuildOceanTile populates 2 m FineShore atlas (FineBlocks=" + oceanTile.FineBlocks + ") and Cross mask for saved /water ocean");
            var stripe = new TangentGrid(Vector3D.Up, 60000.0, 32.0, 12);
            Func<Vector3D, double> beach = d => 60000.0 + stripe.UV(d).X - 6.0;
            CheckFineBlockOrder(SheetLakes.BuildOceanTile(stripe, beach, 60000), "saved ocean");
            CheckFineBlockOrder(SheetLakes.BuildBodyTile(stripe, beach, 60000, _ => true, _ => true), "manifest ocean");
            var islands = new TangentGrid(Vector3D.Up, 60000.0, 4.0, 132);
            Func<Vector3D, double> checkerboard = d =>
            {
                var uv = islands.UV(d);
                return 60000.0 + ((((int)uv.X + (int)uv.Y) & 1) == 0 ? -10 : 8);
            };
            foreach (var tile in new[] { SheetLakes.BuildOceanTile(islands, checkerboard, 60000),
                SheetLakes.BuildBodyTile(islands, checkerboard, 60000, _ => true, _ => true) })
                Check(tile.FineBlocks == GpuData.MaxFineBlocks && tile.FineBlock[66 * 133] == 1 && tile.FineBlock[0] == 0,
                    "saturated fine atlas retains the center shoreline before the raster corner");
            CheckRoomWalls();
            Check(DryRoom.WindowReachesWater(-1.2, -2f) && DryRoom.WindowReachesWater(-15, -16f)
                && !DryRoom.WindowReachesWater(-50, -2f), "signed eye depth admits waterline-crossing rooms, not dry mountain rooms");
            Check(gpuWaterSrc.Contains("IsOceanBody") && gpuShaderSrc.Contains("abs(vertex.hw_body.x) < 0.5 || abs(vertex.hw_body.x + 1.0) < 0.5"),
                "v0.2.0 CoastField t110 enabled on both manifest sea (Id==0) and saved /water ocean (Id==-1)");
            Check(gpuWaterSrc.Contains("SetSrvFast(") && gpuWaterSrc.Contains("DrawFast(") && gpuWaterSrc.Contains("Expression.Lambda"),
                "v0.2.0 GpuWater compiled Expression delegates replace per-draw MethodInfo.Invoke boxing");

            string hydSrc = ReadSrc("src", "Hydro", "Hydration.cs");
            string regSrc = ReadSrc("src", "Hydro", "Region.cs");
            string farSrc = ReadSrc("src", "Hydro", "FarWater.cs");
            string busSrc = ReadSrc("src", "Water", "WaterRenderBus.cs");
            Check(hydSrc.Contains("built.Region.SetLiquid(m);") && !hydSrc.Contains("\n            R.SetLiquid(m);"),
                "v0.2.0 Hydration runs Region.SetLiquid off Thread 1 inside Task.Run");
            Check(hydSrc.Contains("ShapeSurface.For(planet, 0)") && hydSrc.Contains("d => groundR(d) - r0"),
                "v0.2.0 Hydration passes full planet radius (r0=0) to HydrationPlan.Make and offsets Region.Bed by -r0 (no double-R0 bug)");
            Check(regSrc.Contains("if (Bed == null) Bed = ShapeSurface.For(planet, R0);") && regSrc.Contains("ServiceApplyBudgetMs"),
                "v0.2.0 Region.Attach reuses worker Bed and Region.Service enforces 2 ms time-sliced tile apply");
            Check(farSrc.Contains("_clipGroundFn") && farSrc.Contains("_clipOwnFn"),
                "v0.2.0 FarWater reuses static delegates instead of allocating per-cell LakeClip closures");
            Check(busSrc.Contains("\"Waters.UnderwaterEnv\", Owner, RenderStage.AfterTransparent, 18,"),
                "v0.2.0 Waters.UnderwaterEnv registered at AfterTransparent order 18 (before VisorGlassPass order 30)");

            // UnderwaterEnvironmentPass embedded shader + RoomMask roundtrip + compiled bytecode (/WX)
            string ueSrc = UnderwaterEnvironmentPass.LoadEmbeddedShaderSource();
            Check(!string.IsNullOrEmpty(ueSrc) && ueSrc.Contains("cbuffer UnderwaterEnvCB : register(b13)")
                && ueSrc.Contains("UE_FFT_N = 128") && ueSrc.Contains("f.x * 0.25") && ueSrc.Contains("HiZTex.Load("),
                "v0.2.0 UnderwaterEnvironment.hlsl embedded resource loads cleanly with b13 + 512x512 FFT layout + PUL-77 HiZTex.Load");
            byte[] ueVs, uePs; string ueErr;
            bool ueCompiled = UnderwaterEnvironmentPass.CompileForTest(out ueVs, out uePs, out ueErr);
            Check(ueCompiled && ueVs != null && ueVs.Length > 0 && uePs != null && uePs.Length > 0,
                "v0.2.0 UnderwaterEnvironment.hlsl compiles cleanly with /WX (vs=" + (ueVs != null ? ueVs.Length : 0) + " B, ps=" + (uePs != null ? uePs.Length : 0) + " B" + (ueErr != null ? ", err=" + ueErr : "") + ")");

            // RoomMask bit-pack roundtrip (matches HopelessWorlds.RoomMask)
            float rm0, rm1, rm2, rm3;
            HopelessWorlds.RoomMask.Pack(new Vector3(-2.5f, -1.2f, -3.0f), new Vector3(2.5f, 1.8f, 3.0f), 0.75, 10.0, out rm0, out rm1, out rm2, out rm3);
            Vector3 dMin, dMax, dRight, dFwd;
            UnderwaterEnvironmentPass.DecodeRoomMask(rm0, rm1, rm2, rm3, Vector3.Up, out dMin, out dMax, out dRight, out dFwd);
            Check(Math.Abs(dMin.X + 2.5f) < 0.06f && Math.Abs(dMax.Y - 1.8f) < 0.06f && Math.Abs(dRight.Length() - 1f) < 1e-4f && Math.Abs(dFwd.Length() - 1f) < 1e-4f,
                "v0.2.0 UnderwaterEnvironmentPass.DecodeRoomMask roundtrips RoomMask bounds & orthonormal basis");

            // GridBuoyancy.Sum shrinking travelSteps regression (no stale _sweptScratch tail summed into drag)
            {
                var fastHull = new GpuWakeSources.GridCache { Cube = 2.5, Cells = 1, KeptCells = 1 };
                fastHull.Centre.Add(Vector3D.Zero);
                fastHull.HalfSpan.Add(new Vector3D(5.0, 5.0, 5.0));
                fastHull.Fill.Add(1.0f);
                var slowHull = new GpuWakeSources.GridCache { Cube = 2.5, Cells = 1, KeptCells = 1 };
                slowHull.Centre.Add(Vector3D.Zero);
                slowHull.HalfSpan.Add(new Vector3D(1.25, 1.25, 1.25));
                slowHull.Fill.Add(1.0f);
                Func<Vector3D, WaterSample> flatWater = p => new WaterSample { Hit = true, Depth = 10.0, Up = Vector3D.Up };
                Vector3D fBase, tBase, fFast, tFast, fAfter, tAfter;
                // Clean slow pass (travelSteps == 2: speed 60 m/s * 1/60 = 1.0 m -> 1.0 / 0.625 = 2 steps)
                GridBuoyancy.Sum(slowHull, MatrixD.Identity, Vector3D.Zero, 10000.0, p => new Vector3D(60.0, 0, 0),
                    flatWater, 9.81, out fBase, out tBase, waves: false, travelUp: Vector3D.Up);
                // Fast large hull pass (travelSteps == 16: speed 600 m/s -> fills all 16 slots of _sweptScratch)
                GridBuoyancy.Sum(fastHull, MatrixD.Identity, Vector3D.Zero, 100000.0, p => new Vector3D(600.0, 0, 0),
                    flatWater, 9.81, out fFast, out tFast, waves: false, travelUp: Vector3D.Up);
                // Repeat slow pass: must match fBase identically (zero stale tail from slots 2..15)
                GridBuoyancy.Sum(slowHull, MatrixD.Identity, Vector3D.Zero, 10000.0, p => new Vector3D(60.0, 0, 0),
                    flatWater, 9.81, out fAfter, out tAfter, waves: false, travelUp: Vector3D.Up);
                Check(Math.Abs(fAfter.X - fBase.X) < 1e-6 && Math.Abs(fAfter.Y - fBase.Y) < 1e-6 && Math.Abs(fAfter.Z - fBase.Z) < 1e-6 && Math.Abs(fBase.X) > 1.0,
                    "v0.2.0 GridBuoyancy.Sum shrinking travelSteps matches clean baseline with zero stale _sweptScratch tail (base=" + fBase.X.ToString("0.0") + ", after=" + fAfter.X.ToString("0.0") + ")");
            }

            // v0.2.1 Above-waterline DryRoom window optics/brightness continuity (no stale midnight/biome FrameLight bleed)
            {
                var eutrophic = HopelessWorlds.WaterOptics.Of(HopelessWorlds.WaterType.Eutrophic);
                var ocean = HopelessWorlds.WaterOptics.Of(HopelessWorlds.WaterType.CoolOpen);
                // Poison static frame cache with stale midnight green-lake dive values
                HopelessWorlds.WaterOptics.Frame(0.035, 0.25, eutrophic);
                try
                {
                    HopelessWorlds.Optics resolved;
                    float light;
                    float rawSun = (float)HopelessWorlds.WaterOptics.DefaultSun;
                    UnderwaterEnvironmentPass.ResolveSnapshotOptics(true, ocean, Vector3.Up, Vector3.Up, rawSun, 1.0f, 0.0f, 1.0f, out resolved, out light);
                    double expectedBright, expectedDens;
                    HopelessWorlds.WaterOptics.Underwater(ocean, 0.0, 1.0, 1.0, rawSun, 1.0, MovingSurface.ScatteredLight, MovingSurface.DirectLoss, out expectedBright, out expectedDens);
                    Check(resolved.Type == HopelessWorlds.WaterType.CoolOpen && Math.Abs(light - expectedBright) < 1e-4 && light > 0.5f,
                        "v0.2.1 above-water DryRoom window resolves live ocean optics & exact depth-0 noon brightness (light=" + light.ToString("0.000") + ", expected=" + expectedBright.ToString("0.000") + ", type=" + resolved.Type + ")");

                    // Midnight check: stale bright noon dive must NOT leak into a midnight ocean window
                    HopelessWorlds.WaterOptics.Frame(expectedBright, expectedDens, ocean);
                    UnderwaterEnvironmentPass.ResolveSnapshotOptics(true, ocean, -Vector3.Up, Vector3.Up, rawSun, 1.0f, 0.0f, 1.0f, out resolved, out light);
                    double nightBright, nightDens;
                    HopelessWorlds.WaterOptics.Underwater(ocean, 0.0, 0.05, -1.0, rawSun, 1.0, MovingSurface.ScatteredLight, MovingSurface.DirectLoss, out nightBright, out nightDens);
                    Check(Math.Abs(light - nightBright) < 1e-4 && light < 0.25f,
                        "v0.2.1 above-water DryRoom midnight window ignores stale noon FrameLight (night=" + light.ToString("0.000") + ", expected=" + nightBright.ToString("0.000") + ")");
                }
                finally
                {
                    HopelessWorlds.WaterOptics.Frame(0.0, 0.0, ocean);
                }
            }
        }


        // v0.2.3 PUL-126 FarWaterLayer.ShouldCullSubmerged + BeyondSubmergedHorizon + TryReadLocalSubmerged + SameCells
        {
            Console.WriteLine("--- v0.2.3 ShouldCullSubmerged ---");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(false, 10.0, false, 0.06),
                "PUL-126 dry canyon below sea radius / dry cave (isSubmerged=false): not culled");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(false, 0.0, false, 0.06),
                "PUL-126 dry inland lake (isSubmerged=false, depth=0): not culled");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 1.0, false, 0.06),
                "PUL-126 shallow 1.0m Snell window: not culled");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 5.0, true, 0.06),
                "PUL-126 DryRoom submerged window: not culled");
            Check(HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 3.5, false, 0.06),
                "PUL-126 deep 3.5m open water kd=0.06: culled");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 3.5, false, 0.003),
                "PUL-126 deep 3.5m ultra-clear kd=0.003: not culled (safety valve)");
            Check(HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 2.5, false, 0.10),
                "PUL-126 boundary 2.5m kd=0.10: culled");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 2.49, false, 0.10),
                "PUL-126 boundary 2.49m kd=0.10: not culled (below threshold)");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, double.NaN, false, 0.10),
                "PUL-126 NaN depth: not culled");
            Check(!HopelessHydro.FarWaterLayer.ShouldCullSubmerged(true, 5.0, false, double.NaN),
                "PUL-126 NaN kd: not culled");

            // Conservative 260 m submerged horizon gate
            var eyeTest = new Vector3D(1000.0, 2000.0, 3000.0);
            Check(HopelessHydro.FarWaterLayer.BeyondSubmergedHorizon(eyeTest, eyeTest + new Vector3D(500.0, 0, 0), 35.0),
                "PUL-126 BeyondSubmergedHorizon culls distant 500m cell (radius 35m)");
            Check(!HopelessHydro.FarWaterLayer.BeyondSubmergedHorizon(eyeTest, eyeTest + new Vector3D(280.0, 0, 0), 50.0),
                "PUL-126 BeyondSubmergedHorizon retains cell at 280m whose 50m radius enters < 260m horizon");
            Check(!HopelessHydro.FarWaterLayer.BeyondSubmergedHorizon(eyeTest, eyeTest + new Vector3D(40.0, 0, 0), 10.0),
                "PUL-126 BeyondSubmergedHorizon retains nearby 40m surface cell");
            Check(!HopelessHydro.FarWaterLayer.BeyondSubmergedHorizon(eyeTest, eyeTest + new Vector3D(500.0, 0, 0), double.NaN),
                "PUL-126 BeyondSubmergedHorizon rejects NaN cellRadiusM (fail-open)");

            // TryReadLocalSubmerged lock/exact-64-bit-planet/eye-position/activeFog/DryRoom/minSigma verification
            const long sePlanetA = 3868533696819502467L;
            const long sePlanetAdjacent = 3868533696819502468L; // collides in IEEE-754 double!
            const long sePlanetNeg = -6999989728267602142L;
            double rDepth, rMinSig; bool rDry, rFog;
            HopelessWorlds.UnderwaterState.Clear();
            Check(!HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetA, eyeTest, out rDepth, out rDry, out rMinSig, out rFog),
                "PUL-126 TryReadLocalSubmerged returns false after Clear");
            HopelessWorlds.UnderwaterState.Publish(5.0, 0.4, 60000.0, sePlanetA, new Vector3(0.02f, 0.14f, 0.24f), new Vector3(0.40f, 0.06f, 0.02f), inDryRoom: true, eyePos: eyeTest, activeFog: false);
            Check(HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetA, eyeTest + new Vector3D(0.5, 0, 0), out rDepth, out rDry, out rMinSig, out rFog)
                && Math.Abs(rDepth - 5.0) < 1e-6 && rDry && !rFog && Math.Abs(rMinSig - 0.02) < 1e-5
                && !HopelessHydro.FarWaterLayer.ShouldCullSubmerged(rFog && rDepth > 0.1, rDepth, rDry, rMinSig),
                "PUL-126 TryReadLocalSubmerged matches 63-bit SE planet ID & propagates inDryRoom=true, activeFog=false & minSigma=0.02");
            Check(!HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetAdjacent, eyeTest, out rDepth, out rDry, out rMinSig, out rFog),
                "PUL-126 TryReadLocalSubmerged distinguishes adjacent 63-bit planet IDs that collide in double");
            Check(!HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetA, eyeTest + new Vector3D(10.0, 0, 0), out rDepth, out rDry, out rMinSig, out rFog),
                "PUL-126 TryReadLocalSubmerged rejects eye > 2 m from published camera");
            Check(!HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetA, new Vector3D(double.NaN, 0, 0), out rDepth, out rDry, out rMinSig, out rFog),
                "PUL-126 TryReadLocalSubmerged rejects NaN eye coordinates");
            HopelessWorlds.UnderwaterState.Publish(5.0, 0.4, 60000.0, sePlanetNeg, new Vector3(0.02f, 0.14f, 0.24f), new Vector3(0.40f, 0.06f, 0.02f), inDryRoom: false, eyePos: eyeTest, activeFog: false);
            Check(HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetNeg, eyeTest, out rDepth, out rDry, out rMinSig, out rFog)
                && !rFog && !HopelessHydro.FarWaterLayer.ShouldCullSubmerged(rFog && rDepth > 0.1, rDepth, rDry, rMinSig),
                "PUL-126 TryReadLocalSubmerged handles negative 63-bit planet ID & activeFog=false (dry cave under sea) is not culled");
            HopelessWorlds.UnderwaterState.Publish(5.0, 0.4, 60000.0, sePlanetA, new Vector3(0.02f, 0.14f, 0.24f), new Vector3(0.40f, 0.06f, 0.003f), inDryRoom: false, eyePos: eyeTest, activeFog: true);
            Check(HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetA, eyeTest, out rDepth, out rDry, out rMinSig, out rFog)
                && Math.Abs(rMinSig - 0.003) < 1e-5
                && !HopelessHydro.FarWaterLayer.ShouldCullSubmerged(rFog && rDepth > 0.1, rDepth, rDry, rMinSig),
                "PUL-126 TryReadLocalSubmerged uses min(R,G,B) so ultra-clear blue 0.003 is not masked by red 0.40");
            HopelessWorlds.UnderwaterState.Publish(5.0, 0.4, 60000.0, sePlanetA, new Vector3(0.02f, 0.14f, 0.24f), new Vector3(0.40f, 0.06f, 0.02f), inDryRoom: false, eyePos: eyeTest, activeFog: true);
            Check(HopelessWorlds.UnderwaterState.TryReadLocalSubmerged(sePlanetA, eyeTest, out rDepth, out rDry, out rMinSig, out rFog)
                && !rDry && rFog && HopelessHydro.FarWaterLayer.ShouldCullSubmerged(rFog && rDepth > 0.1, rDepth, rDry, rMinSig),
                "PUL-126 TryReadLocalSubmerged + 63-bit SE planet ID + deep ocean minSigma=0.02 open swim: culled beyond 260m");
            HopelessWorlds.UnderwaterState.Clear();

            // FarWaterLayer.SameCells exact lake-cache preservation check (tags, angles, corners)
            var fsA = new HopelessWorlds.FarSea(60000.0, (Vector3D d) => true);
            var fsB = new HopelessWorlds.FarSea(60000.0, (Vector3D d) => true);
            fsA.Cells = 1; fsA.CellTag.Add(7); fsA.CellAngle.Add(0.01);
            fsA.Corners.Add(Vector3D.UnitX); fsA.Corners.Add(Vector3D.UnitY); fsA.Corners.Add(Vector3D.UnitZ); fsA.Corners.Add(-Vector3D.UnitX);
            fsB.Cells = 1; fsB.CellTag.Add(7); fsB.CellAngle.Add(0.01);
            fsB.Corners.Add(Vector3D.UnitX); fsB.Corners.Add(Vector3D.UnitY); fsB.Corners.Add(Vector3D.UnitZ); fsB.Corners.Add(-Vector3D.UnitX);
            Check(HopelessHydro.FarWaterLayer.SameCells(fsA, fsB), "PUL-126 FarWaterLayer.SameCells matches identical lake sets");
            fsB.CellTag[0] = 8;
            Check(!HopelessHydro.FarWaterLayer.SameCells(fsA, fsB), "PUL-126 FarWaterLayer.SameCells detects tag change");
            fsB.CellTag[0] = 7; fsB.CellAngle[0] = 0.02;
            Check(!HopelessHydro.FarWaterLayer.SameCells(fsA, fsB), "PUL-126 FarWaterLayer.SameCells detects CellAngle change");
            fsB.CellAngle[0] = 0.01; fsB.Corners[2] = -Vector3D.UnitZ;
            Check(!HopelessHydro.FarWaterLayer.SameCells(fsA, fsB), "PUL-126 FarWaterLayer.SameCells detects corner change");
        }

        // v0.2.6 UnderwaterEnvironmentPass sole V5 + WaterModSuppressor + chat brand
        {
            Console.WriteLine("--- v0.2.6 underfx sole V5 / suppressor / chat ---");
            string st = UnderwaterEnvironmentPass.Status();
            Check(st.Contains("mode=v5"), "v0.2.6 underfx status reports mode=v5");
            Check(st.Contains("gpu="), "v0.2.6 underfx status reports single gpu= field");
            Check(!st.Contains("v4="), "v0.2.6 underfx status has no v4 timing field");
            Check(UnderwaterEnvironmentPass.CbVectors == 42, "v0.2.6 UnderwaterEnvironmentPass.CbVectors == 42 (BodyBurst + 3 events)");
            Check(UnderwaterEnvironmentPass.CbFloatCount == 168, "v0.2.6 CbFloatCount == 42*4");

            byte[] vs, ps; string err;
            bool okFx = UnderwaterEnvironmentPass.CompileForTest(out vs, out ps, out err);
            Check(okFx && vs != null && vs.Length > 0 && ps != null && ps.Length > 0,
                "v0.2.6 UnderwaterEnvironment V5 compiles /O3 /WX (vs=" + (vs != null ? vs.Length : 0) + " B, ps=" + (ps != null ? ps.Length : 0) + " B" + (err != null ? ", err=" + err : "") + ")");

            Check(HopelessWater.Brand.ChatName == "RevaleTidewright", "Brand.ChatName is RevaleTidewright");
            Check(HopelessHydro.Brand.ChatName == "RevaleTidewright", "Hydro Brand.ChatName is RevaleTidewright");
            Check(HopelessWater.Brand.ProductVersion == "0.2.17", "Brand.ProductVersion is 0.2.17");
            Check(HopelessHydro.Brand.ProductVersion == "0.2.17", "Hydro Brand.ProductVersion is 0.2.17");
            string pluginStatus = Plugin.Status();
            string expectedStatusPrefix = "RevaleTidewright v" + HopelessWater.Brand.ProductVersion;
            Check(pluginStatus.IndexOf(expectedStatusPrefix, StringComparison.Ordinal) == 0, "Status() starts with " + expectedStatusPrefix);
            Check(pluginStatus.IndexOf("Hopeless Water v", StringComparison.Ordinal) < 0, "Status() does not contain Hopeless Water v");

            Check(WaterModSuppressor.ShouldSuppressMod(true, false, 2200451495UL, null), "suppressor matches publishedFileId 2200451495");
            Check(WaterModSuppressor.ShouldSuppressMod(true, false, 0UL, "2200451495.sbm"), "suppressor matches 2200451495.sbm");
            Check(WaterModSuppressor.ShouldSuppressMod(true, false, 0UL, "2200451495.SBM"), "suppressor matches 2200451495.SBM ignore-case");
            Check(!WaterModSuppressor.ShouldSuppressMod(true, true, 2200451495UL, "2200451495.sbm"), "suppressor never blocks base game");
            Check(!WaterModSuppressor.ShouldSuppressMod(true, false, 1521905890UL, "1521905890.sbm"), "suppressor leaves other workshop mods");
            Check(!WaterModSuppressor.ShouldSuppressMod(false, false, 2200451495UL, "2200451495.sbm"), "suppressor disabled leaves Water Mod scripts");

            string tmpCfg = Path.Combine(Path.GetTempPath(), "RevaleTidewright-v026-" + Guid.NewGuid().ToString("N") + ".xml");
            string savedCfgPath = WaterModSuppressor.ConfigPathOverride;
            bool savedCfgFlag = WaterModSuppressor.SuppressWaterModScripts;
            try
            {
                WaterModSuppressor.ConfigPathOverride = tmpCfg;
                WaterModSuppressor.SuppressWaterModScripts = false;
                WaterModSuppressor.Save();
                WaterModSuppressor.SuppressWaterModScripts = true;
                WaterModSuppressor.Load();
                Check(WaterModSuppressor.SuppressWaterModScripts == false, "watermod config round-trip restores false");
                WaterModSuppressor.SuppressWaterModScripts = true;
                WaterModSuppressor.Save();
                WaterModSuppressor.SuppressWaterModScripts = false;
                WaterModSuppressor.Load();
                Check(WaterModSuppressor.SuppressWaterModScripts, "watermod config round-trip restores true");
            }
            finally
            {
                WaterModSuppressor.ConfigPathOverride = savedCfgPath;
                WaterModSuppressor.SuppressWaterModScripts = savedCfgFlag;
                try { if (File.Exists(tmpCfg)) File.Delete(tmpCfg); } catch { }
            }
        }


        // ---- v0.2.4 tests ----

        // ScanBodies caps at MaxWindowLakes
        {
            Console.WriteLine("--- v0.2.4 ScanBodies MaxWindowLakes cap ---");
            // Build a synthetic manifest with 60 lakes packed INSIDE the 16 km scan window around equator (0,0,-1)
            var synMan = new Manifest();
            synMan.LakeW = 2048; synMan.LakeH = 1024;
            synMan.LakeIds = new ushort[synMan.LakeW * synMan.LakeH];
            var lakes = new Manifest.Lake[60];
            for (int i = 0; i < 60; i++) { lakes[i].Level = 60000; lakes[i].Area = 2e6; }
            synMan.Lakes = lakes;
            synMan.LakeOwner = new byte[60];
            for (int i = 0; i < 60; i++) synMan.LakeOwner[i] = 1;
            // Around lon=0 (i=1024), lat=0 (j=512): 16 km on R=60km is ~0.266 rad -> ~86 px in LakeW, ~86 px in LakeH.
            // Pack 10 x 6 distinct 3x3 lakes within +-35 px of (1024, 512) so ALL 60 fall strictly inside the scan window!
            for (int i = 0; i < 60; i++)
            {
                int bx = 1024 - 30 + (i % 10) * 6;
                int by = 512 - 18 + (i / 10) * 6;
                for (int dy = 0; dy < 3; dy++) for (int dx = 0; dx < 3; dx++)
                {
                    int px = bx + dx, py = by + dy;
                    synMan.LakeIds[py * synMan.LakeW + px] = (ushort)(i + 1);
                }
            }
            var pdir = new Vector3D(0, 0, -1);
            var bodies = SheetLakes.ScanBodies(synMan, pdir, 60000.0);
            int lakeCount = bodies.Count(b => b.Body >= 0);
            Check(lakeCount == SheetLakes.MaxWindowLakes, "v0.2.4 ScanBodies caps 60 in-window lakes to exact " + SheetLakes.MaxWindowLakes + " (got " + lakeCount + ")");
            // Sea (Body -1) must be preserved if present
            synMan.SeaOwner = 1; synMan.SeaRadius = 60000;
            synMan.Mask = new byte[(synMan.LakeW * synMan.LakeH + 7) / 8];
            for (int i = 0; i < synMan.Mask.Length; i++) synMan.Mask[i] = 0xFF;
            synMan.MaskW = synMan.LakeW; synMan.MaskH = synMan.LakeH;
            var bodiesWithSea = SheetLakes.ScanBodies(synMan, pdir, 60000.0);
            int seaCount = bodiesWithSea.Count(b => b.Body == -1);
            int lakeCount2 = bodiesWithSea.Count(b => b.Body >= 0);
            Check(seaCount == 1, "v0.2.4 ScanBodies preserves sea (got " + seaCount + ")");
            Check(lakeCount2 == SheetLakes.MaxWindowLakes, "v0.2.4 ScanBodies caps lakes to exact " + SheetLakes.MaxWindowLakes + " even with sea (got " + lakeCount2 + ")");
        }

        // LakeInFrustum (identity, rotated yaw/pitch/roll cameras, and 70/90 deg FOV edge lakes)
        {
            Console.WriteLine("--- v0.2.4 LakeInFrustum ---");
            double tan70 = Math.Tan(35.0 * Math.PI / 180.0); // 70 deg vertical FOV
            double tan90 = Math.Tan(45.0 * Math.PI / 180.0); // 90 deg vertical FOV
            double aspect = 16.0 / 9.0;
            // Camera world matrix (SE convention: view.Forward = -Row3, view.Right = Row1, view.Up = Row2)
            var view = MatrixD.Identity;
            Check(GpuData.LakeInFrustum(new Vector3D(0, 0, -5000), 500, view, tan70, aspect), "v0.2.4 LakeInFrustum: front lake visible");
            Check(!GpuData.LakeInFrustum(new Vector3D(0, 0, 5000), 500, view, tan70, aspect), "v0.2.4 LakeInFrustum: behind-camera lake culled");
            Check(!GpuData.LakeInFrustum(new Vector3D(20000, 0, -100), 200, view, tan70, aspect), "v0.2.4 LakeInFrustum: far-off-axis lake culled");
            // Edge lakes at 70 deg & 90 deg FOV (must NOT be over-culled!)
            Check(GpuData.LakeInFrustum(new Vector3D(1000, 0, -1000), 200, view, tan70, aspect), "v0.2.4 LakeInFrustum: 70-deg FOV on-screen edge (1000,0,-1000) visible");
            Check(GpuData.LakeInFrustum(new Vector3D(1400, 0, -1000), 200, view, tan70, aspect), "v0.2.4 LakeInFrustum: 70-deg FOV margin edge visible");
            Check(!GpuData.LakeInFrustum(new Vector3D(2500, 0, -1000), 200, view, tan70, aspect), "v0.2.4 LakeInFrustum: 70-deg FOV well outside edge culled");
            Check(GpuData.LakeInFrustum(new Vector3D(1700, 0, -1000), 100, view, tan90, aspect), "v0.2.4 LakeInFrustum: 90-deg FOV on-screen edge visible");
            Check(!GpuData.LakeInFrustum(new Vector3D(3500, 0, -1000), 100, view, tan90, aspect), "v0.2.4 LakeInFrustum: 90-deg FOV far outside edge culled");
            // Rotated cameras (catches row-vs-column transpose bugs like M13/M23/M33!)
            var yawPosX = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Right, Vector3D.Up);
            Check(GpuData.LakeInFrustum(new Vector3D(5000, 0, 0), 400, yawPosX, tan70, aspect), "v0.2.4 LakeInFrustum: yaw +X sees lake at (+5000,0,0)");
            Check(!GpuData.LakeInFrustum(new Vector3D(-5000, 0, 0), 400, yawPosX, tan70, aspect), "v0.2.4 LakeInFrustum: yaw +X culls lake behind at (-5000,0,0)");
            Check(!GpuData.LakeInFrustum(new Vector3D(0, 0, -5000), 400, yawPosX, tan70, aspect), "v0.2.4 LakeInFrustum: yaw +X culls lake off-side at (0,0,-5000)");
            var yawBack = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Backward, Vector3D.Up);
            Check(GpuData.LakeInFrustum(new Vector3D(0, 0, 5000), 400, yawBack, tan70, aspect), "v0.2.4 LakeInFrustum: yaw 180 (+Z) sees lake at (0,0,+5000)");
            Check(!GpuData.LakeInFrustum(new Vector3D(0, 0, -5000), 400, yawBack, tan70, aspect), "v0.2.4 LakeInFrustum: yaw 180 (+Z) culls lake behind at (0,0,-5000)");
            var pitchUp = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Normalize(new Vector3D(0, 1, -1)), Vector3D.Normalize(new Vector3D(0, 1, 1)));
            Check(GpuData.LakeInFrustum(new Vector3D(0, 4000, -4000), 300, pitchUp, tan70, aspect), "v0.2.4 LakeInFrustum: pitch +45 sees lake along forward");
            Check(!GpuData.LakeInFrustum(new Vector3D(0, -4000, -4000), 300, pitchUp, tan70, aspect), "v0.2.4 LakeInFrustum: pitch +45 culls lake 90 deg below");
            var roll30 = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Forward, Vector3D.Normalize(new Vector3D(0.5, 0.8660254, 0)));
            Check(GpuData.LakeInFrustum(roll30.Right * 900 + roll30.Forward * 1000, 200, roll30, tan70, aspect), "v0.2.4 LakeInFrustum: roll 30 sees rolled-right edge lake");
            Check(!GpuData.LakeInFrustum(roll30.Up * 2500 + roll30.Forward * 1000, 200, roll30, tan70, aspect), "v0.2.4 LakeInFrustum: roll 30 culls far rolled-up lake");
        }

        // ChoppyFor low-gravity damping
        {
            Console.WriteLine("--- v0.2.4 ChoppyFor low-gravity ---");
            double earthChoppy = FftSea.ChoppyFor(20.0, 9.81);
            double earthRef = FftSea.ChoppyFor(20.0);
            Check(Math.Abs(earthChoppy - earthRef) < 1e-12, "v0.2.4 FftSea.ChoppyFor(u10, 9.81) == ChoppyFor(u10) exactly (got diff=" + Math.Abs(earthChoppy - earthRef) + ")");
            double marsChoppy = FftSea.ChoppyFor(20.0, 3.73);
            Check(marsChoppy < earthChoppy, "v0.2.4 FftSea.ChoppyFor(u10, 3.73) < ChoppyFor(u10, 9.81) (" + marsChoppy.ToString("0.000") + " < " + earthChoppy.ToString("0.000") + ")");
            double wsEarth = WaveSet.ChoppyFor(20.0, 9.81);
            double wsRef = WaveSet.ChoppyFor(20.0);
            Check(Math.Abs(wsEarth - wsRef) < 1e-12, "v0.2.4 WaveSet.ChoppyFor(u10, 9.81) == ChoppyFor(u10) exactly");
            double wsMars = WaveSet.ChoppyFor(20.0, 3.73);
            Check(wsMars < wsEarth, "v0.2.4 WaveSet.ChoppyFor(u10, 3.73) < ChoppyFor(u10, 9.81) (" + wsMars.ToString("0.000") + " < " + wsEarth.ToString("0.000") + ")");
        }

        // FogShader composable patch methods
        {
            Console.WriteLine("--- v0.2.4 FogShader composable patches ---");
            // PatchFogInclude: null-safe, idempotent
            Check(FogShader.PatchFogInclude(null) == null, "v0.2.4 PatchFogInclude(null) returns null");
            string fogSrc = "float3 Fog(float3 color, float3 fogColor, float dist, float fogMultiplier)\n{\n    float b = frame_.Fog.density;\n    float fog0 = fogMultiplier * FogUniform(dist, b);\n    return lerp(color, fogColor, fog0);\n}\n#endif";
            string fogPatched = FogShader.PatchFogInclude(fogSrc);
            Check(fogPatched.Contains(FogShader.Marker), "v0.2.4 PatchFogInclude inserts marker");
            string fogDouble = FogShader.PatchFogInclude(fogPatched);
            Check(ReferenceEquals(fogDouble, fogPatched) || fogDouble == fogPatched, "v0.2.4 PatchFogInclude is idempotent");
            // PatchLightDir: idempotent
            string lightSrc = "output = Fog(shaded, input.depth);";
            string lightPatched = FogShader.PatchLightDir(lightSrc);
            Check(lightPatched.Contains("HW_FogWater("), "v0.2.4 PatchLightDir inserts HW_FogWater");
            string lightDouble = FogShader.PatchLightDir(lightPatched);
            Check(lightDouble == lightPatched, "v0.2.4 PatchLightDir is idempotent");
            // PatchAtmosphereGBuffer: idempotent + inside __pixel_shader
            string atmoSrc = "void __pixel_shader(float4 svPos : SV_Position, out float4 output : SV_Target0)\n{\n#ifdef SKIP_FOG\n    if(input.native_depth > 0)\n        discard;\n#endif\n    output = ComputeAtmosphere(input.V, input.position, dir, input.depth, input.native_depth, PASS_COUNT);\n}";
            string atmoPatched = FogShader.PatchAtmosphereGBuffer(atmoSrc);
            Check(atmoPatched.Contains("HW_WaterAtmosphereWeight"), "v0.2.4 PatchAtmosphereGBuffer inserts HW_WaterAtmosphereWeight");
            string atmoDouble = FogShader.PatchAtmosphereGBuffer(atmoPatched);
            Check(atmoDouble == atmoPatched, "v0.2.4 PatchAtmosphereGBuffer is idempotent");
            // PatchAtmosphereGBuffer with RevRenderEngine helper definition ABOVE __pixel_shader + call INSIDE
            string atmoRevSrc = "float3 RevApplyOrbitalAtmospherePolish(float3 rgb)\n{\n    return rgb;\n}\nvoid __pixel_shader(float4 svPos : SV_Position, out float4 output : SV_Target0)\n{\n#ifdef SKIP_FOG\n    if(input.native_depth > 0)\n        discard;\n#endif\n    output = ComputeAtmosphere(input.V, input.position, dir, input.depth, input.native_depth, PASS_COUNT);\n    output.rgb = RevApplyOrbitalAtmospherePolish(output.rgb);\n}";
            string atmoRevPatched = FogShader.PatchAtmosphereGBuffer(atmoRevSrc);
            int psIdx = atmoRevPatched.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
            int weightIdx = atmoRevPatched.IndexOf("HW_WaterAtmosphereWeight", StringComparison.Ordinal);
            int polishCallIdx = atmoRevPatched.IndexOf("output.rgb = RevApplyOrbitalAtmospherePolish(", psIdx, StringComparison.Ordinal);
            Check(psIdx > 0 && polishCallIdx > psIdx && weightIdx > polishCallIdx,
                "v0.2.4 PatchAtmosphereGBuffer places HW_WaterAtmosphereWeight strictly inside __pixel_shader AFTER RevApplyOrbitalAtmospherePolish call (never in helper def)");
            // PatchAtmosphereGBuffer atomic fail-open when ComputeAtmosphere anchor is missing
            string atmoBroken = "void __pixel_shader(float4 svPos : SV_Position, out float4 output : SV_Target0)\n{\n#ifdef SKIP_FOG\n    if(input.native_depth > 0)\n        discard;\n#endif\n    output = float4(0,0,0,0);\n}";
            string atmoFailOpen = FogShader.PatchAtmosphereGBuffer(atmoBroken);
            Check(atmoFailOpen == atmoBroken && !atmoFailOpen.Contains("HW_IsWaterFog"),
                "v0.2.4 PatchAtmosphereGBuffer fails open atomically when output anchor is missing (no partial depth reset)");
            // PatchHideDistantVoxel: idempotent
            string voxSrc = "    Dither(pixel.screen_position.xyz, pixel.custom_alpha);\nvoid pixel_program(PixelInterface pixel\n{\n}";
            string voxPatched = FogShader.PatchHideDistantVoxel(voxSrc);
            Check(voxPatched.Contains("HW_HideDistantVoxel"), "v0.2.4 PatchHideDistantVoxel inserts HW_HideDistantVoxel");
            string voxDouble = FogShader.PatchHideDistantVoxel(voxPatched);
            Check(voxDouble == voxPatched, "v0.2.4 PatchHideDistantVoxel is idempotent");
            // BusOwned flag
            Check(!FogShader.BusOwned, "v0.2.4 FogShader.BusOwned defaults to false");
            // v0.2.5: Pixels.CompilePrefix MUST attach at Priority.High (600 > RevRenderBus Priority.Normal 400) so Waters.FogPerChannel
            // on Lighting/Fog.hlsli never shadows Transparent/Billboards.hlsl (which includes Fog.hlsli via oit/Globals.hlsli).
            string pixelsSrc = ReadSrc("src", "Worlds", "Pixels.cs");
            Check(pixelsSrc.Contains("priority = CompilePrefixPriority") && pixelsSrc.Contains("FogShader.BusOwned && _compile11 != null"),
                "v0.2.5 Pixels.CompilePrefix attaches at CompilePrefixPriority ahead of RevRenderBus and skips redundant bus menu flatten");
            Check(Pixels.CompilePrefixPriority == 600, "v0.2.5 Pixels.CompilePrefixPriority == Priority.High (600 > Priority.Normal 400)");
            Wave15ShaderChecks.CompileComposedPatches(Check);
        }

        // PrepareGpuAndShore (bit-exact vs reference nested-loop formula for ShorePad 1 and 2)
        {
            Console.WriteLine("--- v0.2.4 PrepareGpuAndShore ---");
            foreach (int testPad in new[] { 1, 2 })
            {
                int gn = 16; double cell = 32.0;
                var g = new TangentGrid(Vector3D.Up, 60000.0, cell, gn);
                var L = new SheetLake { Grid = g, Ground = new float[gn * gn], Level = 5.0f, Sub = 8, ShorePad = testPad };
                L.Wet = new bool[gn * gn]; L.Ring = new bool[gn * gn]; L.Band = new bool[gn * gn]; L.Cross = new bool[gn * gn];
                for (int y = 4; y < 12; y++) for (int x = 4; x < 12; x++) { L.Wet[x + gn * y] = true; L.Ground[x + gn * y] = -2.0f; }
                for (int y = 3; y < 13; y++) for (int x = 3; x < 13; x++) if (!L.Wet[x + gn * y]) { L.Ring[x + gn * y] = true; L.Band[x + gn * y] = true; L.Cross[x + gn * y] = (x + y) % 2 == 0; }
                L.Band[5 + gn * 5] = true; // wet interior band cell
                long fn = (long)gn * L.Sub;
                for (int y = 26; y < 98; y += 3) for (int x = 26; x < 98; x += 3) L.FineWet.Add(x + fn * y);
                L.FineRing.Add(24 + fn * 25);
                L.FineTuck = new HashSet<long> { 23 + fn * 24, 99 + fn * 99 };
                L.WetCells = 64; L.RingCells = 36;
                L.PrepareGpuAndShore();
                Check(L.PrebuiltShore != null, "v0.2.4 PrepareGpuAndShore(pad=" + testPad + ") populates PrebuiltShore");
                Check(L.GpuGroundBytes != null && L.GpuGroundBytes.Length == gn * gn * 2 * 4, "v0.2.4 PrepareGpuAndShore populates GpuGroundBytes");
                Check(L.GpuWetBytes != null && L.GpuWetBytes.Length == gn * gn * 2 * 4, "v0.2.4 PrepareGpuAndShore populates GpuWetBytes");

                // Compute exact reference nested-loop wet bitmask and verify byte-for-byte identity
                int S = L.Sub;
                var refWet = new uint[gn * gn * 2];
                for (int i = 0; i < gn * gn; i++)
                {
                    ulong bits;
                    if (!L.Band[i]) bits = (L.Wet[i] || L.Ring[i]) ? ulong.MaxValue : 0UL;
                    else if (!L.Wet[i] && !L.Cross[i]) bits = 0UL;
                    else
                    {
                        bits = 0UL;
                        int cx0 = i % gn, cy0 = i / gn;
                        long baseFx = (long)cx0 * S, baseFy = (long)cy0 * S;
                        for (int by = 0; by < 8; by++)
                        {
                            int fy0 = (by * S) / 8 - testPad;
                            int fy1 = Math.Max((by * S) / 8, ((by + 1) * S - 1) / 8) + testPad;
                            for (int bx = 0; bx < 8; bx++)
                            {
                                int fx0 = (bx * S) / 8 - testPad;
                                int fx1 = Math.Max((bx * S) / 8, ((bx + 1) * S - 1) / 8) + testPad;
                                bool hit = false;
                                for (int dy = fy0; dy <= fy1 && !hit; dy++)
                                {
                                    long gfy = baseFy + dy;
                                    if (gfy < 0 || gfy >= fn) continue;
                                    int cy = (int)(gfy / S);
                                    for (int dx = fx0; dx <= fx1; dx++)
                                    {
                                        long gfx = baseFx + dx;
                                        if (gfx < 0 || gfx >= fn) continue;
                                        int cx = (int)(gfx / S);
                                        int ci = cx + gn * cy;
                                        if (!L.Band[ci]) { if (L.Wet[ci] || L.Ring[ci]) { hit = true; break; } }
                                        else if (L.Wet[ci] || L.Cross[ci])
                                        {
                                            long fk = gfx + fn * gfy;
                                            if (L.FineWet.Contains(fk) || L.FineRing.Contains(fk) || L.FineTuck.Contains(fk)) { hit = true; break; }
                                        }
                                    }
                                }
                                if (hit) bits |= 1UL << ((by << 3) | bx);
                            }
                        }
                    }
                    refWet[2 * i] = (uint)(bits & 0xFFFFFFFFUL);
                    refWet[2 * i + 1] = (uint)(bits >> 32);
                }
                var refBytes = new byte[refWet.Length * 4];
                System.Buffer.BlockCopy(refWet, 0, refBytes, 0, refBytes.Length);
                int mismatches = 0;
                for (int i = 0; i < refBytes.Length; i++) if (refBytes[i] != L.GpuWetBytes[i]) mismatches++;
                Check(mismatches == 0, "v0.2.4 PrepareGpuAndShore(pad=" + testPad + ") matches reference bitmask bit-for-bit (mismatches=" + mismatches + ")");
                // I3: verify GpuGroundIceVersion tracks IceVersion and PackGpuGround updates ice bytes
                Check(L.GpuGroundIceVersion == L.IceVersion, "v0.2.4 PrepareGpuAndShore records GpuGroundIceVersion == IceVersion");
                L.Ice = new float[gn * gn];
                L.Ice[0] = 0.75f;
                L.IceVersion = 5;
                Check(L.GpuGroundIceVersion != L.IceVersion, "v0.2.4 bumping IceVersion marks GpuGroundBytes stale");
                L.PackGpuGround();
                float repackedIce = BitConverter.ToSingle(L.GpuGroundBytes, 4);
                Check(L.GpuGroundIceVersion == 5 && Math.Abs(repackedIce - 0.75f) < 1e-6f,
                    "v0.2.4 PackGpuGround refreshes GpuGroundBytes ice channel and syncs GpuGroundIceVersion");
            }
        }

        // v0.2.7 WaterSurfaceMap: 2-cascade atlas, multi-elevation lakes, dry valley preservation, 1-texel shoreline dilation, Hydro region & 64-bit PlanetId
        {
            Console.WriteLine("--- v0.2.7 WaterSurfaceMap ---");
            const long livePlanetId = 910000000000000011L;
            const double refR = 49470.0;
            Vector3D centre = Vector3D.Zero;
            Vector3D up, e1, e2;
            WaterSurfaceMap.BuildTangentBasis(Vector3D.Up, out up, out e1, out e2);

            // Two multi-elevation manifest lakes on the same planet:
            //   Lake A (near, centered at u=-40, v=0): Level = +80 m (R = 49,550 m)
            //   Lake B (near, centered at u=+60, v=0): Level = +180 m (R = 49,650 m)
            //   Dry valley sits between them around u=+10, v=0 (MUST remain DrySentinel!)
            var gA = new TangentGrid(Vector3D.Normalize(up * refR + e1 * (-40.0)), refR, 8.0, 16);
            var sA = new SheetLake { Grid = gA, Ground = new float[16 * 16], Level = 80.0f, Wet = new bool[16 * 16] };
            for (int y = 5; y <= 10; y++) for (int x = 5; x <= 10; x++) sA.Wet[x + 16 * y] = true;
            var lakeA = new WaterLake { Name = "lake 11", Sheet = sA, Centre = centre, PlanetId = livePlanetId, Body = 11 };

            var gB = new TangentGrid(Vector3D.Normalize(up * refR + e1 * (+60.0)), refR, 8.0, 16);
            var sB = new SheetLake { Grid = gB, Ground = new float[16 * 16], Level = 180.0f, Wet = new bool[16 * 16] };
            for (int y = 5; y <= 10; y++) for (int x = 5; x <= 10; x++) sB.Wet[x + 16 * y] = true;
            var lakeB = new WaterLake { Name = "lake 12", Sheet = sB, Centre = centre, PlanetId = livePlanetId, Body = 12 };

            // Distant Lake C via manifest fallback in Far cascade at (u=0, v=-900 m): R = 49,780 m (+310 m)
            Func<Vector3D, bool, double> farManifest = (dir, allowSea) =>
            {
                Vector3D p = dir * refR;
                double pu = Vector3D.Dot(p, e1), pv = Vector3D.Dot(p, e2);
                if (Math.Abs(pu) <= 150.0 && Math.Abs(pv + 900.0) <= 150.0) return refR + 310.0;
                return double.NegativeInfinity;
            };

            var wmAtlas = new float[WaterSurfaceMap.AtlasWidth * WaterSurfaceMap.AtlasHeight];
            var wmScratch = new float[WaterSurfaceMap.GridSize * WaterSurfaceMap.GridSize];
            var wmMeta = new float[WaterSurfaceMap.MetaLength];

            bool anyWet = WaterSurfaceMap.BakeInto(
                wmAtlas, wmScratch, wmMeta,
                livePlanetId, centre, refR,
                up, e1, e2,
                0.0, 0.0, 0.0, 0.0,
                new[] { lakeA, lakeB }, farManifest, null);

            Check(anyWet && wmMeta[15] > 0.5f, "v0.2.7 WaterSurfaceMap BakeInto finds wet texels and sets validFlag=1");
            long decodedPid;
            Check(WaterSurfaceMap.TryDecodePlanetId(wmMeta, 20, out decodedPid) && decodedPid == livePlanetId,
                "v0.2.7 WaterSurfaceMap 64-bit PlanetId round-trips exact live planet ID (" + decodedPid + ")");
            Check(Math.Abs(wmMeta[2] - 1f / 512f) < 1e-7f && wmMeta[3] == 256f && Math.Abs(wmMeta[6] - 1f / 4096f) < 1e-8f && wmMeta[7] == 2048f,
                "v0.2.7 WaterSurfaceMap Near/Far cascade metadata spans match contract");
            Check(wmMeta[11] == (float)refR && wmMeta[19] == 4f && wmMeta[23] == 32f,
                "v0.2.7 WaterSurfaceMap refRadius & texel sizes match contract");

            // Near cascade lookup helper (exact match with WeatherCommon.hlsli SampleWaterSurfaceMapRadius)
            Func<double, double, float> sampleNear = (su, sv) =>
            {
                int ix = Math.Max(0, Math.Min(127, (int)Math.Floor((su / 512.0 + 0.5) * 128.0)));
                int iy = Math.Max(0, Math.Min(127, (int)Math.Floor((sv / 512.0 + 0.5) * 128.0)));
                return wmAtlas[iy * WaterSurfaceMap.AtlasWidth + ix];
            };
            Func<double, double, float> sampleFar = (su, sv) =>
            {
                int ix = Math.Max(0, Math.Min(127, (int)Math.Floor((su / 4096.0 + 0.5) * 128.0)));
                int iy = Math.Max(0, Math.Min(127, (int)Math.Floor((sv / 4096.0 + 0.5) * 128.0)));
                return wmAtlas[iy * WaterSurfaceMap.AtlasWidth + (128 + ix)];
            };

            float hA = sampleNear(-40.0, 0.0);
            float hB = sampleNear(+60.0, 0.0);
            float hDryBetween = sampleNear(+10.0, 0.0);
            float hFarC = sampleFar(0.0, -900.0);
            float hFarDry = sampleFar(+1000.0, +1000.0);

            Check(Math.Abs(hA - 80.0f) < 1e-3f, "v0.2.7 Lake A Near texel holds exact +80 m height (got " + hA + ")");
            Check(Math.Abs(hB - 180.0f) < 1e-3f, "v0.2.7 Lake B Near texel holds exact +180 m height (got " + hB + ")");
            Check(hDryBetween < WaterSurfaceMap.WetThreshold, "v0.2.7 Dry valley between perched lakes stays DrySentinel (got " + hDryBetween + ")");
            Check(Math.Abs(hFarC - 310.0f) < 1e-3f, "v0.2.7 Distant Lake C Far cascade holds exact +310 m height (got " + hFarC + ")");
            Check(hFarDry < WaterSurfaceMap.WetThreshold, "v0.2.7 Far dry region stays DrySentinel (got " + hFarDry + ")");

            // Verify 1-texel shoreline dilation covers dry texel immediately bordering Lake A without leaking 2 texels out
            int edgeIx = -1;
            int midY = 64;
            for (int ix = 54; ix < 66; ix++)
            {
                if (wmAtlas[midY * WaterSurfaceMap.AtlasWidth + ix] > WaterSurfaceMap.WetThreshold) edgeIx = ix;
            }
            Check(edgeIx >= 54 && edgeIx < 65 && wmAtlas[midY * WaterSurfaceMap.AtlasWidth + edgeIx + 1] < WaterSurfaceMap.WetThreshold,
                "v0.2.7 1-texel shoreline dilation terminates cleanly at dry shore border (edgeIx=" + edgeIx + ")");

            // Verify dry planet sets validFlag = 0
            bool emptyWet = WaterSurfaceMap.BakeInto(wmAtlas, wmScratch, wmMeta, livePlanetId, centre, refR, up, e1, e2, 0, 0, 0, 0, new WaterLake[0], null, null);
            Check(!emptyWet && wmMeta[15] == 0f, "v0.2.7 Dry planet returns anyWet=false and validFlag=0");
        }

        // v0.2.8 UnderwaterEnvironmentPass shader disk cache + background precompile
        {
            Console.WriteLine("--- v0.2.8 UnderwaterEnvironment shader cache ---");
            string ueSrc = UnderwaterEnvironmentPass.LoadEmbeddedShaderSource();
            Check(!string.IsNullOrEmpty(ueSrc), "v0.2.8 embedded UnderwaterEnvironment source loads");
            var flags = SharpDX.D3DCompiler.ShaderFlags.OptimizationLevel3 | SharpDX.D3DCompiler.ShaderFlags.WarningsAreErrors;
            string keyA = UnderwaterEnvironmentPass.ComputeCacheKey(ueSrc, "ps_main", "ps_5_0", flags);
            string keyB = UnderwaterEnvironmentPass.ComputeCacheKey(ueSrc + "\n", "ps_main", "ps_5_0", flags);
            Check(keyA != keyB && keyA.Length == 64 && keyB.Length == 64,
                "v0.2.8 ComputeCacheKey sensitive to preprocessed source (64-char hex SHA-256)");

            byte[] vsBin, psBin; string compileErr;
            Check(UnderwaterEnvironmentPass.CompileForTest(out vsBin, out psBin, out compileErr)
                && vsBin != null && vsBin.Length > 16 && psBin != null && psBin.Length > 16,
                "v0.2.8 CompileForTest still produces bytecode for cache payload");

            string tempCache = Path.Combine(Path.GetTempPath(), "RevaleTidewrightCacheTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempCache);
            try
            {
                string psKey = UnderwaterEnvironmentPass.ComputeCacheKey(ueSrc, "ps_main", "ps_5_0", flags);
                Check(UnderwaterEnvironmentPass.TryWriteDiskCache(tempCache, psKey, psBin), "v0.2.8 TryWriteDiskCache succeeds in temp dir");
                byte[] roundtrip;
                Check(UnderwaterEnvironmentPass.TryReadDiskCache(tempCache, psKey, out roundtrip)
                    && roundtrip != null && roundtrip.Length == psBin.Length,
                    "v0.2.8 TryReadDiskCache returns payload length match");
                bool bytesExact = true;
                if (roundtrip != null)
                    for (int i = 0; i < psBin.Length; i++) if (roundtrip[i] != psBin[i]) { bytesExact = false; break; }
                Check(bytesExact, "v0.2.8 disk cache roundtrip byte-exact");

                byte[] badMagic = (byte[])psBin.Clone();
                File.WriteAllBytes(Path.Combine(tempCache, "badmagic.dxbc"), badMagic);
                byte[] ignored;
                Check(!UnderwaterEnvironmentPass.TryReadDiskCache(tempCache, "badmagic", out ignored),
                    "v0.2.8 corrupted cache (raw DXBC without RTSC header) rejected");

                string truncPath = Path.Combine(tempCache, "trunc.dxbc");
                byte[] goodFile = File.ReadAllBytes(Path.Combine(tempCache, psKey + ".dxbc"));
                File.WriteAllBytes(truncPath, goodFile.Length > 50 ? goodFile.Take(40).ToArray() : goodFile);
                Check(!UnderwaterEnvironmentPass.TryReadDiskCache(tempCache, "trunc", out ignored),
                    "v0.2.8 truncated RTSC file rejected");
            }
            finally
            {
                try { Directory.Delete(tempCache, true); } catch (Exception) { }
            }

            UnderwaterEnvironmentPass.StartPrecompile();
            bool ready = false;
            for (int i = 0; i < 120 && !ready; i++)
            {
                ready = UnderwaterEnvironmentPass.HasPrecompiledBytecode;
                if (!ready) Thread.Sleep(250);
            }
            Check(ready, "v0.2.8 StartPrecompile completes off-thread (HasPrecompiledBytecode within 30s)");
        }

        // v0.2.8 UnderwaterAudioFilter VRage.Audio.dll resolution (fixes VRage.dll vs VRage.Audio.dll bug)
        {
            Console.WriteLine("--- v0.2.8 UnderwaterAudioFilter VRage.Audio resolution ---");
            string seBin = @"z:\steam\steamapps\common\SpaceEngineers\Bin64";
            string audioDll = Path.Combine(seBin, "VRage.Audio.dll");
            if (File.Exists(audioDll))
            {
                ResolveEventHandler resolver = (s, e) =>
                {
                    string name = new System.Reflection.AssemblyName(e.Name).Name + ".dll";
                    string candidate = Path.Combine(seBin, name);
                    return File.Exists(candidate) ? System.Reflection.Assembly.LoadFrom(candidate) : null;
                };
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    System.Reflection.Assembly.LoadFrom(audioDll);
                    Type xaudioType, cueBankType, poolType, msvType;
                    bool resolved = HopelessWorlds.UnderwaterAudioFilter.ResolveLoadedAudioTypes(out xaudioType, out cueBankType, out poolType, out msvType);
                    Check(resolved && xaudioType != null && cueBankType != null && poolType != null && msvType != null,
                        "v0.2.8 UnderwaterAudioFilter resolves MyXAudio2/MyCueBank/MySourceVoicePool/MySourceVoice from VRage.Audio.dll");
                    const System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    Check(xaudioType != null && xaudioType.GetField("m_cueBank", bf) != null, "v0.2.8 MyXAudio2.m_cueBank found");
                    Check(cueBankType != null && cueBankType.GetField("m_voiceSoundPools", bf) != null, "v0.2.8 MyCueBank.m_voiceSoundPools found");
                    Check(poolType != null && poolType.GetField("m_allVoices", bf) != null, "v0.2.8 MySourceVoicePool.m_allVoices found");
                    Check(msvType != null && msvType.GetField("m_owner", bf) != null && msvType.GetField("m_voice", bf) != null,
                        "v0.2.8 MySourceVoice.m_owner + m_voice found");
                    Check(msvType != null && msvType.GetMethod("SetVolume", bf, null, new[] { typeof(float) }, null) != null,
                        "v0.2.8 MySourceVoice.SetVolume(float) found for Harmony postfix");
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            Check(HopelessWorlds.UnderwaterAudioFilter.ComputeCutoffHz(1f, 0.0) < 400f
                && HopelessWorlds.UnderwaterAudioFilter.ComputeCutoffHz(1f, 15.0) < 250f
                && HopelessWorlds.UnderwaterAudioFilter.ComputeVolumeScale(1f, 0.0) < 0.55f
                && HopelessWorlds.UnderwaterAudioFilter.ComputeVolumeScale(1f, 15.0) < 0.35f,
                "v0.2.8 UnderwaterAudioFilter cutoff (360->220 Hz) and volume scale (0.48->0.30) match spec");
        }

        // v0.2.9 Full WaterModAPI v22 + Gameplay Suite + Config + Helpers
        {
            Console.WriteLine("--- v0.2.9 WaterModAPI v22 & Gameplay Suite ---");
            // 1. TidewrightConfig XML roundtrip + backward compat + companion auto-yield + MP gameplay lines
            string tmpCfg = Path.Combine(Path.GetTempPath(), "RevaleTidewrightCfgTest_" + Guid.NewGuid().ToString("N") + ".xml");
            string prevOverride = HopelessWorlds.TidewrightConfig.ConfigPathOverride;
            try
            {
                HopelessWorlds.TidewrightConfig.ConfigPathOverride = tmpCfg;
                // Legacy v0.2.6 file containing only SuppressWaterModScripts=false
                File.WriteAllText(tmpCfg, "<?xml version=\"1.0\" encoding=\"utf-8\"?><TidewrightConfig><SuppressWaterModScripts>false</SuppressWaterModScripts></TidewrightConfig>");
                HopelessWorlds.TidewrightConfig.Load();
                Check(!HopelessWorlds.TidewrightConfig.SuppressWaterModScripts
                    && HopelessWorlds.TidewrightConfig.GasTankBallast
                    && HopelessWorlds.TidewrightConfig.DisableBlocksUnderwater
                    && Math.Abs(HopelessWorlds.TidewrightConfig.BreathHoldSeconds - 15.0f) < 1e-4f,
                    "v0.2.9 TidewrightConfig preserves legacy SuppressWaterModScripts and defaults new v0.2.9 fields");

                // Mutate & roundtrip
                HopelessWorlds.TidewrightConfig.GasTankBallast = false;
                HopelessWorlds.TidewrightConfig.CollectorIceRate = 2.5f;
                HopelessWorlds.TidewrightConfig.CrushDamageMultiplier = 1.25f;
                HopelessWorlds.TidewrightConfig.BreathHoldSeconds = 25f;
                HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy = true;
                HopelessWorlds.TidewrightConfig.DepthHudMinAltitude = 120f;
                HopelessWorlds.TidewrightConfig.SsrEnabled = false;
                HopelessWorlds.TidewrightConfig.Save();

                HopelessWorlds.TidewrightConfig.ResetDefaults();
                Check(HopelessWorlds.TidewrightConfig.GasTankBallast && !HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy
                    && HopelessWorlds.TidewrightConfig.SsrEnabled,
                    "v0.2.9 TidewrightConfig.ResetDefaults restores defaults");

                HopelessWorlds.TidewrightConfig.Load();
                Check(!HopelessWorlds.TidewrightConfig.GasTankBallast
                    && Math.Abs(HopelessWorlds.TidewrightConfig.CollectorIceRate - 2.5f) < 1e-4f
                    && Math.Abs(HopelessWorlds.TidewrightConfig.CrushDamageMultiplier - 1.25f) < 1e-4f
                    && Math.Abs(HopelessWorlds.TidewrightConfig.BreathHoldSeconds - 25f) < 1e-4f
                    && HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy
                    && Math.Abs(HopelessWorlds.TidewrightConfig.DepthHudMinAltitude - 120f) < 1e-4f
                    && !HopelessWorlds.TidewrightConfig.SsrEnabled,
                    "v0.2.9 TidewrightConfig XML save/load roundtrips all gameplay & client settings");

                // MP gameplay lines roundtrip + local config.xml preservation on Save() + RestoreLocalGameplay()
                // At this point local settings are GasTankBallast=false, BreathHoldSeconds=25, ShowDepthHud=true.
                var serverLines = new[] { "ballast|1", "breath|10", "crush|1.5" };
                bool applied = HopelessWorlds.TidewrightConfig.ApplyGameplayLines(serverLines, true);
                Check(applied && HopelessWorlds.TidewrightConfig.GameplayFromServer
                    && HopelessWorlds.TidewrightConfig.GasTankBallast
                    && Math.Abs(HopelessWorlds.TidewrightConfig.BreathHoldSeconds - 10f) < 1e-4f,
                    "v0.2.9 TidewrightConfig MP gameplay sync lines apply server overrides cleanly");
                // Saving a local visual toggle while connected to MP must NOT clobber local gameplay values on disk
                HopelessWorlds.TidewrightConfig.ShowDepthHud = false;
                HopelessWorlds.TidewrightConfig.Save();
                HopelessWorlds.TidewrightConfig.RestoreLocalGameplay();
                Check(!HopelessWorlds.TidewrightConfig.GameplayFromServer
                    && !HopelessWorlds.TidewrightConfig.GasTankBallast
                    && Math.Abs(HopelessWorlds.TidewrightConfig.BreathHoldSeconds - 25f) < 1e-4f,
                    "v0.2.9 TidewrightConfig.RestoreLocalGameplay restores pre-MP gameplay settings on session unload");
                HopelessWorlds.TidewrightConfig.ResetDefaults();
                HopelessWorlds.TidewrightConfig.Load();
                Check(!HopelessWorlds.TidewrightConfig.GasTankBallast
                    && Math.Abs(HopelessWorlds.TidewrightConfig.BreathHoldSeconds - 25f) < 1e-4f
                    && !HopelessWorlds.TidewrightConfig.ShowDepthHud,
                    "v0.2.9 TidewrightConfig.Save under MP server sync preserves local gameplay config while saving client visuals");

                // Companion mod auto-yield
                HopelessWorlds.TidewrightConfig.ResetDefaults();
                HopelessWorlds.TidewrightConfig.CompanionModDetected = false;
                Check(HopelessWorlds.TidewrightConfig.EffectiveCollectorEnabled && HopelessWorlds.TidewrightConfig.EffectiveGridCrushEnabled,
                    "v0.2.9 standalone mode enables Collector ice and Grid crush");
                HopelessWorlds.TidewrightConfig.CompanionModDetected = true;
                Check(!HopelessWorlds.TidewrightConfig.EffectiveCollectorEnabled && !HopelessWorlds.TidewrightConfig.EffectiveGridCrushEnabled
                    && HopelessWorlds.TidewrightConfig.EffectiveCharacterCrushEnabled,
                    "v0.2.9 companion Revale_Tidewright detection auto-yields Collector & Grid crush while keeping Character crush");
                HopelessWorlds.TidewrightConfig.CompanionModDetected = false;
            }
            finally
            {
                HopelessWorlds.TidewrightConfig.ConfigPathOverride = prevOverride;
                HopelessWorlds.TidewrightConfig.ResetDefaults();
                try { if (File.Exists(tmpCfg)) File.Delete(tmpCfg); } catch (Exception) { }
            }

            // 2. WaterModAPI v22 keys & pure math
            string aeroSrc = ReadSrc("src", "Water", "AeroWater.cs");
            string[] v22Keys = new[] {
                "VerifyVersion", "IsUnderwater", "GetClosestWater", "GetClosestSurfacePoint", "GetClosestSurfacePointList",
                "SphereIntersectsWater", "SphereIntersectsWaterList", "LineIntersectsWater", "LineIntersectsWaterList",
                "GetDepth", "GetUpDirection", "HasWater", "GetBuoyancyMultiplier", "GetCrushDepth",
                "GetPhysicalData", "GetWaveData", "GetRenderData", "GetPhysicsData", "GetTideData", "GetTideDirection",
                "CreateSplash", "CreatePhysicsSplash", "CreateBubble", "ForceSync", "RunCommand",
                "SetWaterRadius", "SetSeaLevel", "CreateWater",
                "EntityGetFluidPressure", "EntityGetFluidDepth", "EntityGetFluidVelocity", "EntityGetBuoyancyForce",
                "EntityGetCenterOfBuoyancy", "EntityGetDragForce", "EntityGetPercentUnderwater"
            };
            int missingV22 = 0;
            foreach (var k in v22Keys) if (!aeroSrc.Contains("[\"" + k + "\"]")) missingV22++;
            Check(v22Keys.Length == 35 && missingV22 == 0, "v0.2.9 AeroWater registers all 35 WaterModAPI v22 delegates on channel 50271 (missing=" + missingV22 + ")");

            // 3. WaterRulesConfig defaults & WaterConfig.xml override parsing
            WaterRulesConfig.ResetDefaults();
            var solar = WaterRulesConfig.GetBlockRule("MyObjectBuilder_SolarPanel", "LargeBlockSolarPanel", false, false, false, false);
            var ion = WaterRulesConfig.GetBlockRule("MyObjectBuilder_Thrust", "LargeBlockLargeThrust", false, false, false, false);
            var jump = WaterRulesConfig.GetBlockRule("MyObjectBuilder_JumpDrive", "LargeJumpDrive", false, false, false, false);
            var gatling = WaterRulesConfig.GetBlockRule("MyObjectBuilder_SmallGatlingGun", "", true, false, false, false);
            var heavy = WaterRulesConfig.GetBlockRule("MyObjectBuilder_CubeBlock", "LargeHeavyBlockArmorBlock", false, true, false, false);
            var light = WaterRulesConfig.GetBlockRule("MyObjectBuilder_CubeBlock", "LargeBlockArmorBlock", false, false, true, false);
            Check(!solar.FunctionalUnderwater && !ion.FunctionalUnderwater && !jump.FunctionalUnderwater && !gatling.FunctionalUnderwater && gatling.IsWeapon,
                "v0.2.9 WaterRulesConfig defaults disable Solar, Ion, JumpDrive, and weapons underwater");
            Check(heavy.MaximumPressure > 6000f && light.MaximumPressure > 4000f && heavy.MaximumPressure > light.MaximumPressure,
                "v0.2.9 WaterRulesConfig Heavy Armor crush rating (" + heavy.MaximumPressure + " kPa) > Light Armor (" + light.MaximumPressure + " kPa)");
            string customXml = "<WaterConfig>"
                + "<BlockConfigs><BlockConfig TypeId=\"Thrust\" SubtypeId=\"ModBoatPropeller\" FunctionalUnderwater=\"true\" FunctionalAboveWater=\"false\" MaximumPressure=\"8000\"/></BlockConfigs>"
                + "<CharacterConfigs><CharacterConfig SubtypeId=\"TestDiver\" MaximumPressure=\"5000\" Breath=\"45\" DrowningDamage=\"8\" CanBreathUnderwater=\"false\"/></CharacterConfigs>"
                + "<MaterialConfigs><MaterialConfig SubtypeId=\"Water\"><Density>1030</Density><CollectedItem>Ice</CollectedItem><CollectedAmount>25</CollectedAmount></MaterialConfig></MaterialConfigs>"
                + "<RespawnPodConfigs><RespawnPodConfig SubtypeId=\"TestRaft\"><SpawnAltitude>3.5</SpawnAltitude><SpawnOnWater>true</SpawnOnWater><SpawnOnLand>false</SpawnOnLand></RespawnPodConfig></RespawnPodConfigs>"
                + "</WaterConfig>";
            WaterRulesConfig.ParseXml(new StringReader(customXml));
            var propRule = WaterRulesConfig.GetBlockRule("MyObjectBuilder_Thrust", "ModBoatPropeller", false, false, false, false);
            var diverRule = WaterRulesConfig.GetCharacterRule("TestDiver");
            var matRule = WaterRulesConfig.GetMaterialRule("Water");
            var podRule = WaterRulesConfig.GetRespawnPodRule("TestRaft");
            Check(propRule.FunctionalUnderwater && !propRule.FunctionalAboveWater && Math.Abs(propRule.MaximumPressure - 8000f) < 1e-2f,
                "v0.2.9 WaterConfig.xml BlockConfig parses FunctionalAboveWater=false & MaximumPressure");
            Check(Math.Abs(diverRule.MaximumPressure - 5000f) < 1e-2f && Math.Abs(diverRule.Breath - 45f) < 1e-2f,
                "v0.2.9 WaterConfig.xml CharacterConfig parses custom diver breath/pressure");
            Check(Math.Abs(matRule.Density - 1030.0) < 1e-2 && matRule.CollectedItem == "Ice" && Math.Abs(matRule.CollectedAmount - 25f) < 1e-2f,
                "v0.2.9 WaterConfig.xml MaterialConfig parses density & CollectedItem/Amount");
            Check(podRule.SpawnOnWater && !podRule.SpawnOnLand && Math.Abs(podRule.SpawnAltitude - 3.5) < 1e-3,
                "v0.2.9 WaterConfig.xml RespawnPodConfig parses SpawnOnWater & SpawnAltitude");
            WaterRulesConfig.ResetDefaults();

            // 4. Game-assembly-backed math checks (AeroWater, HullDisplacement, WaterBlockGameplay, EntityWaterPhysics, CharacterSurvival)
            string seBin2 = @"z:\steam\steamapps\common\SpaceEngineers\Bin64";
            if (Directory.Exists(seBin2))
            {
                ResolveEventHandler resolver2 = (s, e) =>
                {
                    string name = new System.Reflection.AssemblyName(e.Name).Name + ".dll";
                    string candidate = Path.Combine(seBin2, name);
                    return File.Exists(candidate) ? System.Reflection.Assembly.LoadFrom(candidate) : null;
                };
                AppDomain.CurrentDomain.AssemblyResolve += resolver2;
                try
                {
                    RunV029PhysicsAndSurvivalChecks();
                    RunV0215CacheAndWorkerChecks();
                    RunV0216SavedTerrainChecks();
                }
                finally { AppDomain.CurrentDomain.AssemblyResolve -= resolver2; }
            }
        }

        Console.WriteLine(_fail == 0 ? "Wave15Check: all passed" : "Wave15Check: " + _fail + " FAILED");
        return _fail == 0 ? 0 : 1;
    }

    struct TestCrushProbe : WaterBlockGameplay.ICrushCellProbe
    {
        public HashSet<Vector3I> Solid;
        public HashSet<Vector3I> Air;
        public bool CubeExists(Vector3I cell) { return Solid != null && Solid.Contains(cell); }
        public bool IsAir(Vector3I cell) { return Air != null && Air.Contains(cell); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void RunV029PhysicsAndSurvivalChecks()
    {
        // AeroWater depth sign parity (Jakaria: underwater negative, above positive, no-hit null) + pressure formula
        float? dUnder = AeroWater.ConvertDepthToJakaria(true, 10.0);
        float? dAbove = AeroWater.ConvertDepthToJakaria(true, -5.0);
        float? dMiss = AeroWater.ConvertDepthToJakaria(false, 10.0);
        Check(dUnder.HasValue && Math.Abs(dUnder.Value - (-10f)) < 1e-4f
            && dAbove.HasValue && Math.Abs(dAbove.Value - 5f) < 1e-4f
            && !dMiss.HasValue,
            "v0.2.9 AeroWater.ConvertDepthToJakaria matches Jakaria sign convention (-10 under, +5 above, null miss)");
        float p100 = AeroWater.ComputePressureKpa(1024.0, 9.81, 100.0, 1.0f);
        Check(Math.Abs(p100 - (1024.0 * 9.81 * 100.0 / 1000.0 + 101.325)) < 0.2,
            "v0.2.9 AeroWater.ComputePressureKpa(100m, 1atm) = " + p100.ToString("0.0") + " kPa");

        // HullDisplacement O2/H2 tank ballast (empty floats max, 50% mid, full sinks to steel volume; off preserves 0.7 envelope)
        double env = 27.0 * 15.625; // 3x3x3 large tank ~421.875 m3
        double tankMass = 8161.0;   // large H2 tank mass ~8161 kg -> steel vol ~1.04 m3
        double vEmpty = HullDisplacement.TankMaterialVolume(tankMass, env, true, 0.0, true);
        double vHalf = HullDisplacement.TankMaterialVolume(tankMass, env, true, 0.5, true);
        double vFull = HullDisplacement.TankMaterialVolume(tankMass, env, true, 1.0, true);
        double vOff = HullDisplacement.TankMaterialVolume(tankMass, env, true, 1.0, false);
        Check(vEmpty > vHalf && vHalf > vFull && Math.Abs(vEmpty - env * 0.7) < 1e-3 && vFull < 5.0 && Math.Abs(vOff - env * 0.7) < 1e-3,
            "v0.2.9 HullDisplacement.TankMaterialVolume scales empty (" + vEmpty.ToString("0.0") + ") > half (" + vHalf.ToString("0.0") + ") > full (" + vFull.ToString("0.0") + "), ballast off keeps " + vOff.ToString("0.0"));

        // WaterBlockGameplay crush eligibility (incl. empty cabin air cells, interior bulkheads, flooded hull, multi-cell cockpit),
        // parachute deploy/close guards, and high-speed impact damage
        Check(WaterBlockGameplay.ShouldCrushBlock(true, false, true)
            && WaterBlockGameplay.ShouldCrushBlock(false, true, true)
            && !WaterBlockGameplay.ShouldCrushBlock(false, false, true)
            && !WaterBlockGameplay.ShouldCrushBlock(true, true, false),
            "v0.2.9 WaterBlockGameplay.ShouldCrushBlock crushes only exterior pressurized/air-adjacent hull blocks");
        {
            var hullSolid = new HashSet<Vector3I> { new Vector3I(0, 0, 0), new Vector3I(0, 1, 0), new Vector3I(0, -1, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1) };
            // 1) Exterior armor wall at (0,0,0): empty cabin air at (+1,0,0) (NOT in Solid!), ocean outside at (-1,0,0) -> CRUSHES
            var extProbe = new TestCrushProbe { Solid = hullSolid, Air = new HashSet<Vector3I> { new Vector3I(1, 0, 0) } };
            bool extCrush = WaterBlockGameplay.EvaluateCrushPerimeter(Vector3I.Zero, Vector3I.Zero, false, extProbe);
            // 2) Interior bulkhead at (0,0,0): empty cabin air on BOTH (+1,0,0) and (-1,0,0), solid on Y/Z -> PROTECTED
            var bulkProbe = new TestCrushProbe { Solid = hullSolid, Air = new HashSet<Vector3I> { new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0) } };
            bool bulkCrush = WaterBlockGameplay.EvaluateCrushPerimeter(Vector3I.Zero, Vector3I.Zero, false, bulkProbe);
            // 3) Flooded hull wall at (0,0,0): cabin flooded (Air empty) -> STOPS CRUSHING
            var floodProbe = new TestCrushProbe { Solid = hullSolid, Air = new HashSet<Vector3I>() };
            bool floodCrush = WaterBlockGameplay.EvaluateCrushPerimeter(Vector3I.Zero, Vector3I.Zero, false, floodProbe);
            // 4) Multi-cell 3x3x4 small-grid pressurized cockpit exposed to outside water -> CRUSHES
            var ckMin = new Vector3I(0, 0, 0);
            var ckMax = new Vector3I(2, 2, 3);
            var ckSolid = new HashSet<Vector3I>();
            for (int x = ckMin.X; x <= ckMax.X; x++)
                for (int y = ckMin.Y; y <= ckMax.Y; y++)
                    for (int z = ckMin.Z; z <= ckMax.Z; z++)
                        ckSolid.Add(new Vector3I(x, y, z));
            bool ckExposed = WaterBlockGameplay.EvaluateCrushPerimeter(ckMin, ckMax, true, new TestCrushProbe { Solid = ckSolid, Air = new HashSet<Vector3I>() });
            // 5) Multi-cell 3x3x4 pressurized cockpit parked inside a pressurized hangar (every outer face cell is Air) -> PROTECTED
            var hangarAir = new HashSet<Vector3I>();
            for (int x = ckMin.X - 1; x <= ckMax.X + 1; x++)
                for (int y = ckMin.Y - 1; y <= ckMax.Y + 1; y++)
                    for (int z = ckMin.Z - 1; z <= ckMax.Z + 1; z++)
                    {
                        var c = new Vector3I(x, y, z);
                        if (!ckSolid.Contains(c)) hangarAir.Add(c);
                    }
            bool ckSheltered = WaterBlockGameplay.EvaluateCrushPerimeter(ckMin, ckMax, true, new TestCrushProbe { Solid = ckSolid, Air = hangarAir });
            Check(extCrush && !bulkCrush && !floodCrush && ckExposed && !ckSheltered,
                "v0.2.9 EvaluateCrushPerimeter crushes exterior hull & exposed 3x3x4 cockpit, spares bulkheads/flooded hull/hangar cockpit");
        }
        Check(WaterBlockGameplay.ShouldDeployParachute(150.0, 10.0, 500.0, 20.0, 22.0, 0f)
            && !WaterBlockGameplay.ShouldDeployParachute(150.0, 10.0, 500.0, 1.0, 50.0, 0f)
            && !WaterBlockGameplay.ShouldDeployParachute(150.0, 10.0, 500.0, -10.0, 15.0, 0f)
            && !WaterBlockGameplay.ShouldDeployParachute(600.0, 10.0, 500.0, 20.0, 22.0, 0f)
            && !WaterBlockGameplay.ShouldDeployParachute(150.0, 10.0, 500.0, 1.0, 1.0, 0f)
            && WaterBlockGameplay.ShouldCloseParachute(5.0, 10.0, 1.5, 1f)
            && !WaterBlockGameplay.ShouldCloseParachute(80.0, 10.0, 12.0, 1f),
            "v0.2.9 WaterBlockGameplay parachute guards deploy only when descending over water and close on splashdown");
        WaterRulesConfig.ResetDefaults();
        BlockWaterRule cached1 = WaterRulesConfig.GetCubeBlockRuleCachedForTest("LargeHeavyBlockArmorBlock", true);
        int countAfter1 = WaterRulesConfig.BlockDefCacheCount;
        BlockWaterRule cached2 = WaterRulesConfig.GetCubeBlockRuleCachedForTest("LargeHeavyBlockArmorBlock", true);
        int countAfter2 = WaterRulesConfig.BlockDefCacheCount;
        Check(cached1.MaximumPressure > 6000f && Math.Abs(cached2.MaximumPressure - cached1.MaximumPressure) < 1e-2f && countAfter1 == 1 && countAfter2 == 1,
            "v0.2.9 WaterRulesConfig.GetBlockRuleCached memoizes block rules across calls (cacheCount=" + countAfter2 + ")");
        WaterRulesConfig.ParseXml(new StringReader("<WaterConfig><BlockConfigs><BlockConfig TypeId=\"CubeBlock\" SubtypeId=\"LargeHeavyBlockArmorBlock\" MaximumPressure=\"9999\"/></BlockConfigs></WaterConfig>"));
        int countAfterParse = WaterRulesConfig.BlockDefCacheCount;
        BlockWaterRule cachedAfterXml = WaterRulesConfig.GetCubeBlockRuleCachedForTest("LargeHeavyBlockArmorBlock", true);
        Check(countAfterParse == 0 && Math.Abs(cachedAfterXml.MaximumPressure - 9999f) < 1e-2f,
            "v0.2.9 WaterRulesConfig.ParseXml invalidates GetBlockRuleCached cleanly");
        WaterRulesConfig.ResetDefaults();
        bool trigSlow, trigMed, trigFast;
        float dmgSlow = WaterBlockGameplay.ComputeImpactDamage(20.0, 1024.0, out trigSlow);
        float dmgMed = WaterBlockGameplay.ComputeImpactDamage(30.0, 1024.0, out trigMed);
        float dmgFast = WaterBlockGameplay.ComputeImpactDamage(60.0, 1024.0, out trigFast);
        Check(!trigSlow && dmgSlow == 0f && trigMed && dmgMed > 500f && trigFast && dmgFast > 2000f && dmgFast <= 5000f,
            "v0.2.10 WaterBlockGameplay.ComputeImpactDamage ignores 20 m/s, dents at 30 m/s (" + dmgMed.ToString("0") + "), shatters at 60 m/s (" + dmgFast.ToString("0") + ")");

        // EntityWaterPhysics floating backpack guarantee
        double bagBuoy, bagSub;
        EntityWaterPhysics.ComputeBagForces(50.0, 0.4, 0.5, 1024.0, 9.81, true, out bagBuoy, out bagSub);
        Check(bagSub >= 0.99 && bagBuoy >= 1.24 * 50.0 * 9.81,
            "v0.2.9 EntityWaterPhysics guarantees death backpacks float positively (buoy=" + bagBuoy.ToString("0.0") + " N vs weight " + (50.0 * 9.81).ToString("0.0") + " N)");

        // CharacterSurvival 15s open-helmet breath hold -> drowning, helmet closed immediate O2 deny, surface recovery, crush depth
        var bs = new BreathAndCrushState { BreathRemaining = 15f, MaxBreath = 15f };
        bool deny; float drownDmg, crushDmg;
        // Open helmet underwater 10s: still holding breath -> NO oxygen deny, NO drowning
        CharacterSurvival.StepBreathAndCrush(ref bs, true, false, false, 10.0, 1024.0, 9.81, 1.0f, 15f, 2940f, 0.5f, 10f, 10f, out deny, out drownDmg, out crushDmg);
        Check(!deny && !bs.Drowning && Math.Abs(bs.BreathRemaining - 5f) < 1e-3f && drownDmg == 0f && crushDmg == 0f,
            "v0.2.9 CharacterSurvival holds breath for 10s/15s with open helmet (deny=false, rem=" + bs.BreathRemaining.ToString("0.0") + "s)");
        // Another 6s underwater: runs out -> single-source Asphyxia drowning (deny=false avoids vanilla LowPressure double-DPS)
        CharacterSurvival.StepBreathAndCrush(ref bs, true, false, false, 10.0, 1024.0, 9.81, 1.0f, 15f, 2940f, 0.5f, 10f, 6f, out deny, out drownDmg, out crushDmg);
        Check(!deny && bs.Drowning && bs.BreathRemaining == 0f && drownDmg > 0f,
            "v0.2.9 CharacterSurvival deals single-source Asphyxia drowning once open-helmet breath reaches 0s (no vanilla LowPressure double-DPS)");
        // Helmet closed underwater: immediate oxygen deny (uses suit tank), resets breath timer, no drowning damage
        CharacterSurvival.StepBreathAndCrush(ref bs, true, true, false, 10.0, 1024.0, 9.81, 1.0f, 15f, 2940f, 0.5f, 10f, 1f, out deny, out drownDmg, out crushDmg);
        Check(deny && !bs.Drowning && Math.Abs(bs.BreathRemaining - 15f) < 1e-3f && drownDmg == 0f,
            "v0.2.9 CharacterSurvival helmet-closed denies ambient O2 immediately (uses suit tank) without drowning");
        // Deep dive 350m (> 2940 kPa): character crush activates
        CharacterSurvival.StepBreathAndCrush(ref bs, true, true, false, 350.0, 1024.0, 9.81, 1.0f, 15f, 2940f, 0.5f, 10f, 1f, out deny, out drownDmg, out crushDmg);
        Check(bs.Crushing && bs.CrushRatio > 1.0f && crushDmg > 0f,
            "v0.2.9 CharacterSurvival crushes character at 350m (" + bs.PressureKpa.ToString("0") + " kPa > 2940 kPa, dmg=" + crushDmg.ToString("0.00") + ")");
        // Surface recovery
        bs.BreathRemaining = 3f;
        CharacterSurvival.StepBreathAndCrush(ref bs, false, false, false, 0.0, 1024.0, 9.81, 1.0f, 15f, 2940f, 0.5f, 10f, 2f, out deny, out drownDmg, out crushDmg);
        Check(!deny && !bs.Drowning && !bs.Crushing && Math.Abs(bs.BreathRemaining - 15f) < 1e-3f,
            "v0.2.9 CharacterSurvival rapidly recovers breath at surface (3s + 2s*6 = 15s)");
    }

    static void RunV0215CacheAndWorkerChecks()
    {
        Console.WriteLine("--- v0.2.15 CoastField disk cache & WaterSurfaceMap off-thread worker ---");
        string tmpDir = Path.Combine(Path.GetTempPath(), "Tidewright_v0215_CoastTest_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            Directory.CreateDirectory(tmpDir);
            CoastField.Reset();
            CoastField.TestCacheFolder = tmpDir;
            int hitsBefore = CoastField.CacheHits;
            int writesBefore = CoastField.CacheWrites;

            Func<Vector3D, double> synthPlanet = d => 60000.0 + 400.0 * d.Y + 80.0 * Math.Sin(d.X * 6.0) * Math.Cos(d.Z * 5.0);
            Func<Vector3D, double> alteredPlanet = d => 60000.0 + 400.0 * d.Y + 140.0 * Math.Sin(d.X * 6.0) * Math.Cos(d.Z * 5.0);

            // 1. Cold Start -> bakes and writes verified .coast cache file
            CoastField.Start(9001L, 60000.0, synthPlanet, null, "ParadiseTest");
            var swWait = System.Diagnostics.Stopwatch.StartNew();
            while (CoastField.Current == null && swWait.ElapsedMilliseconds < 15000)
                System.Threading.Thread.Sleep(10);
            var coldRes = CoastField.Current;
            // Allow background post-publish cache write to complete
            swWait.Restart();
            while (CoastField.CacheWrites == writesBefore && swWait.ElapsedMilliseconds < 5000)
                System.Threading.Thread.Sleep(5);
            string[] cachedFiles = Directory.GetFiles(tmpDir, "*.coast");
            Check(coldRes != null && !CoastField.LastFromCache && CoastField.CacheWrites == writesBefore + 1 && cachedFiles.Length == 1,
                "v0.2.15 CoastField cold bake publishes result and writes atomic .coast file (" + CoastField.LastMs.ToString("0.0") + " ms)");

            // 2. Warm Start after Reset -> loads from disk in < 100 ms with bit-exact 2048x1024 Half payload
            CoastField.Reset();
            CoastField.Start(9001L, 60000.0, synthPlanet, null, "ParadiseTest");
            swWait.Restart();
            while (CoastField.Current == null && swWait.ElapsedMilliseconds < 5000)
                System.Threading.Thread.Sleep(2);
            var warmRes = CoastField.Current;
            bool bitExact = warmRes != null && coldRes != null && warmRes.Half.Length == coldRes.Half.Length;
            if (bitExact)
            {
                for (int i = 0; i < warmRes.Half.Length; i++)
                    if (warmRes.Half[i] != coldRes.Half[i]) { bitExact = false; break; }
            }
            Check(warmRes != null && CoastField.LastFromCache && CoastField.CacheHits == hitsBefore + 1 && bitExact && CoastField.LastMs < 100.0,
                "v0.2.15 CoastField warm cache hit is bit-exact across 2,097,152 texels in " + CoastField.LastMs.ToString("0.0") + " ms");

            // 3. Corruption rejection -> flipping 1 byte inside payload fails checksum cleanly; sea-level & terrain-hash mismatches miss cleanly
            ulong h1 = CoastField.ComputeTerrainHash(synthPlanet, System.Threading.CancellationToken.None);
            ulong h2 = CoastField.ComputeTerrainHash(alteredPlanet, System.Threading.CancellationToken.None);
            string p1 = cachedFiles[0];
            var scratch = new ushort[CoastField.W * CoastField.H];
            Check(h1 != h2
                && !CoastField.TryReadCache(p1, 60005.0, h1, scratch)
                && !CoastField.TryReadCache(p1, 60000.0, h2, scratch),
                "v0.2.15 CoastField rejects sea-level mismatch (+5 m) and terrain-hash mismatch");
            byte[] corrupt = File.ReadAllBytes(p1);
            corrupt[CoastField.CacheHeaderBytes + 12345] ^= 0xFF;
            File.WriteAllBytes(p1, corrupt);
            Check(!CoastField.TryReadCache(p1, 60000.0, h1, scratch),
                "v0.2.15 CoastField payload FNV-1a checksum rejects 1-byte disk corruption");
            CoastField.Reset();
        }
        finally
        {
            CoastField.Reset();
            CoastField.TestCacheFolder = null;
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }

        // 4. WaterSurfaceMap off-thread worker: runs on dedicated background thread, matches synchronous BakeInto bit-exact, and drops stale sessions on Clear()
        WaterSurfaceMap.Clear();
        Vector3D up, e1, e2;
        WaterSurfaceMap.BuildTangentBasis(Vector3D.Up, out up, out e1, out e2);
        Vector3D centre = Vector3D.Zero;
        double refR = 60000.0;
        long pid = 0x123456789ABCL;
        Func<Vector3D, bool, double> lakeFn = (dir, allowSea) =>
        {
            double x = Vector3D.Dot(dir, e1) * refR;
            double y = Vector3D.Dot(dir, e2) * refR;
            return (x * x + y * y < 140.0 * 140.0) ? (refR + 12.5) : double.NegativeInfinity;
        };

        var syncAtlas = new float[WaterSurfaceMap.AtlasWidth * WaterSurfaceMap.AtlasHeight];
        var syncScratch = new float[WaterSurfaceMap.GridSize * WaterSurfaceMap.GridSize];
        var syncMeta = new float[WaterSurfaceMap.MetaLength];
        bool syncWet = WaterSurfaceMap.BakeInto(syncAtlas, syncScratch, syncMeta, pid, centre, refR, up, e1, e2, 0, 0, 0, 0, null, lakeFn, null);

        int completedBefore = WaterSurfaceMap.CompletedAsyncBakes;
        WaterSurfaceMap.SubmitAsyncBakeForTest(pid, centre, refR, up, e1, e2, 0, 0, 0, 0, null, lakeFn, null);
        bool idleOk = WaterSurfaceMap.WaitForIdleForTest(5000);
        var asyncAtlas = new float[WaterSurfaceMap.AtlasWidth * WaterSurfaceMap.AtlasHeight];
        var asyncMeta = new float[WaterSurfaceMap.MetaLength];
        int ver;
        bool asyncWet = WaterSurfaceMap.CopyReadyForTest(asyncAtlas, asyncMeta, out ver);

        bool mapBitExact = syncWet && asyncWet && idleOk && WaterSurfaceMap.CompletedAsyncBakes > completedBefore;
        if (mapBitExact)
        {
            for (int i = 0; i < syncAtlas.Length; i++)
                if (syncAtlas[i] != asyncAtlas[i]) { mapBitExact = false; break; }
            for (int i = 0; i < syncMeta.Length; i++)
                if (syncMeta[i] != asyncMeta[i]) { mapBitExact = false; break; }
        }
        Check(mapBitExact && WaterSurfaceMap.LastAsyncWorkerName == "RevaleTidewright.WaterSurfaceMap",
            "v0.2.15 WaterSurfaceMap off-thread worker matches sync BakeInto bit-exact on '" + WaterSurfaceMap.LastAsyncWorkerName + "' (" + WaterSurfaceMap.LastAsyncBakeMs.ToString("0.0") + " ms)");

        // 5. Stale-session cancellation: slow bake started before Clear() must NEVER resurrect ready water after Clear()
        int droppedBefore = WaterSurfaceMap.DroppedStaleBakes;
        var startedEvt = new System.Threading.ManualResetEventSlim(false);
        var releaseEvt = new System.Threading.ManualResetEventSlim(false);
        Func<Vector3D, bool, double> blockingFn = (dir, allowSea) =>
        {
            if (!startedEvt.IsSet)
            {
                startedEvt.Set();
                releaseEvt.Wait(2000);
            }
            return refR + 5.0;
        };
        WaterSurfaceMap.SubmitAsyncBakeForTest(pid, centre, refR, up, e1, e2, 0, 0, 0, 0, null, blockingFn, null);
        bool workerEntered = startedEvt.Wait(3000);
        WaterSurfaceMap.Clear();
        releaseEvt.Set();
        bool drainedStale = WaterSurfaceMap.WaitForIdleForTest(5000);
        int verAfterClear;
        bool wetAfterClear = WaterSurfaceMap.CopyReadyForTest(asyncAtlas, asyncMeta, out verAfterClear);
        WaterSurfaceMap.Stop();
        Check(workerEntered && drainedStale && !wetAfterClear && WaterSurfaceMap.DroppedStaleBakes > droppedBefore,
            "v0.2.15 WaterSurfaceMap Clear() drops in-flight stale-session bake cleanly (dropped=" + WaterSurfaceMap.DroppedStaleBakes + ") and Stop() joins worker");
    }
}
