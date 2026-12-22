// HOPELESS WORLDS SHARED SOURCE: XAudio2 underwater low-pass & volume dampening filter.
// Submerging the player's camera smoothly low-pass filters and dampens all SE world/ship/weather/mod
// voices in VRage.Audio.MyCueBank.m_voiceSoundPools while leaving Hopeless Waters' own unpooled
// underwater audio channels, HUD/UI voices (m_voiceHudPools), and Music (m_voiceMusicPools) clear.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Sandbox.Game.World;
using SharpDX.Multimedia;
using SharpDX.XAudio2;
using VRage.Audio;

namespace HopelessWorlds
{
    public static class UnderwaterAudioFilter
    {
        const float AirCutoffHz = 20000f;
        const float SurfaceCutoffHz = 360f;
        const float DeepCutoffHz = 220f;
        const float SurfaceVolumeScale = 0.48f;
        const float DeepVolumeScale = 0.30f;
        const double DepthScaleMeters = 15.0;
        const double TauInSeconds = 0.08;
        const double TauOutSeconds = 0.14;
        const float BypassThreshold = 1e-4f;
        const float UnderwaterOneOverQ = 0.85f;
        const float VolumeUpdateThreshold = 0.003f;

        // ------------------------------------------------------------------ pure acoustic math

        public static float ComputeCutoffHz(float muffle, double depthMeters)
        {
            float m = Clamp01(muffle);
            if (m <= BypassThreshold) return AirCutoffHz;
            double depth = (depthMeters > 0.0 && !double.IsNaN(depthMeters) && !double.IsInfinity(depthMeters)) ? depthMeters : 0.0;
            float depthT = Clamp((float)(depth / DepthScaleMeters), 0f, 1f);
            float subHz = Lerp(SurfaceCutoffHz, DeepCutoffHz, depthT);
            return AirCutoffHz * (float)Math.Pow(subHz / AirCutoffHz, m);
        }

        public static float ComputeXAudio2FilterFrequency(float cutoffHz, int sampleRate)
        {
            if (sampleRate <= 0 || float.IsNaN(cutoffHz) || float.IsInfinity(cutoffHz)) return 1.0f;
            if (cutoffHz >= sampleRate / 6.0f) return 1.0f;
            if (cutoffHz <= 0f) return 0.002f;
            double rad = 2.0 * Math.Sin(Math.PI * cutoffHz / sampleRate);
            return Clamp((float)rad, 0.002f, 1.0f);
        }

        public static float ComputeVolumeScale(float muffle, double depthMeters)
        {
            float m = Clamp01(muffle);
            double depth = (depthMeters > 0.0 && !double.IsNaN(depthMeters) && !double.IsInfinity(depthMeters)) ? depthMeters : 0.0;
            float depthT = Clamp((float)(depth / DepthScaleMeters), 0f, 1f);
            float subGain = Lerp(SurfaceVolumeScale, DeepVolumeScale, depthT);
            return Lerp(1.0f, subGain, m);
        }

        public static float StepMuffle(float current, bool submerged, double dt)
        {
            float cur = Clamp01(current);
            if (dt <= 0.0 || double.IsNaN(dt) || double.IsInfinity(dt)) return cur;
            double tau = submerged ? TauInSeconds : TauOutSeconds;
            double target = submerged ? 1.0 : 0.0;
            double alpha = 1.0 - Math.Exp(-dt / tau);
            float next = (float)(cur + (target - cur) * alpha);
            return Clamp(next, 0f, 1f);
        }

        static float Clamp(float value, float min, float max)
        {
            if (float.IsNaN(value)) return min;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value <= 0f) return 0f;
            if (value >= 1f) return 1f;
            return value;
        }

        static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * t;
        }

        // ------------------------------------------------------------------ client-only entry points
        // All SharpDX.XAudio2 interactions live inside NativeRuntime and are called through NoInlining
        // gates behind Net.Dedicated checks so dedicated servers (Torch) never JIT XAudio2 types.

        public const string ActiveHeartbeatKey = "HopelessWorlds.UnderwaterAudioFilter/1";

        internal static bool Patched { get { return !Net.Dedicated && NativeRuntime.Patched; } }

        internal static Assembly ResolveAudioAssembly(Assembly preferred)
        {
            if (preferred != null && preferred.GetType("VRage.Audio.MySourceVoice", false) != null)
                return preferred;
            try
            {
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    Assembly asm = loaded[i];
                    if (asm == null) continue;
                    try
                    {
                        if (asm.GetType("VRage.Audio.MySourceVoice", false) != null)
                            return asm;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        internal static bool ResolveLoadedAudioTypes(out Type xaudioType, out Type cueBankType, out Type poolType, out Type msvType)
        {
            return ResolveAudioTypesCore(null, out xaudioType, out cueBankType, out poolType, out msvType);
        }

        internal static bool ResolveAudioTypesCore(Assembly preferred, out Type xaudioType, out Type cueBankType, out Type poolType, out Type msvType)
        {
            xaudioType = cueBankType = poolType = msvType = null;
            Assembly audioAsm = ResolveAudioAssembly(preferred);
            if (audioAsm == null) return false;
            xaudioType = audioAsm.GetType("VRage.Audio.MyXAudio2", false);
            cueBankType = audioAsm.GetType("VRage.Audio.MyCueBank", false);
            poolType = audioAsm.GetType("VRage.Audio.MySourceVoicePool", false);
            msvType = audioAsm.GetType("VRage.Audio.MySourceVoice", false);
            return xaudioType != null && cueBankType != null && poolType != null && msvType != null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void TryInit(Harmony harmony)
        {
            if (Net.Dedicated || harmony == null) return;
            NativeRuntime.TryInit(harmony);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void RegisterOwnVoice(SourceVoice voice)
        {
            if (Net.Dedicated) return;
            NativeRuntime.RegisterOwnVoice(voice);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void UnregisterOwnVoice(SourceVoice voice)
        {
            if (Net.Dedicated) return;
            NativeRuntime.UnregisterOwnVoice(voice);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Report(int sourceId, bool submerged, double depthMeters, double dt, bool paused)
        {
            if (Net.Dedicated) return;
            NativeRuntime.Report(sourceId, submerged, depthMeters, dt, paused);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Stop()
        {
            if (Net.Dedicated) return;
            NativeRuntime.Stop();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Reset()
        {
            if (Net.Dedicated) return;
            NativeRuntime.Stop();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Dispose(string harmonyId)
        {
            if (Net.Dedicated) return;
            NativeRuntime.Dispose(harmonyId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string Status()
        {
            if (Net.Dedicated) return "underwater filter: off (dedicated server)";
            return NativeRuntime.Status();
        }

        // ------------------------------------------------------------------ XAudio2 runtime controller

        static class NativeRuntime
        {
            sealed class PoolEntry
            {
                public object Pool;
                public IDictionary AllVoices;
                public int SampleRate;
            }

            static readonly FilterParameters BypassFilter = new FilterParameters
            {
                Type = FilterType.LowPassFilter,
                Frequency = 1.0f,
                OneOverQ = 1.0f
            };

            static readonly ConcurrentDictionary<IntPtr, byte> _ownVoices = new ConcurrentDictionary<IntPtr, byte>();

            // Harmony / reflection state (resolved once)
            internal static bool Patched;
            static string _patchOwner;
            static bool _reflectionTried;
            static bool _reflectionOk;
            static FieldInfo _fCueBank;
            static FieldInfo _fVoiceSoundPools;
            static FieldInfo _fAllVoices;
            static PropertyInfo _pWaveFormat;
            static FieldInfo _fOwner;
            static FieldInfo _fVoice;

            // Pool snapshot cache (refreshed at 2 Hz or when pool count changes)
            static IMyAudio _cachedAudio;
            static object _cachedCueBank;
            static IDictionary _cachedPoolsDict;
            static int _cachedPoolCount = -1;
            static long _nextPoolRefreshTick;
            static PoolEntry[] _pools = new PoolEntry[0];
            static volatile HashSet<object> _gamePools;
            static volatile Dictionary<object, int> _gamePoolSampleRates;

            // Cross-plugin zero-alloc heartbeat: [0] monotonic Stopwatch seconds, [1] active muffle (0..1).
            static readonly double[] _heartbeat = new double[2];
            static bool _heartbeatPublished;

            static double MonoSeconds()
            {
                return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            }

            static void PublishHeartbeat(float muffle)
            {
                _heartbeat[0] = MonoSeconds();
                _heartbeat[1] = muffle > BypassThreshold ? muffle : 0.0;
                if (!_heartbeatPublished)
                {
                    try
                    {
                        AppDomain.CurrentDomain.SetData(ActiveHeartbeatKey, _heartbeat);
                        _heartbeatPublished = true;
                    }
                    catch { }
                }
            }

            internal static bool ResolveAudioTypes(IMyAudio audio, out Type xaudioType, out Type cueBankType, out Type poolType, out Type msvType)
            {
                Assembly preferred = audio != null ? audio.GetType().Assembly : null;
                bool ok = ResolveAudioTypesCore(preferred, out xaudioType, out cueBankType, out poolType, out msvType);
                if (!ok)
                {
                    try
                    {
                        Type t = AccessTools.TypeByName("VRage.Audio.MySourceVoice");
                        if (t != null) ok = ResolveAudioTypesCore(t.Assembly, out xaudioType, out cueBankType, out poolType, out msvType);
                    }
                    catch { }
                }
                // Only fall back to audio.GetType() if MyXAudio2 wasn't found (avoids selecting MyNullAudio during early Init).
                if (xaudioType == null && audio != null && audio.GetType().Name != "MyNullAudio")
                    xaudioType = audio.GetType();
                return xaudioType != null && cueBankType != null && poolType != null && msvType != null;
            }

            // Dual-source aggregation (sourceId 0 = Water, sourceId 1 = Hydro)
            static bool _src0Sub, _src1Sub;
            static double _src0Depth, _src1Depth;
            static int _src0Frame = int.MinValue, _src1Frame = int.MinValue;
            static int _lastStepFrame = int.MinValue;

            // Live acoustic state
            static float _muffle;
            static double _depth;
            static volatile bool _applied;
            static volatile float _currentVolumeScale = 1.0f;
            static float _lastAppliedScale = 1.0f;
            static volatile float _lastCutoffHz = AirCutoffHz;
            static int _lastFilteredCount;
            static bool _faultLogged;

            internal static void TryInit(Harmony harmony)
            {
                if (Patched || harmony == null) return;
                try
                {
                    EnsureReflection(MyAudio.Static);
                    Type xaudioType, cueBankType, poolType, msvType;
                    ResolveAudioTypes(MyAudio.Static, out xaudioType, out cueBankType, out poolType, out msvType);
                    if (msvType == null)
                    {
                        WLog.Line("underwater audio filter: VRage.Audio.MySourceVoice not found; low-pass stays active without volume hook");
                        return;
                    }
                    MethodInfo setVol = AccessTools.Method(msvType, "SetVolume", new[] { typeof(float) });
                    if (setVol == null)
                    {
                        WLog.Line("underwater audio filter: MySourceVoice.SetVolume(float) not found; low-pass stays active without volume hook");
                        return;
                    }
                    MethodInfo postfix = typeof(NativeRuntime).GetMethod("AfterSetVolume", BindingFlags.Public | BindingFlags.Static);
                    harmony.Patch(setVol, null, new HarmonyMethod(postfix));
                    Patched = true;
                    _patchOwner = harmony.Id;
                    WLog.Line("underwater audio filter: XAudio2 low-pass & volume hook installed (" + harmony.Id + ", asm=" + msvType.Assembly.GetName().Name + ")");
                }
                catch (Exception ex)
                {
                    WLog.Line("underwater audio filter: Harmony init failed -- " + ex.Message);
                }
            }

            internal static void RegisterOwnVoice(SourceVoice voice)
            {
                if (voice == null) return;
                try
                {
                    if (voice.IsDisposed) return;
                    IntPtr ptr = voice.NativePointer;
                    if (ptr != IntPtr.Zero) _ownVoices[ptr] = 0;
                }
                catch { }
            }

            internal static void UnregisterOwnVoice(SourceVoice voice)
            {
                if (voice == null) return;
                try
                {
                    IntPtr ptr = voice.NativePointer;
                    if (ptr != IntPtr.Zero)
                    {
                        byte ignored;
                        _ownVoices.TryRemove(ptr, out ignored);
                    }
                }
                catch { }
            }

            public static void AfterSetVolume(object __instance)
            {
                float scale = _currentVolumeScale;
                float cutoff = _lastCutoffHz;
                bool filterOn = _applied && cutoff < AirCutoffHz - 10f;
                if ((scale >= 0.999f && !filterOn) || __instance == null) return;
                HashSet<object> pools = _gamePools;
                if (pools == null || _fOwner == null || _fVoice == null) return;
                IMySourceVoice sv = __instance as IMySourceVoice;
                if (sv == null || !sv.IsValid) return;
                try
                {
                    object owner = _fOwner.GetValue(__instance);
                    if (owner == null || !pools.Contains(owner)) return;
                    SourceVoice native = _fVoice.GetValue(__instance) as SourceVoice;
                    if (native == null || native.IsDisposed) return;
                    IntPtr ptr = native.NativePointer;
                    if (ptr == IntPtr.Zero || _ownVoices.ContainsKey(ptr)) return;
                    if (filterOn)
                    {
                        int sr = 48000;
                        Dictionary<object, int> rates = _gamePoolSampleRates;
                        if (rates != null)
                        {
                            int found;
                            if (rates.TryGetValue(owner, out found) && found > 0) sr = found;
                        }
                        native.SetFilterParameters(new FilterParameters
                        {
                            Type = FilterType.LowPassFilter,
                            Frequency = ComputeXAudio2FilterFrequency(cutoff, sr),
                            OneOverQ = UnderwaterOneOverQ
                        });
                    }
                    if (scale < 0.999f)
                    {
                        float target = sv.Volume * sv.VolumeMultiplier * scale;
                        if (target < 0f || float.IsNaN(target)) target = 0f;
                        native.SetVolume(target);
                    }
                }
                catch { }
            }

            internal static void Report(int sourceId, bool submerged, double depthMeters, double dt, bool paused)
            {
                if (paused) return;
                double clampedDepth = (submerged && depthMeters > 0.0 && !double.IsNaN(depthMeters) && !double.IsInfinity(depthMeters)) ? depthMeters : 0.0;
                var session = MySession.Static;
                int frame = session != null ? session.GameplayFrameCounter : Environment.TickCount;

                if (sourceId == 0)
                {
                    _src0Sub = submerged;
                    _src0Depth = clampedDepth;
                    _src0Frame = frame;
                }
                else
                {
                    _src1Sub = submerged;
                    _src1Depth = clampedDepth;
                    _src1Frame = frame;
                }

                // Step once per game frame so Ocean (sourceId 0) and Hydro (sourceId 1) never fight or double-step dt.
                if (_lastStepFrame == frame) return;
                _lastStepFrame = frame;

                bool s0Fresh = IsFresh(_src0Frame, frame);
                bool s1Fresh = IsFresh(_src1Frame, frame);
                bool anySub = (s0Fresh && _src0Sub) || (s1Fresh && _src1Sub);
                double maxDepth = 0.0;
                if (s0Fresh && _src0Sub && _src0Depth > maxDepth) maxDepth = _src0Depth;
                if (s1Fresh && _src1Sub && _src1Depth > maxDepth) maxDepth = _src1Depth;

                _muffle = StepMuffle(_muffle, anySub, dt);
                if (anySub) _depth = maxDepth;
                else if (_muffle <= BypassThreshold) { _muffle = 0f; _depth = 0.0; }

                ApplyToGamePools(MyAudio.Static, _muffle, _depth);
            }

            static bool IsFresh(int srcFrame, int currentFrame)
            {
                if (srcFrame == int.MinValue) return false;
                int age = unchecked(currentFrame - srcFrame);
                return age >= 0 && age <= 2;
            }

            internal static void Stop()
            {
                _src0Sub = false;
                _src1Sub = false;
                _src0Depth = 0.0;
                _src1Depth = 0.0;
                _src0Frame = int.MinValue;
                _src1Frame = int.MinValue;
                _lastStepFrame = int.MinValue;
                _muffle = 0f;
                _depth = 0.0;

                if (_applied)
                {
                    RestoreAllVoices();
                }
                _currentVolumeScale = 1.0f;
                _lastAppliedScale = 1.0f;
                _lastCutoffHz = AirCutoffHz;
                _lastFilteredCount = 0;
                _applied = false;
                PublishHeartbeat(0f);
            }

            internal static void Dispose(string harmonyId)
            {
                Stop();
                if (!string.IsNullOrEmpty(harmonyId) && _patchOwner == harmonyId)
                {
                    Patched = false;
                    _patchOwner = null;
                }
            }

            static void ApplyToGamePools(IMyAudio audio, float muffle, double depth)
            {
                if (muffle <= BypassThreshold && !_applied) return;
                if (audio == null || !audio.CanPlay)
                {
                    if (_applied)
                    {
                        _currentVolumeScale = 1.0f;
                        _lastAppliedScale = 1.0f;
                        _lastCutoffHz = AirCutoffHz;
                        _lastFilteredCount = 0;
                        _applied = false;
                    }
                    return;
                }

                try
                {
                    RefreshPools(audio, !_applied);
                    PoolEntry[] pools = _pools;
                    if (pools == null || pools.Length == 0)
                    {
                        if (muffle <= BypassThreshold)
                        {
                            _currentVolumeScale = 1.0f;
                            _lastAppliedScale = 1.0f;
                            _lastCutoffHz = AirCutoffHz;
                            _lastFilteredCount = 0;
                            _applied = false;
                        }
                        return;
                    }

                    if (muffle <= BypassThreshold)
                    {
                        RestoreAllVoices();
                        return;
                    }

                    float cutoffHz = ComputeCutoffHz(muffle, depth);
                    float scale = ComputeVolumeScale(muffle, depth);
                    float prevScale = _lastAppliedScale;
                    bool firstApply = !_applied;
                    bool updateVol = firstApply || Math.Abs(scale - prevScale) >= VolumeUpdateThreshold;
                    float ratio = 1.0f;
                    if (updateVol)
                    {
                        _currentVolumeScale = scale;
                        _lastAppliedScale = scale;
                        ratio = prevScale > 0.01f ? (scale / prevScale) : scale;
                    }

                    int filtered = 0;
                    for (int p = 0; p < pools.Length; p++)
                    {
                        PoolEntry pe = pools[p];
                        if (pe == null || pe.AllVoices == null) continue;
                        float xFreq = ComputeXAudio2FilterFrequency(cutoffHz, pe.SampleRate);
                        FilterParameters fp = new FilterParameters
                        {
                            Type = FilterType.LowPassFilter,
                            Frequency = xFreq,
                            OneOverQ = UnderwaterOneOverQ
                        };
                        IDictionaryEnumerator e = pe.AllVoices.GetEnumerator();
                        while (e.MoveNext())
                        {
                            object key = e.Key;
                            IMySourceVoice sv = key as IMySourceVoice;
                            if (sv == null || !sv.IsValid) continue;
                            try
                            {
                                SourceVoice native = _fVoice.GetValue(key) as SourceVoice;
                                if (native == null || native.IsDisposed) continue;
                                IntPtr ptr = native.NativePointer;
                                if (ptr == IntPtr.Zero || _ownVoices.ContainsKey(ptr)) continue;

                                native.SetFilterParameters(fp);
                                filtered++;

                                if (updateVol && sv.IsPlaying)
                                {
                                    float cur;
                                    native.GetVolume(out cur);
                                    float orig = sv.Volume * sv.VolumeMultiplier;
                                    float target = cur * ratio;
                                    float cap = orig * scale;
                                    if (orig >= 0f && target > cap) target = cap;
                                    if (target < 0f || float.IsNaN(target)) target = 0f;
                                    native.SetVolume(target);
                                }
                            }
                            catch { }
                        }
                    }

                    _applied = true;
                    _lastFilteredCount = filtered;
                    _lastCutoffHz = cutoffHz;
                    PublishHeartbeat(muffle);
                }
                catch (Exception ex)
                {
                    if (!_faultLogged)
                    {
                        _faultLogged = true;
                        WLog.Line("underwater audio filter: apply threw -- " + ex.Message);
                    }
                }
            }

            static void RestoreAllVoices()
            {
                float prevScale = _lastAppliedScale;
                _currentVolumeScale = 1.0f;
                _lastAppliedScale = 1.0f;
                _lastCutoffHz = AirCutoffHz;
                _lastFilteredCount = 0;
                _applied = false;
                PublishHeartbeat(0f);

                PoolEntry[] pools = _pools;
                if (pools == null || _fVoice == null) return;
                for (int p = 0; p < pools.Length; p++)
                {
                    PoolEntry pe = pools[p];
                    if (pe == null || pe.AllVoices == null) continue;
                    try
                    {
                        IDictionaryEnumerator e = pe.AllVoices.GetEnumerator();
                        while (e.MoveNext())
                        {
                            object key = e.Key;
                            IMySourceVoice sv = key as IMySourceVoice;
                            if (sv == null || !sv.IsValid) continue;
                            try
                            {
                                SourceVoice native = _fVoice.GetValue(key) as SourceVoice;
                                if (native == null || native.IsDisposed) continue;
                                IntPtr ptr = native.NativePointer;
                                if (ptr == IntPtr.Zero || _ownVoices.ContainsKey(ptr)) continue;

                                native.SetFilterParameters(BypassFilter);
                                if (sv.IsPlaying && prevScale < 0.999f)
                                {
                                    float cur;
                                    native.GetVolume(out cur);
                                    float orig = sv.Volume * sv.VolumeMultiplier;
                                    float restored = prevScale > 0.01f ? (cur / prevScale) : orig;
                                    if (orig >= 0f && restored > orig) restored = orig;
                                    if (restored < 0f || float.IsNaN(restored)) restored = 0f;
                                    native.SetVolume(restored);
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }

            static void EnsureReflection(IMyAudio audio)
            {
                if (_reflectionTried && _reflectionOk) return;
                if (audio == null && _reflectionTried) return;
                _reflectionTried = true;
                try
                {
                    Type xaudioType, cueBankType, poolType, msvType;
                    if (!ResolveAudioTypes(audio, out xaudioType, out cueBankType, out poolType, out msvType)) return;

                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    _fCueBank = xaudioType.GetField("m_cueBank", flags);
                    _fVoiceSoundPools = cueBankType.GetField("m_voiceSoundPools", flags);
                    _fAllVoices = poolType.GetField("m_allVoices", flags);
                    _pWaveFormat = poolType.GetProperty("WaveFormat", flags);
                    _fOwner = msvType.GetField("m_owner", flags);
                    _fVoice = msvType.GetField("m_voice", flags);

                    _reflectionOk = _fCueBank != null && _fVoiceSoundPools != null && _fAllVoices != null && _fOwner != null && _fVoice != null;
                    if (!_reflectionOk && audio != null)
                        WLog.Line("underwater audio filter: VRage.Audio reflection fields incomplete");
                }
                catch (Exception ex)
                {
                    _reflectionOk = false;
                    WLog.Line("underwater audio filter: reflection init failed -- " + ex.Message);
                }
            }

            static void RefreshPools(IMyAudio audio, bool force)
            {
                EnsureReflection(audio);
                if (!_reflectionOk) return;

                long now = Stopwatch.GetTimestamp();
                bool audioChanged = !ReferenceEquals(_cachedAudio, audio);
                bool timerDue = now >= _nextPoolRefreshTick;

                // Fast path: check cached dictionary count (zero reflection, zero allocation) between 2 Hz ticks.
                if (!force && !audioChanged && !timerDue && _cachedPoolsDict != null)
                {
                    if (_cachedPoolsDict.Count == _cachedPoolCount) return;
                }

                _nextPoolRefreshTick = now + Stopwatch.Frequency / 2;
                _cachedAudio = audio;

                object cueBank = _fCueBank.GetValue(audio);
                if (cueBank == null)
                {
                    _cachedCueBank = null;
                    _cachedPoolsDict = null;
                    _cachedPoolCount = -1;
                    _pools = new PoolEntry[0];
                    _gamePools = null;
                    _gamePoolSampleRates = null;
                    return;
                }

                IDictionary poolsDict = _fVoiceSoundPools.GetValue(cueBank) as IDictionary;
                if (poolsDict == null)
                {
                    _cachedCueBank = cueBank;
                    _cachedPoolsDict = null;
                    _cachedPoolCount = -1;
                    _pools = new PoolEntry[0];
                    _gamePools = null;
                    _gamePoolSampleRates = null;
                    return;
                }

                int count = poolsDict.Count;
                if (!force && !audioChanged && ReferenceEquals(cueBank, _cachedCueBank) && ReferenceEquals(poolsDict, _cachedPoolsDict) && count == _cachedPoolCount)
                    return;

                try
                {
                    var list = new List<PoolEntry>(count);
                    var set = new HashSet<object>();
                    var rates = new Dictionary<object, int>(count);
                    foreach (object poolObj in poolsDict.Values)
                    {
                        if (poolObj == null) continue;
                        IDictionary allVoices = _fAllVoices.GetValue(poolObj) as IDictionary;
                        if (allVoices == null) continue;
                        int sr = 48000;
                        if (_pWaveFormat != null)
                        {
                            WaveFormat wf = _pWaveFormat.GetValue(poolObj, null) as WaveFormat;
                            if (wf != null && wf.SampleRate > 0) sr = wf.SampleRate;
                        }
                        list.Add(new PoolEntry { Pool = poolObj, AllVoices = allVoices, SampleRate = sr });
                        set.Add(poolObj);
                        rates[poolObj] = sr;
                    }
                    _cachedCueBank = cueBank;
                    _cachedPoolsDict = poolsDict;
                    _cachedPoolCount = count;
                    _pools = list.ToArray();
                    _gamePools = set;
                    _gamePoolSampleRates = rates;
                }
                catch
                {
                    // Concurrent dictionary add during snapshot; retry on next tick.
                    _cachedPoolCount = -1;
                }
            }

            internal static string Status()
            {
                if (_applied && _muffle > BypassThreshold)
                {
                    return "underwater filter: active (muffle " + _muffle.ToString("0.00", CultureInfo.InvariantCulture)
                         + ", " + Math.Round(_lastCutoffHz).ToString("0", CultureInfo.InvariantCulture) + " Hz, gain "
                         + _currentVolumeScale.ToString("0.00", CultureInfo.InvariantCulture) + "x, "
                         + _lastFilteredCount + " voices)";
                }
                return "underwater filter: standby (0 voices filtered" + (Patched ? "" : ", volume hook off") + ")";
            }
        }
    }
}
