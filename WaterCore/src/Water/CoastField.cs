// THE GLOBAL COAST-HEIGHT FIELD (0.1.3, 2026-12-13). 5.mp4: from orbit the sea was drawn from the manifest's 1024 x 512 ocean mask (374 m
// squares, dilated by a texel to 748 m, baked for the model's sea radius 537 m above the one drawn) and the tooth bridge (HW_Pass: 8-40 m of
// "cover") plus the depth bias then painted water over dry low continents: giant square cut-outs.
//
// The field is the planet's own ground against the sea that is DRAWN: R16_Float, 2048 x 1024 equirectangular (the manifest's cell law:
// GpuData.CellCentre), (ground radius - drawn sea radius) in metres clamped to +-128. GpuWater uploads it once (4 MiB) at t110; the shader
// reads it bilinear (HW_CoastAt): water where the ground is under the drawn level, none on dry land (> +0.5 m), a smooth ramp between, and
// the tooth bridge only over deep water. It is baked here, off the game and render threads, once per (planet, drawn level): the ground comes
// from the planet's own shape provider (PlanetSurface.Height: MyPlanetShapeProvider.GetValueForPositionCachelessAndDetails, [ThreadStatic]
// caches, so worker threads are safe) under a storage pin. A /water ocean change moves the drawn level: it bakes again, and what was baked
// for another level or planet is never read (GpuWater matches the level). Reset cancels a bake and forgets the field (session end).
//
// Cost: a coarse pass (every 4th texel each way, 131 k reads) finds the blocks whose four corners are all more than 600 m over or under the
// level; those are filled with +-128 (past the clamp anyway). Every other block is read texel by texel. Game-free: the ground is a function.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace HopelessWater
{
    internal static class CoastField
    {
        internal const int W = 2048, H = 1024;
        internal const float Clamp = 128f;
        internal const int Block = 4;
        internal const float SkipM = 600f;
        /// <summary>Over this the ground is dry land (HW_GpuWet): no coverage at all. At or under 0 it is sea.</summary>
        internal const float DryM = 0.5f;

        // v0.2.15 persistent binary disk cache (%AppData%\SpaceEngineers\HopelessWater\coast_cache\*.coast).
        // Raw 4 MiB payload + 44-byte verified header loads in ~3-6 ms on SSD vs 7-34 s cold Parallel.For bake.
        internal const uint CacheMagic = 0x54534352u; // "RCST"
        internal const int CacheFormatVersion = 1;
        internal const int CacheHeaderBytes = 44;
        internal const int MaxCacheFiles = 24;
        internal const int FingerprintCols = 32;
        internal const int FingerprintRows = 16;

        internal sealed class Result
        {
            internal ushort[] Half;
            internal long Planet;
            internal double Level;
            internal int Version;
        }

        static readonly object _lock = new object();
        static volatile Result _current;
        static CancellationTokenSource _cts;
        static Action _ctsRelease;
        static bool _started;
        static long _pid;
        static double _levelKey = double.NaN;
        static int _version;
        internal static string Note = "not baked";
        internal static int Bakes;
        internal static int CacheHits;
        internal static int CacheWrites;
        internal static bool LastFromCache;
        internal static double LastMs;
        /// <summary>Offline test seam overriding the coast cache directory.</summary>
        internal static string TestCacheFolder;

        /// <summary>The finished field, or null (not baked yet, or a bake for another level is running).</summary>
        internal static Result Current { get { return _current; } }

        /// <summary>Game thread, every frame: does this (planet, drawn sea level) still need a bake?</summary>
        internal static bool Want(long planet, double level)
        {
            lock (_lock) return !(_started && planet == _pid && Math.Abs(level - _levelKey) < 0.01);
        }

        /// <summary>Game thread: bake or disk-load (planet, level) on a worker. The pin keeps the planet's storage alive until done.</summary>
        internal static void Start(long planet, double level, Func<Vector3D, double> height, IDisposable pin, string cacheName = null)
        {
            CancellationTokenSource prev, cts;
            Action prevRelease, releaseCts;
            CancellationToken tk;
            lock (_lock)
            {
                prev = _cts;
                prevRelease = _ctsRelease;
                cts = _cts = new CancellationTokenSource();
                int refs = 2; // 1 for owner slot (_cts), 1 for worker task; second caller disposes cleanly.
                releaseCts = _ctsRelease = () => { if (Interlocked.Decrement(ref refs) == 0) try { cts.Dispose(); } catch (Exception) { } };
                tk = cts.Token;
                if (planet != _pid) _current = null;
                _started = true; _pid = planet; _levelKey = level;
                Note = "baking for level " + level.ToString("0.0");
            }
            if (prev != null) { try { prev.Cancel(); } catch (ObjectDisposedException) { } if (prevRelease != null) prevRelease(); }
            Task.Run(() =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (tk.IsCancellationRequested) return;
                    var half = new ushort[W * H];
                    string cacheDir = ResolveCacheFolder();
                    ulong terrainHash = 0UL;
                    string cachePath = null;
                    bool fromCache = false;
                    bool ok = false;

                    if (!string.IsNullOrEmpty(cacheDir))
                    {
                        terrainHash = ComputeTerrainHash(height, tk);
                        if (tk.IsCancellationRequested) return;
                        cachePath = BuildCachePath(cacheDir, cacheName, level, terrainHash);
                        if (!string.IsNullOrEmpty(cachePath) && TryReadCache(cachePath, level, terrainHash, half))
                        {
                            fromCache = true;
                            ok = true;
                        }
                    }

                    if (!ok)
                    {
                        ok = Bake(height, level, half, tk);
                    }

                    if (ok && !tk.IsCancellationRequested)
                    {
                        double elapsedMs = sw.Elapsed.TotalMilliseconds;
                        bool published = false;
                        lock (_lock)
                        {
                            if (ReferenceEquals(_cts, cts) && !tk.IsCancellationRequested)
                            {
                                LastMs = elapsedMs;
                                LastFromCache = fromCache;
                                if (fromCache) CacheHits++;
                                else Bakes++;
                                _current = new Result { Half = half, Planet = planet, Level = level, Version = Interlocked.Increment(ref _version) };
                                Note = fromCache
                                    ? "ready (level " + level.ToString("0.0") + ", cached in " + LastMs.ToString("0.0") + " ms)"
                                    : "ready (level " + level.ToString("0.0") + ", baked in " + LastMs.ToString("0") + " ms)";
                                published = true;
                            }
                        }

                        if (published)
                        {
                            if (fromCache)
                            {
                                Log.Line("coast field: loaded from cache (" + Path.GetFileName(cachePath) + ", 4 MiB, level " + level.ToString("0.0") + ") in " + elapsedMs.ToString("0.0") + " ms");
                            }
                            else
                            {
                                bool wrote = !string.IsNullOrEmpty(cachePath) && TryWriteCache(cachePath, level, terrainHash, half);
                                Log.Line("coast field: baked (level " + level.ToString("0.0") + ") in " + elapsedMs.ToString("0") + " ms" + (wrote ? " (cached)" : ""));
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Note = "failed: " + ex.Message; Log.Line("coast field: not baked -- " + ex.Message); }
                finally
                {
                    if (pin != null) try { pin.Dispose(); } catch (Exception) { }
                    releaseCts();
                }
            });
        }

        static string ResolveCacheFolder()
        {
            if (!string.IsNullOrEmpty(TestCacheFolder)) return TestCacheFolder;
            return !string.IsNullOrEmpty(Log.Folder) ? Path.Combine(Log.Folder, "coast_cache") : null;
        }

        /// <summary>Deterministic 64-bit FNV-1a fingerprint of the terrain height function across 512 sphere directions (~0.4 ms).</summary>
        internal static ulong ComputeTerrainHash(Func<Vector3D, double> height, CancellationToken tk)
        {
            ulong h = 1469598103934665603UL;
            for (int j = 0; j < FingerprintRows; j++)
            {
                if (tk.IsCancellationRequested) return 0UL;
                for (int i = 0; i < FingerprintCols; i++)
                {
                    double val = height(GpuData.CellCentre(i, j, FingerprintCols, FingerprintRows));
                    long q = (double.IsNaN(val) || double.IsInfinity(val)) ? long.MinValue : (long)Math.Round(val * 100.0);
                    h ^= unchecked((ulong)q);
                    h *= 1099511628211UL;
                }
            }
            return h;
        }

        /// <summary>Fast 64-bit FNV-1a checksum over the 2,097,152 half-float payload elements.</summary>
        internal static ulong ComputePayloadHash(ushort[] half)
        {
            if (half == null) return 0UL;
            ulong h = 1469598103934665603UL;
            int len = half.Length;
            int i = 0;
            int lim = len - 3;
            for (; i < lim; i += 4)
            {
                ulong word = (ulong)half[i]
                    | ((ulong)half[i + 1] << 16)
                    | ((ulong)half[i + 2] << 32)
                    | ((ulong)half[i + 3] << 48);
                h ^= word;
                h *= 1099511628211UL;
            }
            for (; i < len; i++)
            {
                h ^= half[i];
                h *= 1099511628211UL;
            }
            return h;
        }

        internal static string BuildCachePath(string folder, string cacheName, double level, ulong terrainHash)
        {
            if (string.IsNullOrEmpty(folder) || double.IsNaN(level) || double.IsInfinity(level)) return null;
            string safe = string.IsNullOrWhiteSpace(cacheName) ? "planet" : cacheName.Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            long levelCm = (long)Math.Round(level * 100.0);
            return Path.Combine(folder, safe + "-L" + levelCm + "-v" + CacheFormatVersion + "-" + terrainHash.ToString("x16") + ".coast");
        }

        internal static bool TryReadCache(string path, double expectedLevel, ulong expectedTerrainHash, ushort[] dst)
        {
            if (string.IsNullOrEmpty(path) || dst == null || dst.Length != W * H) return false;
            try
            {
                if (!File.Exists(path)) return false;
                int expectedBytes = CacheHeaderBytes + W * H * 2;
                var info = new FileInfo(path);
                if (info.Length != expectedBytes) return false;

                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length != expectedBytes) return false;

                uint magic = BitConverter.ToUInt32(raw, 0);
                int ver = BitConverter.ToInt32(raw, 4);
                int w = BitConverter.ToInt32(raw, 8);
                int h = BitConverter.ToInt32(raw, 12);
                float clamp = BitConverter.ToSingle(raw, 16);
                double hdrLevel = BitConverter.ToDouble(raw, 20);
                ulong hdrTerrain = BitConverter.ToUInt64(raw, 28);
                ulong hdrPayload = BitConverter.ToUInt64(raw, 36);

                if (magic != CacheMagic || ver != CacheFormatVersion || w != W || h != H) return false;
                if (float.IsNaN(clamp) || Math.Abs(clamp - Clamp) > 1e-4f) return false;
                if (double.IsNaN(hdrLevel) || Math.Abs(hdrLevel - expectedLevel) >= 0.01) return false;
                if (hdrTerrain != expectedTerrainHash) return false;

                Buffer.BlockCopy(raw, CacheHeaderBytes, dst, 0, W * H * 2);
                if (ComputePayloadHash(dst) != hdrPayload) return false;

                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryWriteCache(string path, double level, ulong terrainHash, ushort[] src)
        {
            if (string.IsNullOrEmpty(path) || src == null || src.Length != W * H) return false;
            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                ulong payloadHash = ComputePayloadHash(src);
                byte[] buf = new byte[CacheHeaderBytes + W * H * 2];
                Buffer.BlockCopy(BitConverter.GetBytes(CacheMagic), 0, buf, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(CacheFormatVersion), 0, buf, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(W), 0, buf, 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(H), 0, buf, 12, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(Clamp), 0, buf, 16, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(level), 0, buf, 20, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(terrainHash), 0, buf, 28, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(payloadHash), 0, buf, 36, 8);
                Buffer.BlockCopy(src, 0, buf, CacheHeaderBytes, W * H * 2);

                tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
                File.WriteAllBytes(tmp, buf);
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); tmp = null; }
                    catch
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                        tmp = null;
                    }
                }
                else
                {
                    File.Move(tmp, path);
                    tmp = null;
                }

                Interlocked.Increment(ref CacheWrites);
                PruneCacheFolder(dir);
                return true;
            }
            catch
            {
                if (!string.IsNullOrEmpty(tmp))
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                return false;
            }
        }

        static void PruneCacheFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try
            {
                var files = new DirectoryInfo(dir).GetFiles("*.coast");
                if (files.Length <= MaxCacheFiles) return;
                Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                int drop = files.Length - MaxCacheFiles;
                for (int i = 0; i < drop; i++)
                {
                    try { files[i].Delete(); } catch { }
                }
            }
            catch { }
        }

        /// <summary>Session end: cancel a running bake and forget the field (the texture is let go at the next frame, GpuWater.ServiceCoast).</summary>
        internal static void Reset()
        {
            CancellationTokenSource prev;
            Action prevRelease;
            lock (_lock)
            {
                prev = _cts; _cts = null;
                prevRelease = _ctsRelease; _ctsRelease = null;
                _started = false; _pid = 0; _levelKey = double.NaN; _current = null;
                Note = "reset";
            }
            if (prev != null) { try { prev.Cancel(); } catch (ObjectDisposedException) { } if (prevRelease != null) prevRelease(); }
        }

        /// <summary>Fill dst (W x H half floats, row 0 at the north pole) with (height(dir) - level) clamped to +-Clamp. False if cancelled.</summary>
        internal static bool Bake(Func<Vector3D, double> height, double level, ushort[] dst, CancellationToken tk)
        {
            int cw = W / Block + 1, ch = H / Block + 1;
            var coarse = new float[cw * ch];
            var opt = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)), CancellationToken = tk };
            try
            {
                Parallel.For(0, ch, opt, j =>
                {
                    int jt = Math.Min(j * Block, H - 1);
                    for (int i = 0; i < cw; i++)
                        coarse[i + cw * j] = (float)(height(GpuData.CellCentre(Math.Min(i * Block, W - 1), jt, W, H)) - level);
                });
                Parallel.For(0, H / Block, opt, bj =>
                {
                    for (int bi = 0; bi < W / Block; bi++)
                    {
                        float a = coarse[bi + cw * bj], b = coarse[bi + 1 + cw * bj], c = coarse[bi + cw * (bj + 1)], d = coarse[bi + 1 + cw * (bj + 1)];
                        float lo = Math.Min(Math.Min(a, b), Math.Min(c, d)), hi = Math.Max(Math.Max(a, b), Math.Max(c, d));
                        if (lo > SkipM || hi < -SkipM)
                        {
                            ushort fill = FftSea.ToHalf(lo > SkipM ? Clamp : -Clamp);
                            for (int y = 0; y < Block; y++) for (int x = 0; x < Block; x++) dst[bi * Block + x + W * (bj * Block + y)] = fill;
                            continue;
                        }
                        for (int y = 0; y < Block; y++)
                            for (int x = 0; x < Block; x++)
                            {
                                int i = bi * Block + x, j = bj * Block + y;
                                double h = height(GpuData.CellCentre(i, j, W, H)) - level;
                                dst[i + W * j] = FftSea.ToHalf((float)Math.Max(-Clamp, Math.Min(Clamp, h)));
                            }
                    }
                });
            }
            catch (OperationCanceledException) { return false; }
            catch (AggregateException ex) { if (tk.IsCancellationRequested) return false; throw ex.InnerException ?? ex; }
            return true;
        }

        /// <summary>The field at a unit direction from the centre: bilinear on texel centres, longitude wraps, latitude clamps (HW_CoastAt, number for number).</summary>
        internal static float Sample(ushort[] half, Vector3D d)
        {
            double lat = Math.Atan2(d.Y, Math.Sqrt(d.X * d.X + d.Z * d.Z)), lon = Math.Atan2(d.X, -d.Z);
            double fu = (lon + Math.PI) / (2 * Math.PI) * W - 0.5, fv = (0.5 - lat / Math.PI) * H - 0.5;
            int i0 = (int)Math.Floor(fu), j0 = (int)Math.Floor(fv);
            float tx = (float)(fu - i0), ty = (float)(fv - j0);
            int ia = ((i0 % W) + W) % W, ib = (((i0 + 1) % W) + W) % W, ja = Math.Max(0, Math.Min(H - 1, j0)), jb = Math.Max(0, Math.Min(H - 1, j0 + 1));
            var T = FftSea.HalfTable;
            float A = T[half[ia + W * ja]], B = T[half[ib + W * ja]], C = T[half[ia + W * jb]], D = T[half[ib + W * jb]];
            float top = A + (B - A) * tx, bot = C + (D - C) * tx;
            return top + (bot - top) * ty;
        }

        /// <summary>The pixel's coverage by the field (HW_GpuWet's coastCov): 1 at or under the drawn level, 0 over DryM, widened to the pixel's footprint aa.</summary>
        internal static float Cover(float coastH, float aa)
        {
            float v = coastH / Math.Max(DryM, aa);
            return 1f - (v < 0f ? 0f : v > 1f ? 1f : v);
        }

        /// <summary>The share of the tooth bridge (HW_Pass cover, 8-40 m) kept at this ground: none on land or at a shallow coast, all from 8 m of water.</summary>
        internal static float ToothScale(float coastH)
        {
            float v = -coastH / 8f;
            return v < 0f ? 0f : v > 1f ? 1f : v;
        }
    }
}
