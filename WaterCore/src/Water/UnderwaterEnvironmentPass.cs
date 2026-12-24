using System;
using System.Globalization;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;
#if !TIDEWRIGHT_HEADLESS
using RevRenderBus;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.D3DCompiler;
using DxBuffer = SharpDX.Direct3D11.Buffer;
using DxDevice = SharpDX.Direct3D11.Device;
#endif

namespace HopelessWater
{
    internal static class UnderwaterEnvironmentPass
    {
        internal const string ShaderResourceName = "HopelessWater.shaders.UnderwaterEnvironment.hlsl";
        internal const int CbVectors = 42;
        internal const int CbFloatCount = CbVectors * 4;

        internal static volatile bool Enabled = true;
        internal static float GodraysScale = 1f, CausticsScale = 1f, SnowScale = 1f, ShimmerScale = 1f;

        static readonly object SnapshotLock = new object();
        static Vector3D _eye;
        static Vector3 _up, _hue, _sun, _sunColor, _sigma;
        static float _depth, _kd, _frameLight, _cloudCov;
        static int _fogClass;
        static readonly float[] _room = new float[4];
        static bool _window, _valid;
        static WaterLake _waterBody;
        static int _snapshotTick;
        static long _draws;
        static int _drawTick = int.MinValue;
        static volatile string _fault;
        static int _faultCount;
        static volatile bool _ready;
        static Vector4 _bodyBurst = new Vector4(0f, 0f, 0f, -1f);
        static readonly Vector4[] _eventPos = { new Vector4(0f, 0f, 0f, -1f), new Vector4(0f, 0f, 0f, -1f), new Vector4(0f, 0f, 0f, -1f) };
        static readonly Vector4[] _eventMeta = { Vector4.Zero, Vector4.Zero, Vector4.Zero };

        static bool IsFinite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }
        static bool IsFinite(Vector3 v) { return IsFinite(v.X) && IsFinite(v.Y) && IsFinite(v.Z); }
        static float Sanitize(float v, float fallback) { return IsFinite(v) ? v : fallback; }
        static Vector3 Sanitize(Vector3 v, Vector3 fallback) { return IsFinite(v) ? v : fallback; }

        internal static string LoadEmbeddedShaderSource()
        {
            using (var stream = PluginAssets.Open(ShaderResourceName, PluginAssets.ShadersKey, "UnderwaterEnvironment.hlsl"))
            {
                if (stream == null) return null;
                using (var reader = new StreamReader(stream))
                    return HopelessWorlds.Pixels.WithGridWaterMask(reader.ReadToEnd());
            }
        }

        // Pure optics/brightness resolver: above-waterline DryRoom windows evaluate live body optics at
        // depth 0 with the exact MovingSurface.Fog() formula instead of inheriting stale FrameLight/FrameOptics.
        internal static void ResolveSnapshotOptics(bool aboveWaterWindow, HopelessWorlds.Optics liveOptics,
            Vector3 sun, Vector3 normUp, float rawSun, float sunScale, float cloud, float immersion,
            out HopelessWorlds.Optics optics, out float frameLight)
        {
            if (aboveWaterWindow)
            {
                optics = liveOptics;
                double sunDot = Vector3.Dot(sun, normUp);
                double day = Math.Max(0.05, Math.Min(1.0, (sunDot + 0.1) / 0.4));
                double bright, density;
                HopelessWorlds.WaterOptics.Underwater(optics, 0.0, day, sunDot, rawSun, immersion,
                    MovingSurface.ScatteredLight, MovingSurface.DirectLoss, out bright, out density);
                frameLight = (float)bright;
                if (!IsFinite(frameLight) || frameLight <= 1e-4f)
                    frameLight = HopelessWorlds.WaterOptics.GameMinBright;
                return;
            }
            optics = HopelessWorlds.WaterOptics.FrameOpticsOrDefault();
            frameLight = (float)HopelessWorlds.WaterOptics.FrameLight;
            if (frameLight <= 1e-4f || !IsFinite(frameLight))
            {
                float sunUp = Math.Max(0f, Vector3.Dot(sun, normUp));
                frameLight = Math.Max(HopelessWorlds.WaterOptics.GameMinBright, 0.35f * sunUp * sunScale * (float)(1.0 - 0.45 * cloud));
            }
        }

        // Called on the game thread before legacy underwater tint/sprites are submitted.
        internal static void PublishSnapshot(Vector3D eye, Vector3D up, float depth, bool hit,
            float p0, float p1, float p2, float p3, bool window, WaterLake waterBody)
        {
            Vector3 sun = Sandbox.Game.World.MySector.DirectionToSunNormalized;
            if (!IsFinite(sun) || sun.LengthSquared() < 1e-6f) sun = Vector3.Up;
            else sun = Vector3.Normalize(sun);

            float cleanDepth = IsFinite(depth) ? depth : 0f;
            bool upOk = !double.IsNaN(up.X) && !double.IsNaN(up.Y) && !double.IsNaN(up.Z)
                && !double.IsInfinity(up.X) && !double.IsInfinity(up.Y) && !double.IsInfinity(up.Z)
                && up.LengthSquared() > 0.25;
            Vector3 normUp = upOk ? Vector3.Normalize((Vector3)up) : Vector3.Up;

            double cloud, fogSky, sunVis;
            HopelessWorlds.UnderwaterState.ReadSky(out cloud, out fogSky, out sunVis);
            if (double.IsNaN(cloud) || double.IsInfinity(cloud)) cloud = 0.0;

            float rawSun = MovingSurface.SectorSunIntensity() ?? (float)HopelessWorlds.WaterOptics.DefaultSun;
            if (!IsFinite(rawSun) || rawSun <= 0f) rawSun = (float)HopelessWorlds.WaterOptics.DefaultSun;
            float sunScale = Math.Max(0.25f, Math.Min(3.0f, rawSun / (float)HopelessWorlds.WaterOptics.DefaultSun));

            bool aboveWaterWindow = window && !DisplayedSea.Submerged(cleanDepth);
            var liveOptics = aboveWaterWindow
                ? HopelessWorlds.WaterOptics.Of(waterBody != null ? MovingSurface.OpticsType(waterBody, eye) : HopelessWorlds.WaterOptics.Default)
                : HopelessWorlds.WaterOptics.FrameOpticsOrDefault();
            HopelessWorlds.Optics optics;
            float frameLight;
            ResolveSnapshotOptics(aboveWaterWindow, liveOptics, sun, normUp, rawSun, sunScale, (float)cloud,
                Revale.WaterVisuals.VisualSupport.Immersion, out optics, out frameLight);

            Vector3 underHue, sigma;
            HopelessWorlds.WaterOptics.CoastalDeep(optics, Math.Max(0.0, cleanDepth), out underHue, out sigma);
            underHue = Sanitize(underHue, new Vector3(0.02f, 0.14f, 0.24f));
            sigma = Sanitize(sigma, new Vector3(0.35f, 0.07f, 0.03f));
            int fogClass = HopelessWorlds.WaterOptics.FogClass(optics);

            lock (SnapshotLock)
            {
                _eye = eye;
                _valid = hit && upOk && IsFinite(depth);
                _up = normUp;
                _depth = cleanDepth;
                _window = window;
                _waterBody = waterBody;
                _room[0] = Sanitize(p0, 0f); _room[1] = Sanitize(p1, 0f); _room[2] = Sanitize(p2, 0f); _room[3] = Sanitize(p3, 0f);
                _hue = underHue;
                _kd = Math.Max(0.008f, Sanitize(optics.Kd, 0.06f));
                _sigma = sigma;
                _frameLight = Sanitize(frameLight, 0.08f);
                _cloudCov = (float)Math.Max(0.0, Math.Min(1.0, cloud));
                _fogClass = fogClass;
                _sun = sun;
                _sunColor = new Vector3(0.95f, 0.99f, 1.0f) * sunScale;
                _snapshotTick = Environment.TickCount;
                if (!_valid || window)
                {
                    _bodyBurst = new Vector4(0f, 0f, 0f, -1f);
                    _eventPos[0] = _eventPos[1] = _eventPos[2] = new Vector4(0f, 0f, 0f, -1f);
                    _eventMeta[0] = _eventMeta[1] = _eventMeta[2] = Vector4.Zero;
                }
            }
        }

        static Vector3D _charEffectsEye;

        internal static void ClearCharacterEffects()
        {
            lock (SnapshotLock)
            {
                _bodyBurst = new Vector4(0f, 0f, 0f, -1f);
                _eventPos[0] = _eventPos[1] = _eventPos[2] = new Vector4(0f, 0f, 0f, -1f);
                _eventMeta[0] = _eventMeta[1] = _eventMeta[2] = Vector4.Zero;
            }
        }

        static Vector4 SanitizeBurst(Vector4 v, bool active)
        {
            if (!active) return new Vector4(0f, 0f, 0f, -1f);
            if (!IsFinite(v.X) || !IsFinite(v.Y) || !IsFinite(v.Z) || !IsFinite(v.W))
                return new Vector4(0f, 0f, 0f, -1f);
            return v;
        }

        internal static void PublishCharacterEffects(Vector3D eye, Vector3D up, double eyeDepth, double time)
        {
            Vector4 body = new Vector4(0f, 0f, 0f, -1f);
            Vector4 bc; Vector2 buv; float brefl;
            if (HopelessWorlds.UnderParticles.BodyConstants(eye, up, eyeDepth, out bc, out buv, out brefl))
                body = SanitizeBurst(bc, true);

            Vector4 e0 = new Vector4(0f, 0f, 0f, -1f), e1 = new Vector4(0f, 0f, 0f, -1f), e2 = new Vector4(0f, 0f, 0f, -1f);
            Vector4 m0 = Vector4.Zero, m1 = Vector4.Zero, m2 = Vector4.Zero;
            Vector4 ec; Vector2 euv; float erefl; Vector3 en;
            if (HopelessWorlds.UnderParticles.EventConstants(0, eye, up, eyeDepth, time, out ec, out euv, out erefl, out en))
            {
                e0 = SanitizeBurst(ec, true);
                m0 = new Vector4(Sanitize(en.X, 0f), Sanitize(en.Y, 0f), Sanitize(en.Z, 0f), 0f);
            }
            if (HopelessWorlds.UnderParticles.EventConstants(5, eye, up, eyeDepth, time, out ec, out euv, out erefl, out en))
            {
                e1 = SanitizeBurst(ec, true);
                m1 = new Vector4(Sanitize(en.X, 0f), Sanitize(en.Y, 0f), Sanitize(en.Z, 0f), 0f);
            }
            if (HopelessWorlds.UnderParticles.EventConstants(6, eye, up, eyeDepth, time, out ec, out euv, out erefl, out en))
            {
                e2 = SanitizeBurst(ec, true);
                m2 = new Vector4(Sanitize(en.X, 0f), Sanitize(en.Y, 0f), Sanitize(en.Z, 0f), 0f);
            }

            lock (SnapshotLock)
            {
                _charEffectsEye = eye;
                _bodyBurst = body;
                _eventPos[0] = e0; _eventPos[1] = e1; _eventPos[2] = e2;
                _eventMeta[0] = m0; _eventMeta[1] = m1; _eventMeta[2] = m2;
            }
        }

        internal static bool IsDrawingThisFrame()
        {
#if !TIDEWRIGHT_HEADLESS
            // Armed-state check eliminates the 1-frame dive-entry double-draw flash while still falling
            // back cleanly to legacy visuals on MSAA, fault, disabled flag, or unhooked AfterTransparent.
            return Enabled && _fault == null && _bytecodeReady && WaterRenderBus.On
                && !RenderingMsaa()
                && RenderBus.IsStageHooked(RenderStage.AfterTransparent);
#else
            return false;
#endif
        }

        static bool RenderingMsaa()
        {
#if !TIDEWRIGHT_HEADLESS
            return RenderBus.IsMsaa();
#else
            return true;
#endif
        }

        internal static void PublishLiveFft(object fftSrvObj, float[] fftKeep16, float[] basisKeep8, WaterLake body, float scale)
        {
#if !TIDEWRIGHT_HEADLESS
            lock (FftLock)
            {
                _fft = fftSrvObj as ShaderResourceView;
                _fftBody = body;
                _fftScale = scale > 0f && IsFinite(scale) ? scale : 1f;
                if (fftKeep16 == null || fftKeep16.Length < 16 || basisKeep8 == null || basisKeep8.Length < 8)
                {
                    _fft = null;
                    return;
                }
                Array.Copy(fftKeep16, _fftValues, 16);
                Array.Copy(basisKeep8, _basisValues, 8);
            }
#endif
        }

        internal static void ClearLiveFft()
        {
#if !TIDEWRIGHT_HEADLESS
            lock (FftLock)
            {
                _fft = null;
                _fftBody = null;
            }
#endif
        }

        internal static void ResolutionChanged(int w, int h)
        {
            _ready = false;
            _drawTick = int.MinValue;
#if !TIDEWRIGHT_HEADLESS
            _width = w;
            _height = h;
            ClearLiveFft();
#endif
        }

        internal static void DeviceEnding()
        {
            _ready = false;
            _fault = null;
            _faultCount = 0;
            ClearLiveFft();
#if !TIDEWRIGHT_HEADLESS
            _width = 0;
            _height = 0;
            DropDevice();
#endif
        }

        internal static string Status()
        {
#if !TIDEWRIGHT_HEADLESS
            return "underfx " + (Enabled ? (_fault ?? (_ready ? "on" : "standby (activates underwater)")) : "off")
                + " mode=v5"
                + ", draws " + _draws.ToString(CultureInfo.InvariantCulture)
                + ", gpu=" + _gpuMs.ToString("0.000", CultureInfo.InvariantCulture) + " ms"
                + " [godrays=" + GodraysScale.ToString("0.##", CultureInfo.InvariantCulture)
                + " caustics=" + CausticsScale.ToString("0.##", CultureInfo.InvariantCulture)
                + " snow=" + SnowScale.ToString("0.##", CultureInfo.InvariantCulture)
                + " shimmer=" + ShimmerScale.ToString("0.##", CultureInfo.InvariantCulture) + "]";
#else
            return "underfx unavailable on dedicated server";
#endif
        }

#if !TIDEWRIGHT_HEADLESS
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static readonly object FftLock = new object();
        static readonly float[] _cbImage = new float[CbFloatCount];
        static readonly float[] _fftValues = new float[16], _basisValues = new float[8];
        static readonly float[] _fftLocal = new float[16], _basisLocal = new float[8];
        static readonly float[] _cascade = new float[24];
        static ShaderResourceView _fft;
        static WaterLake _fftBody;
        static float _fftScale;
        static IntPtr _devicePtr;
        static VertexShader _vs;
        static PixelShader _ps;
        static DxBuffer _cb;
        static SamplerState _sampler;
        static int _width, _height;
        static Func<Vector3D> _camera;
        static Func<Matrix> _inverseView, _projection, _viewProjection;
        static MethodInfo _setBlend, _setDepth, _setRaster;
        static readonly object[] _blendArgs = new object[2], _depthArgs = { null, 0 }, _rasterArgs = new object[1];
        static Query[] _dis = new Query[3], _begin = new Query[3], _end = new Query[3];
        static bool[] _pending = new bool[3];
        static int _slot;
        static double _gpuMs;
        static int _precompileStarted;
        static readonly object _precompileLock = new object();
        static volatile bool _bytecodeReady;
        static byte[] _precompiledVs;
        static byte[] _precompiledPs;
        static volatile bool _precompileLogged;

        internal const int DiskCacheMagic = unchecked((int)0x52545343);
        internal const int DiskCacheVersion = 1;
        internal const int DiskCacheMinPayload = 16;
        internal const int DiskCacheMaxPayload = 16 * 1024 * 1024;
        static readonly Guid ShaderModuleVersionId = typeof(ShaderBytecode).Module.ModuleVersionId;

        internal static string DefaultShaderCacheDirectory()
        {
            string root = null;
            try { root = VRage.FileSystem.MyFileSystem.UserDataPath; } catch (Exception) { }
            if (string.IsNullOrEmpty(root))
                root = AppDomain.CurrentDomain.BaseDirectory;
            if (string.IsNullOrEmpty(root))
                root = ".";
            return Path.Combine(root, "Tidewright", "ShaderCache");
        }

        internal static string ComputeCacheKey(string source, string entryPoint, string profile, ShaderFlags flags)
        {
            if (source == null) source = string.Empty;
            if (entryPoint == null) entryPoint = string.Empty;
            if (profile == null) profile = string.Empty;
            byte[] entryB = Encoding.UTF8.GetBytes(entryPoint);
            byte[] profileB = Encoding.UTF8.GetBytes(profile);
            byte[] sourceB = Encoding.UTF8.GetBytes(source);
            byte[] guidB = ShaderModuleVersionId.ToByteArray();
            int total = 4 + guidB.Length + 4 + entryB.Length + 4 + profileB.Length + 4 + sourceB.Length;
            var buf = new byte[total];
            int o = 0;
            System.Buffer.BlockCopy(BitConverter.GetBytes(DiskCacheVersion), 0, buf, o, 4); o += 4;
            System.Buffer.BlockCopy(guidB, 0, buf, o, guidB.Length); o += guidB.Length;
            System.Buffer.BlockCopy(BitConverter.GetBytes(entryB.Length), 0, buf, o, 4); o += 4;
            System.Buffer.BlockCopy(entryB, 0, buf, o, entryB.Length); o += entryB.Length;
            System.Buffer.BlockCopy(BitConverter.GetBytes(profileB.Length), 0, buf, o, 4); o += 4;
            System.Buffer.BlockCopy(profileB, 0, buf, o, profileB.Length); o += profileB.Length;
            System.Buffer.BlockCopy(BitConverter.GetBytes((int)flags), 0, buf, o, 4); o += 4;
            System.Buffer.BlockCopy(sourceB, 0, buf, o, sourceB.Length);
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(buf);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        internal static bool TryReadDiskCache(string cacheDirectory, string cacheKey, out byte[] dxbc)
        {
            dxbc = null;
            if (string.IsNullOrEmpty(cacheDirectory) || string.IsNullOrEmpty(cacheKey)) return false;
            try
            {
                string path = Path.Combine(cacheDirectory, cacheKey + ".dxbc");
                if (!File.Exists(path)) return false;
                byte[] file = File.ReadAllBytes(path);
                if (file.Length < 48) return false;
                int magic = BitConverter.ToInt32(file, 0);
                int ver = BitConverter.ToInt32(file, 4);
                int len = BitConverter.ToInt32(file, 8);
                if (magic != DiskCacheMagic || ver != DiskCacheVersion) return false;
                if (len < DiskCacheMinPayload || len > DiskCacheMaxPayload) return false;
                if (file.Length != 44 + len) return false;
                byte[] expected = new byte[32];
                System.Buffer.BlockCopy(file, 12, expected, 0, 32);
                byte[] payload = new byte[len];
                System.Buffer.BlockCopy(file, 44, payload, 0, len);
                using (var sha = SHA256.Create())
                {
                    byte[] actual = sha.ComputeHash(payload);
                    for (int i = 0; i < 32; i++) if (actual[i] != expected[i]) return false;
                }
                if (len < 4 || BitConverter.ToInt32(payload, 0) != unchecked((int)0x43425844)) return false;
                dxbc = payload;
                return true;
            }
            catch (Exception)
            {
                dxbc = null;
                return false;
            }
        }

        internal static bool TryWriteDiskCache(string cacheDirectory, string cacheKey, byte[] dxbc)
        {
            if (string.IsNullOrEmpty(cacheDirectory) || string.IsNullOrEmpty(cacheKey) || dxbc == null) return false;
            if (dxbc.Length < DiskCacheMinPayload || dxbc.Length > DiskCacheMaxPayload) return false;
            if (dxbc.Length < 4 || BitConverter.ToInt32(dxbc, 0) != unchecked((int)0x43425844)) return false;
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                byte[] hash;
                using (var sha = SHA256.Create()) hash = sha.ComputeHash(dxbc);
                var file = new byte[44 + dxbc.Length];
                System.Buffer.BlockCopy(BitConverter.GetBytes(DiskCacheMagic), 0, file, 0, 4);
                System.Buffer.BlockCopy(BitConverter.GetBytes(DiskCacheVersion), 0, file, 4, 4);
                System.Buffer.BlockCopy(BitConverter.GetBytes(dxbc.Length), 0, file, 8, 4);
                System.Buffer.BlockCopy(hash, 0, file, 12, 32);
                System.Buffer.BlockCopy(dxbc, 0, file, 44, dxbc.Length);
                string path = Path.Combine(cacheDirectory, cacheKey + ".dxbc");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, file);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    return true;
                }
                catch (Exception)
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool HasPrecompiledBytecode =>
            _bytecodeReady && _precompiledVs != null && _precompiledVs.Length > 0
            && _precompiledPs != null && _precompiledPs.Length > 0;

        internal static void StartPrecompile()
        {
            if (Interlocked.CompareExchange(ref _precompileStarted, 1, 0) != 0) return;
            Task.Run((Action)PrecompileWorker);
        }

        static void PrecompileWorker()
        {
            long compileMs = 0;
            try
            {
                string source = LoadEmbeddedShaderSource();
                if (string.IsNullOrEmpty(source)) throw new FileNotFoundException(ShaderResourceName);
                string cacheDir = DefaultShaderCacheDirectory();
                var flags = ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors;
                byte[] vs = TryLoadOrCompile(source, "vs_main", "vs_5_0", flags, cacheDir, ref compileMs);
                byte[] ps = TryLoadOrCompile(source, "ps_main", "ps_5_0", flags, cacheDir, ref compileMs);
                lock (_precompileLock)
                {
                    _precompiledVs = vs;
                    _precompiledPs = ps;
                    _bytecodeReady = true;
                }
                if (!_precompileLogged)
                {
                    _precompileLogged = true;
                    if (compileMs > 0)
                        Log.Line("underfx: shader ready (compiled in " + compileMs.ToString(CultureInfo.InvariantCulture) + " ms)");
                    else
                        Log.Line("underfx: shader ready (disk cache)");
                }
            }
            catch (Exception ex)
            {
                _fault = ex.Message;
                if (!_precompileLogged)
                {
                    _precompileLogged = true;
                    Log.Line("underfx: shader OFF -- " + ex);
                }
            }
        }

        static byte[] TryLoadOrCompile(string source, string entry, string profile, ShaderFlags flags,
            string cacheDir, ref long compileMs)
        {
            string key = ComputeCacheKey(source, entry, profile, flags);
            byte[] dxbc;
            if (TryReadDiskCache(cacheDir, key, out dxbc)) return dxbc;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using (var bc = ShaderBytecode.Compile(source, entry, profile, flags))
            {
                if (bc.Bytecode == null) throw new InvalidOperationException(entry + " compile returned null: " + bc.Message);
                dxbc = (byte[])bc.Bytecode.Data.Clone();
            }
            compileMs += sw.ElapsedMilliseconds;
            TryWriteDiskCache(cacheDir, key, dxbc);
            return dxbc;
        }

        internal static bool CompileForTest(out byte[] vsBytecode, out byte[] psBytecode, out string error)
        {
            vsBytecode = null;
            psBytecode = null;
            error = null;
            try
            {
                string source = LoadEmbeddedShaderSource();
                if (string.IsNullOrEmpty(source)) { error = "missing embedded resource " + ShaderResourceName; return false; }
                using (var v = ShaderBytecode.Compile(source, "vs_main", "vs_5_0", ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors))
                {
                    if (v.Bytecode == null) { error = "vs_main compile returned null: " + v.Message; return false; }
                    vsBytecode = (byte[])v.Bytecode.Data.Clone();
                }
                using (var p = ShaderBytecode.Compile(source, "ps_main", "ps_5_0", ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors))
                {
                    if (p.Bytecode == null) { error = "ps_main compile returned null: " + p.Message; return false; }
                    psBytecode = (byte[])p.Bytecode.Data.Clone();
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        static void Put(int i, float x, float y, float z, float w)
        {
            int p = 4 * i;
            _cbImage[p] = x; _cbImage[p + 1] = y; _cbImage[p + 2] = z; _cbImage[p + 3] = w;
        }

        static void Put(int i, Vector4 v) { Put(i, v.X, v.Y, v.Z, v.W); }

        static void PutColumn(int i, Matrix m, int col)
        {
            if (col == 0) Put(i, m.M11, m.M21, m.M31, m.M41);
            else if (col == 1) Put(i, m.M12, m.M22, m.M32, m.M42);
            else if (col == 2) Put(i, m.M13, m.M23, m.M33, m.M43);
            else Put(i, m.M14, m.M24, m.M34, m.M44);
        }

        static Func<T> Getter<T>(FieldInfo env, FieldInfo matrices, string name)
        {
            var field = matrices.FieldType.GetField(name, All);
            if (field == null || field.FieldType != typeof(T))
                throw new MissingFieldException(matrices.FieldType.FullName, name);
            return Expression.Lambda<Func<T>>(
                Expression.Field(Expression.Field(Expression.Field(null, env), matrices), field)).Compile();
        }

        static void InitReflection(Render11Handles h)
        {
            if (_camera != null) return;
            var type = h.Render11Type;
            var env = type.GetField("Environment", All);
            var matrices = env.FieldType.GetField("Matrices", All);
            _camera = Getter<Vector3D>(env, matrices, "CameraPosition");
            _inverseView = Getter<Matrix>(env, matrices, "InvViewAt0");
            _projection = Getter<Matrix>(env, matrices, "Projection");
            _viewProjection = Getter<Matrix>(env, matrices, "ViewProjectionAt0");
            _setBlend = h.SetBlendState;
            _setDepth = h.SetDepthStencilState;
            _setRaster = h.SetRasterizerState;
            if (_setBlend == null || _setDepth == null || _setRaster == null)
                throw new MissingMethodException("MyRenderContext state setters");
        }

        static void Dispose(ref IDisposable resource)
        {
            if (resource != null)
            {
                try { resource.Dispose(); } catch (Exception) { }
                resource = null;
            }
        }

        static void DropDevice()
        {
            IDisposable r = _vs; Dispose(ref r); _vs = null;
            r = _ps; Dispose(ref r); _ps = null;
            r = _cb; Dispose(ref r); _cb = null;
            r = _sampler; Dispose(ref r); _sampler = null;
            for (int i = 0; i < 3; i++)
            {
                r = _dis[i]; Dispose(ref r); _dis[i] = null;
                r = _begin[i]; Dispose(ref r); _begin[i] = null;
                r = _end[i]; Dispose(ref r); _end[i] = null;
                _pending[i] = false;
            }
            _devicePtr = IntPtr.Zero;
            _slot = 0;
            _ready = false;
        }

        static bool CreateGpuObjects(DxDevice device)
        {
            if (device == null || device.NativePointer == IntPtr.Zero) return false;
            if (_devicePtr == device.NativePointer && _vs != null && _ps != null && _cb != null) return true;
            byte[] vsBytes, psBytes;
            lock (_precompileLock)
            {
                vsBytes = _precompiledVs;
                psBytes = _precompiledPs;
            }
            if (vsBytes == null || psBytes == null) return false;
            DropDevice();
            _devicePtr = device.NativePointer;
            try
            {
                using (var vsData = new ShaderBytecode(vsBytes))
                using (var psData = new ShaderBytecode(psBytes))
                {
                    _vs = new VertexShader(device, vsData);
                    _ps = new PixelShader(device, psData);
                }
                _cb = new DxBuffer(device, new BufferDescription
                {
                    SizeInBytes = CbVectors * 16,
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ConstantBuffer,
                    CpuAccessFlags = CpuAccessFlags.Write
                });
                _sampler = new SamplerState(device, new SamplerStateDescription
                {
                    Filter = Filter.MinMagMipLinear,
                    AddressU = TextureAddressMode.Clamp,
                    AddressV = TextureAddressMode.Clamp,
                    AddressW = TextureAddressMode.Clamp,
                    MaximumLod = float.MaxValue
                });
                for (int i = 0; i < 3; i++)
                {
                    _dis[i] = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint });
                    _begin[i] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
                    _end[i] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
                }
                return true;
            }
            catch (Exception ex)
            {
                _fault = ex.Message;
                Log.Line("underfx: shader OFF -- " + ex);
                DropDevice();
                return false;
            }
        }

        static bool Ensure(DxDevice device)
        {
            if (!_bytecodeReady) return false;
            return CreateGpuObjects(device);
        }


        // Packed RoomMask: four 23-bit words decoded on the CPU once per frame.
        static int Take(uint a, uint b, uint c, uint d, ref int pos, int n)
        {
            int value = 0;
            for (int i = 0; i < n; i++, pos++)
            {
                int word = pos / 23, bit = pos % 23;
                uint v = word == 0 ? a : word == 1 ? b : word == 2 ? c : d;
                value |= (int)((v >> bit) & 1) << i;
            }
            return value;
        }

        static float Signed(int n) { return n >= 2048 ? n - 4096 : n; }

        internal static void DecodeRoomMask(float r0, float r1, float r2, float r3, Vector3 up,
            out Vector3 roomMin, out Vector3 roomMax, out Vector3 right, out Vector3 forward)
        {
            int pos = 0;
            uint a = (uint)r0, b = (uint)r1, c = (uint)r2, d = (uint)r3;
            float scale = Take(a, b, c, d, ref pos, 1) != 0 ? 0.05f : 0.01f;
            roomMin = new Vector3(
                Signed(Take(a, b, c, d, ref pos, 12)) * scale,
                Signed(Take(a, b, c, d, ref pos, 12)) * scale,
                Signed(Take(a, b, c, d, ref pos, 12)) * scale);
            roomMax = new Vector3(
                Signed(Take(a, b, c, d, ref pos, 12)) * scale,
                Signed(Take(a, b, c, d, ref pos, 12)) * scale,
                Signed(Take(a, b, c, d, ref pos, 12)) * scale);
            float yaw = (Take(a, b, c, d, ref pos, 10) / 1023f) * 6.2831853f - 3.14159265f;
            Vector3 axis = Math.Abs(up.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
            Vector3 e = Vector3.Normalize(Vector3.Cross(up, axis));
            Vector3 e2 = Vector3.Normalize(Vector3.Cross(e, up));
            right = e * (float)Math.Cos(yaw) + e2 * (float)Math.Sin(yaw);
            forward = Vector3.Normalize(Vector3.Cross(up, right));
        }

        static void PackRoom(float r0, float r1, float r2, float r3, Vector3 up, Vector3D eyeShift, bool exactExit)
        {
            Vector3 rmin, rmax, right, fwd;
            DecodeRoomMask(r0, r1, r2, r3, up, out rmin, out rmax, out right, out fwd);
            // Rebase room bounds from snapshot eye to render-thread camera position so fast submarines stay aligned.
            Vector3 shiftLocal = new Vector3(
                (float)Vector3D.Dot(eyeShift, right),
                (float)Vector3D.Dot(eyeShift, up),
                (float)Vector3D.Dot(eyeShift, fwd));
            rmin += shiftLocal;
            rmax += shiftLocal;
            Put(18, rmin.X, rmin.Y, rmin.Z, 1f);
            Put(19, rmax.X, rmax.Y, rmax.Z, exactExit ? 1f : 0f);
            Put(20, right.X, right.Y, right.Z, 0f);
            Put(21, up.X, up.Y, up.Z, 0f);
            Put(22, fwd.X, fwd.Y, fwd.Z, 0f);
        }

        static bool TryBag(string key, long gen, IntPtr ptr, out object[] bag)
        {
            bag = RenderBus.TryAcquireSharedResource(key, gen);
            if (bag == null) return false;
            object owner = bag[SharedResourceBag.IdxDevicePtr];
            var srv = bag[SharedResourceBag.IdxSrvObject] as ShaderResourceView;
            if (!(owner is IntPtr) || (IntPtr)owner != ptr || srv == null || srv.IsDisposed || srv.NativePointer == IntPtr.Zero)
            {
                bag = null;
                return false;
            }
            return true;
        }

        static void ReadTimer(DeviceContext ctx, int slot)
        {
            if (!_pending[slot] || ctx.TypeInfo != DeviceContextType.Immediate) return;
            QueryDataTimestampDisjoint dj;
            long a, b;
            if (!ctx.GetData(_dis[slot], AsynchronousFlags.DoNotFlush, out dj)
                || !ctx.GetData(_begin[slot], AsynchronousFlags.DoNotFlush, out a)
                || !ctx.GetData(_end[slot], AsynchronousFlags.DoNotFlush, out b))
                return;
            _pending[slot] = false;
            if (!dj.Disjoint && dj.Frequency > 0 && b >= a)
            {
                double ms = (b - a) * 1000.0 / dj.Frequency;
                _gpuMs = ms;
            }
        }

        internal static void Draw(StageContext sc)
        {
            StartPrecompile();
            if (!Enabled || _fault != null || sc.Msaa || sc.RenderContext == null || sc.DeviceContext == null || sc.LBuffer == null) return;
            var ctx = sc.DeviceContext;
            var h = RenderBus.Handles;
            object rc = sc.RenderContext;
            bool bound = false;
            try
            {
                if (h == null) return;
                InitReflection(h);

                Vector3D cam = _camera();
                Vector3D snapEye;
                Vector3 up, hue, sun, sunColor, sigma;
                float depth, kd, frameLight, cloudCov;
                int fogClass;
                bool room, valid;
                WaterLake waterBody;
                float r0, r1, r2, r3;
                Vector4 bodyBurst, ep0, ep1, ep2, em0, em1, em2;
                Vector3D charEye;
                lock (SnapshotLock)
                {
                    snapEye = _eye;
                    charEye = _charEffectsEye;
                    valid = _valid
                        && unchecked((uint)(Environment.TickCount - _snapshotTick)) < 250u
                        && Vector3D.DistanceSquared(cam, _eye) < 2500.0;
                    up = _up; hue = _hue; depth = _depth; kd = _kd;
                    frameLight = _frameLight; cloudCov = _cloudCov; fogClass = _fogClass;
                    sun = _sun; sunColor = _sunColor; sigma = _sigma;
                    room = _window; r0 = _room[0]; r1 = _room[1]; r2 = _room[2]; r3 = _room[3];
                    waterBody = _waterBody;
                    bodyBurst = _bodyBurst;
                    ep0 = _eventPos[0]; ep1 = _eventPos[1]; ep2 = _eventPos[2];
                    em0 = _eventMeta[0]; em1 = _eventMeta[1]; em2 = _eventMeta[2];
                }
                // Rebase eye depth to render-thread camera and world-anchored bubble bursts from their own snapshot origin.
                Vector3D eyeShift = snapEye - cam;
                depth += (float)Vector3D.Dot(eyeShift, up);
                Vector3D charShift = charEye - cam;
                if (bodyBurst.W >= 0f) { bodyBurst.X += (float)charShift.X; bodyBurst.Y += (float)charShift.Y; bodyBurst.Z += (float)charShift.Z; }
                if (ep0.W >= 0f) { ep0.X += (float)charShift.X; ep0.Y += (float)charShift.Y; ep0.Z += (float)charShift.Z; }
                if (ep1.W >= 0f) { ep1.X += (float)charShift.X; ep1.Y += (float)charShift.Y; ep1.Z += (float)charShift.Z; }
                if (ep2.W >= 0f) { ep2.X += (float)charShift.X; ep2.Y += (float)charShift.Y; ep2.Z += (float)charShift.Z; }

                DxDevice dev = RenderBus.GetDevice();
                // PUL-82: compare native pointers without wrapping ctx.Device in using().
                var ctxDev = ctx.Device;
                if (_bytecodeReady && dev != null && ctxDev != null && dev.NativePointer == ctxDev.NativePointer
                    && (_vs == null || _ps == null || _devicePtr != dev.NativePointer))
                    CreateGpuObjects(dev);

                if (!valid || !IsFinite(depth) || (depth <= 0.002f && !room)) return;

                if (dev == null || ctxDev == null || dev.NativePointer != ctxDev.NativePointer) return;
                if (!Ensure(dev)) return;

                Matrix inv = _inverseView(), proj = _projection(), vp = _viewProjection();
                if (Math.Abs(proj.M11) < 1e-6f || Math.Abs(proj.M22) < 1e-6f || Math.Abs(proj.M43) < 1e-12f) return;

                object scene = sc.GetSceneCopy(), depthCopy = sc.GetDepthCopy();
                if (scene == null || depthCopy == null) return;
                var sceneSrv = h.GetRawSrv(scene);
                var depthSrv = h.GetRawSrv(h.GetDepthSrvBindable(depthCopy));
                if (sceneSrv == null || depthSrv == null) return;

                int w = _width, ht = _height;
                if (w <= 0 || ht <= 0)
                {
                    using (var res = sceneSrv.Resource)
                    using (var tex = res.QueryInterface<Texture2D>())
                    {
                        w = tex.Description.Width;
                        ht = tex.Description.Height;
                        _width = w;
                        _height = ht;
                    }
                }
                if (w <= 0 || ht <= 0) return;

                Put(0, inv.M11, inv.M12, inv.M13, 1f / proj.M11);
                Put(1, inv.M21, inv.M22, inv.M23, 1f / proj.M22);
                Put(2, -inv.M31, -inv.M32, -inv.M33, proj.M31 / proj.M11);
                Put(3, proj.M32 / proj.M22, proj.M33, proj.M43, (float)(WaterBody.Time % 4096.0));
                for (int col = 0; col < 4; col++) PutColumn(4 + col, vp, col);
                Put(8, w, ht, 1f / w, 1f / ht);
                Put(9, up.X, up.Y, up.Z, depth);
                Put(10, sun.X, sun.Y, sun.Z, cloudCov);
                Put(11, sunColor.X, sunColor.Y, sunColor.Z, fogClass);
                Put(12, -sun.X, -sun.Y, -sun.Z, 0.18f);
                Put(13, sigma.X, sigma.Y, sigma.Z, kd);
                Put(14, hue.X, hue.Y, hue.Z, frameLight);
                Put(15, GpuWave4.ComputePhaseAnchorOffset(cam));
                Put(16, GodraysScale, CausticsScale, SnowScale, ShimmerScale);
                Put(18, 0f, 0f, 0f, 0f);
                Put(19, 0f, 0f, 0f, 0f);
                var roomView = room ? GridWaterMask.BorrowRoomView(cam, _devicePtr) : null;
                if (room) PackRoom(r0, r1, r2, r3, up, eyeShift, roomView != null);

                ShaderResourceView fft;
                bool fftOk;
                float fftScale = 0f;
                lock (FftLock)
                {
                    fft = _fft;
                    fftOk = fft != null && !fft.IsDisposed && fft.NativePointer != IntPtr.Zero;
                    if (fftOk)
                    {
                        if (waterBody != null && ReferenceEquals(waterBody, _fftBody)) fftScale = _fftScale;
                        Array.Copy(_fftValues, _fftLocal, 16);
                        Array.Copy(_basisValues, _basisLocal, 8);
                    }
                }
                if (fftOk)
                {
                    for (int i = 0; i < 3; i++)
                        Put(23 + i, _fftLocal[i * 4], _fftLocal[i * 4 + 1], _fftLocal[i * 4 + 2], _fftLocal[i * 4 + 3]);
                    Put(26, _fftLocal[13], fftScale, 0f, _fftLocal[15]);
                    Put(27, _basisLocal[0], _basisLocal[1], _basisLocal[2], 0f);
                    Put(28, _basisLocal[4], _basisLocal[5], _basisLocal[6], 0f);
                }
                else
                {
                    for (int i = 0; i < 6; i++) Put(23 + i, 0f, 0f, 0f, 0f);
                }

                object[] hiz = null, casc = null;
                long gen = RenderBus.CurrentFrameGen;
                bool hasHiz = RenderBus.SupportsSharedResources && TryBag(SharedResourceKeys.OpaqueDepthPyramid, gen, _devicePtr, out hiz);
                if (hasHiz)
                {
                    // Guard against viewport/pyramid dimension mismatch during resizes before binding Hi-Z.
                    object bw = hiz[SharedResourceBag.IdxWidth], bh = hiz[SharedResourceBag.IdxHeight];
                    if (!(bw is int) || !(bh is int) || (int)bw != w || (int)bh != ht)
                        hasHiz = false;
                }
                bool hasCascade = RenderBus.SupportsSharedResources && TryBag(SharedResourceKeys.CloudShadowCascade, gen > 0 ? gen - 1 : 0, _devicePtr, out casc);
                if (hasCascade)
                {
                    var meta = casc[SharedResourceBag.IdxMetadata] as float[];
                    object stamp = casc[SharedResourceBag.IdxFrameGen];
                    Vector3D old;
                    if (meta == null || meta.Length < 24 || !(stamp is long) || !GpuWave4.CameraAt((long)stamp, out old))
                        hasCascade = false;
                    else
                    {
                        Array.Copy(meta, _cascade, 24);
                        GpuWave4.RebaseCascade(_cascade, cam, old);
                    }
                }
                for (int i = 0; i < 6; i++)
                {
                    if (hasCascade)
                        Put(29 + i, _cascade[i * 4], _cascade[i * 4 + 1], _cascade[i * 4 + 2], _cascade[i * 4 + 3]);
                    else
                        Put(29 + i, 0f, 0f, 0f, 0f);
                }

                if (RenderBus.SupportsSharedResources)
                {
                    var night = RenderBus.TryAcquireSharedResource(SharedResourceKeys.NightSkyState, gen > 0 ? gen - 1 : 0);
                    var nm = night == null ? null : night[SharedResourceBag.IdxMetadata] as float[];
                    if (nm != null && nm.Length >= 4
                        && IsFinite(nm[0]) && IsFinite(nm[1]) && IsFinite(nm[2]) && IsFinite(nm[3])
                        && (nm[0] * nm[0] + nm[1] * nm[1] + nm[2] * nm[2]) > 0.25f)
                        Put(12, nm[0], nm[1], nm[2], Math.Max(0f, Math.Min(1f, nm[3])));
                }

                Put(17, fftOk ? 1f : 0f, hasHiz ? 1f : 0f, hasCascade ? 1f : 0f, GpuWave4.HighQuality ? 1f : 0f);
                Put(35, bodyBurst);
                Put(36, ep0); Put(37, ep1); Put(38, ep2);
                Put(39, em0); Put(40, em1); Put(41, em2);

                var mapped = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                try { Marshal.Copy(_cbImage, 0, mapped.DataPointer, _cbImage.Length); }
                finally { ctx.UnmapSubresource(_cb, 0); }

                if (ctx.TypeInfo == DeviceContextType.Immediate) ReadTimer(ctx, _slot);
                int timerSlot = _slot;
                _slot = (_slot + 1) % 3;
                bool timing = ctx.TypeInfo == DeviceContextType.Immediate && !_pending[timerSlot];

                // Set OM/RS/DS through MyRenderContext so Keen's managed state caches stay synchronized.
                bound = true;
                _setBlend.Invoke(rc, _blendArgs);
                h.SetDepthIgnore(rc);
                h.SetRasterNocull(rc);
                h.SetScreenViewport(rc);
                h.SetRtv(rc, sc.LBuffer);
                h.SetTopologyAndLayout(rc, PrimitiveTopology.TriangleList, null);
                h.SetShaders(rc, _vs, _ps);
                h.SetPsSrv(rc, 1, null);
                h.SetPsSrv(rc, 3, null);
                ctx.PixelShader.SetShaderResource(1, depthSrv);
                ctx.PixelShader.SetShaderResource(3, sceneSrv);
                ctx.PixelShader.SetShaderResource(46, fftOk ? fft : null);
                if (roomView != null) ctx.PixelShader.SetShaderResource(GridWaterMask.Slot, roomView);
                ctx.PixelShader.SetShaderResource(101, hasHiz ? (ShaderResourceView)hiz[SharedResourceBag.IdxSrvObject] : null);
                ctx.PixelShader.SetShaderResource(102, hasCascade ? (ShaderResourceView)casc[SharedResourceBag.IdxSrvObject] : null);
                ctx.PixelShader.SetConstantBuffer(13, _cb);
                ctx.PixelShader.SetSampler(12, _sampler);

                if (timing)
                {
                    ctx.Begin(_dis[timerSlot]);
                    ctx.End(_begin[timerSlot]);
                }
                try { h.Draw(rc, 3, 0); }
                finally
                {
                    if (timing)
                    {
                        ctx.End(_end[timerSlot]);
                        ctx.End(_dis[timerSlot]);
                        _pending[timerSlot] = true;
                    }
                }
                _draws++;
                _drawTick = Environment.TickCount;
                _faultCount = 0;
                _ready = true;
            }
            catch (Exception ex)
            {
                _ready = false;
                if (++_faultCount >= 3)
                {
                    _fault = ex.Message;
                    Log.Line("underfx: OFF after 3 faults, legacy underwater visuals retained -- " + ex);
                }
                else
                    Log.Line("underfx: fault #" + _faultCount + " -- " + ex.Message);
            }
            finally
            {
                if (bound)
                {
                    // PUL-75: unbind every slot independently so a device-lost throw cannot leak downstream bindings.
                    try { h?.SetPsSrv(rc, 1, null); } catch (Exception) { }
                    try { h?.SetPsSrv(rc, 3, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetShaderResource(1, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetShaderResource(3, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetShaderResource(46, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetShaderResource(GridWaterMask.Slot, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetShaderResource(101, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetShaderResource(102, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetConstantBuffer(13, null); } catch (Exception) { }
                    try { ctx.PixelShader.SetSampler(12, null); } catch (Exception) { }
                    try { h?.SetRtvNull(rc); } catch (Exception) { }
                    try { _setBlend?.Invoke(rc, _blendArgs); } catch (Exception) { }
                    try { _setDepth?.Invoke(rc, _depthArgs); } catch (Exception) { }
                    try { _setRaster?.Invoke(rc, _rasterArgs); } catch (Exception) { }
                }
            }
        }
#endif
    }
}
