// 2026-10-23 THE GPU WATER'S OWN COST, measured on the GPU (Direct3D 11 timestamp queries). The first time the GPU water ran in
// the game (18:32:52, an RTX 2060 at 1600 x 900) every frame took 97-118 ms where the same world took ~20 ms without it, and the
// CPU side was 0.17 ms a frame (ANAL Probe): the cost is on the GPU, and nothing measured where. So every part of the draw is
// bracketed by a timestamp, and the log says where the milliseconds go every 10 s.
//
//   - Marks are End(timestamp) on whatever context the water is drawn on (a deferred context records them into its command list).
//   - The frequency comes from a TIMESTAMP_DISJOINT query opened and closed on the immediate context at the start of each frame,
//     in a callback queued with MyRender11.EnqueueUpdate (it runs on the render thread, on the immediate context, before the
//     frame's work), so it brackets the whole frame -- the command list included.
//   - Results are read there too, a few frames late, never waiting (DoNotFlush): GetData is the immediate context's only.
//   - THE SAFETY: if the water's own GPU time stays over Budget for Patience seconds, the GPU water switches itself off (the billboard
//     water comes back) and says so, with the breakdown. /water gpu on turns it back on.
using System;
using System.Reflection;
using System.Threading;
using SharpDX.Direct3D11;
using HarmonyLib;
using DxDevice = SharpDX.Direct3D11.Device;

namespace HopelessWater
{
    internal static class GpuTimer
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal const int Marks = 10;                                  // 0 start, 1 after the copies, 2 the near-shore water (2026-11-08), 3 the diffuse particles' step (2026-11-10), 4 the sea, 5 spray, 6 lake patches, 7 rivers, 8 the diffuse particles' draw, 9 end
        internal static readonly string[] Parts = { "copies", "near-shore water", "diffuse step", "sea (gravity grid)", "spray", "lake patches", "rivers", "diffuse draw", "unbind" };
        const int Ring = 8;
        internal static double Budget = 12.0;                            // ms of GPU a frame, CHOSEN (a 60 fps frame is 16.7)
        internal static double Patience = 4.0;                           // s over it before the water stands down, CHOSEN

        static Query[] _dis; static Query[,] _ts; static int[] _mask; static int[] _age;
        static volatile int _cur = -1;                                   // the slot this frame's marks go into (-1: none yet)
        static int _open = -1, _next;
        static int _queued;
        static MethodInfo _enqueue; static PropertyInfo _rcProp, _rcCtx;
        static readonly Action Tick = OnFrame;
        internal static bool Ready; static bool _tried;
        static readonly double[] _sum = new double[Marks - 1]; static double _sumTotal; static int _n;
        static readonly double[] _win = new double[Marks - 1]; static double _winTotal; static int _winN;
        static long _lastLog = Environment.TickCount; static double _overSince = -1;
        internal static double LastTotal, LastFrameMs;
        static long _lastFrameTick = Environment.TickCount; static double _frameSum; static int _frameN;
        internal static string Fault;
        static double _cpuSum, _cpuFftSum, _cpuLeanSum; static int _cpuN;
        /// <summary>2026-10-23: the render thread's own time in the water's pass (recording it, not the GPU running it), each frame.</summary>
        internal static void Cpu(double ms) { _cpuSum += ms; _cpuN++; }
        internal static void CpuFft(double ms) { _cpuFftSum += ms; }
        internal static void CpuLean(double ms) { _cpuLeanSum += ms; }

        internal static void DropDeviceGpu()
        {
            Ready = _tried = false;
            _cur = _open = -1;
            _queued = _next = 0;
            _overSince = -1;
            GpuWater.DropAll(_dis);
            if (_ts != null)
                for (int s = 0; s < Ring; s++)
                    for (int m = 0; m < Marks; m++) GpuWater.Drop(ref _ts[s, m]);
        }

        internal static void Init(DxDevice dev)
        {
            if (_tried) return; _tried = true;
            try
            {
                var render11 = AccessTools.TypeByName("VRageRender.MyRender11");
                var rcT = AccessTools.TypeByName("VRage.Render11.RenderContext.MyRenderContext");
                _enqueue = render11 == null ? null : render11.GetMethod("EnqueueUpdate", All);
                _rcProp = render11 == null ? null : render11.GetProperty("RC", All);
                _rcCtx = rcT == null ? null : rcT.GetProperty("DeviceContext", All);
                if (_enqueue == null || _rcProp == null || _rcCtx == null) { Fault = "MyRender11.EnqueueUpdate / RC / DeviceContext not found"; Log.Line("gpu water timer: off -- " + Fault); return; }
                _dis = new Query[Ring]; _ts = new Query[Ring, Marks]; _mask = new int[Ring]; _age = new int[Ring];
                for (int s = 0; s < Ring; s++)
                {
                    _dis[s] = new Query(dev, new QueryDescription { Type = QueryType.TimestampDisjoint });
                    for (int k = 0; k < Marks; k++) _ts[s, k] = new Query(dev, new QueryDescription { Type = QueryType.Timestamp });
                    _age[s] = -1;
                }
                Ready = true;
                Log.Line("gpu water timer: on -- the water's GPU time, by part, every 10 s; it stands down past " + Budget + " ms a frame for " + Patience + " s");
            }
            catch (Exception ex) { Ready = false; Fault = ex.Message; Log.Line("gpu water timer: off -- " + ex.Message); }
        }

        /// <summary>At the start of the water's pass (render thread, any context): queue the frame callback once.</summary>
        internal static void FrameStart()
        {
            if (!Ready) return;
            if (Interlocked.CompareExchange(ref _queued, 1, 0) == 0)
            {
                try { _enqueue.Invoke(null, new object[] { Tick }); }
                catch (Exception ex) { Ready = false; Fault = ex.Message; Log.Line("gpu water timer: off -- " + ex.Message); }
            }
        }

        internal static void Mark(DeviceContext ctx, int k)
        {
            int s = _cur;
            if (!Ready || s < 0 || ctx == null) return;
            try { ctx.End(_ts[s, k]); _mask[s] |= 1 << k; }
            catch (Exception ex) { Ready = false; Fault = ex.Message; Log.Line("gpu water timer: off -- " + ex.Message); }
        }

        // the immediate context, at the start of a frame
        static void OnFrame()
        {
            _queued = 0;
            if (!Ready) return;
            try
            {
                long now = Environment.TickCount;
                double frame = now - _lastFrameTick; _lastFrameTick = now;
                if (frame > 0 && frame < 2000) { _frameSum += frame; _frameN++; }
                var imm = _rcCtx.GetValue(_rcProp.GetValue(null, null), null) as DeviceContext;
                if (imm == null) return;
                if (_open >= 0) { imm.End(_dis[_open]); _age[_open] = 0; }
                try { GpuDiffuseDrive.Readback(imm); } catch (Exception ex) { if (GpuDiffuseDrive.Fault == null) { GpuDiffuseDrive.Fault = "readback: " + ex.Message; Log.Line("gpu water: the diffuse particles' readback threw (once) -- " + ex); } }
                try { GpuWake.Readback(imm); } catch (Exception ex) { if (GpuWake.Fault == null) { GpuWake.Fault = "readback: " + ex.Message; Log.Line("gpu water: the wake readback threw (once) -- " + ex); } }
                // read every closed slot that is ready (never waiting); give up on one after Ring - 2 frames
                for (int s = 0; s < Ring; s++)
                {
                    if (_age[s] < 0) continue;
                    _age[s]++;
                    QueryDataTimestampDisjoint dj;
                    if (!imm.GetData(_dis[s], AsynchronousFlags.DoNotFlush, out dj)) { if (_age[s] > Ring - 2) _age[s] = -1; continue; }
                    _age[s] = -1;
                    if (dj.Disjoint || dj.Frequency <= 0 || (_mask[s] & 1) == 0 || (_mask[s] & (1 << (Marks - 1))) == 0) continue;
                    var t = new long[Marks]; bool ok = true;
                    for (int k = 0; k < Marks; k++)
                    {
                        if ((_mask[s] & (1 << k)) == 0) { t[k] = -1; continue; }
                        long v; if (!imm.GetData(_ts[s, k], AsynchronousFlags.DoNotFlush, out v)) { ok = false; break; }
                        t[k] = v;
                    }
                    if (!ok) continue;
                    // each part: from the last mark before it to its own (a part not drawn this frame takes 0)
                    long prev = t[0]; double total = 0;
                    for (int k = 1; k < Marks; k++)
                    {
                        if (t[k] < 0) continue;
                        double ms = (t[k] - prev) * 1000.0 / dj.Frequency; prev = t[k];
                        if (ms < 0 || ms > 5000) { ok = false; break; }
                        _win[k - 1] += ms; total += ms;
                    }
                    if (!ok) continue;
                    _winTotal += total; _winN++; LastTotal = total;
                }
                // open this frame's slot
                int slot = _next; _next = (_next + 1) % Ring;
                _mask[slot] = 0; _age[slot] = -1;
                imm.Begin(_dis[slot]); _open = slot; _cur = slot;
                Report(now);
            }
            catch (Exception ex) { Ready = false; Fault = ex.Message; Log.Line("gpu water timer: off -- " + ex.Message); }
        }

        static void Report(long now)
        {
            double sinceLog = (now - _lastLog) / 1000.0;
            if (_winN > 0)
            {
                double avg = _winTotal / _winN;
                // the safety: over the budget for long enough, the GPU water stands down
                if (avg > Budget && sinceLog >= 1) { if (_overSince < 0) _overSince = now; }
                else if (avg <= Budget) _overSince = -1;
            }
            if (sinceLog < 10 && !(_overSince >= 0 && (now - _overSince) / 1000.0 >= Patience && _winN > 0)) return;
            if (_winN > 0)
            {
                var parts = new System.Text.StringBuilder();
                for (int k = 0; k < Marks - 1; k++) parts.Append((k > 0 ? ", " : "") + Parts[k] + " " + (_win[k] / _winN).ToString("0.00"));
                double avg = _winTotal / _winN, fms = _frameN > 0 ? _frameSum / _frameN : 0;
                LastFrameMs = fms;
                string cpu = _cpuN > 0
                    ? "; the render thread " + (_cpuSum / _cpuN).ToString("0.00") + " ms a frame in the water's pass (fft "
                        + (_cpuFftSum / _cpuN).ToString("0.00") + ", lean " + (_cpuLeanSum / _cpuN).ToString("0.00")
                        + ", rest " + (Math.Max(0, _cpuSum - _cpuFftSum - _cpuLeanSum) / _cpuN).ToString("0.00") + ")"
                    : "";
                Log.Line("gpu water GPU time: " + avg.ToString("0.00") + " ms a frame (" + parts + ") over " + _winN + " frames; whole frames " + fms.ToString("0.0") + " ms" + cpu
                    + "; the Fourier worker " + FftSeaDrive.LastMs.ToString("0.0") + " ms a field @" + FftSeaDrive.TargetMs + "ms, uploads " + GpuWater.FftUploads + " fields / " + GpuWater.LeanUploads + " LoD; " + GpuWater.Note);
                _cpuSum = 0; _cpuFftSum = 0; _cpuLeanSum = 0; _cpuN = 0;
                if (_overSince >= 0 && (now - _overSince) / 1000.0 >= Patience)
                {
                    // 2026-11-11 (the Overlord: "nothing should be rendered on the game thread if it doesnt absolutely need to be there"): the
                    // GPU water no longer stands down (its fallback, the billboards, meshes the lakes on the GAME THREAD: game log 10:30, 3-4 ms a
                    // frame). Over the budget, the optional GPU work is shed instead, the dearest first, and the log says what each takes away.
                    _overSince = -1;
                    if (!GpuStream.Off && GpuStream.Ready) { GpuStream.Off = true; Log.Line("gpu water: over budget (" + avg.ToString("0.0") + " ms a frame for " + Patience + " s) -- the 5 cm stream window OFF: the streams near you are drawn by the 1D streams' 2 m surface instead (no flow round rocks); the rest of the GPU water stays on (/water gpu on to try again)"); }
                    else if (GpuDiffuse.On) { GpuDiffuse.On = false; Log.Line("gpu water: over budget (" + avg.ToString("0.0") + " ms a frame for " + Patience + " s) -- the GPU particles OFF: no spray, foam or bubbles; the water stays on the GPU (/water gpu on to try again)"); }
                    else Log.Line("gpu water: over budget (" + avg.ToString("0.0") + " ms a frame for " + Patience + " s) with nothing optional left to shed -- kept ON (its fallback would mesh the lakes on the game thread)");
                }
                for (int k = 0; k < Marks - 1; k++) { _last[k] = _win[k] / _winN; _sum[k] += _win[k]; _win[k] = 0; }
                _sumTotal += _winTotal; _n += _winN; _winTotal = 0; _winN = 0; _frameSum = 0; _frameN = 0;
            }
            _lastLog = now;
        }

        static readonly double[] _last = new double[Marks - 1];
        /// <summary>A part's mean GPU ms over the last logged window ("-": not measured).</summary>
        internal static string PartMs(string part) { int k = Array.IndexOf(Parts, part); return k < 0 || !Ready ? "-" : _last[k].ToString("0.000"); }

        internal static string Describe()
        {
            if (!Ready) return "timer off" + (Fault != null ? " (" + Fault + ")" : "");
            return _n > 0 ? "GPU " + (_sumTotal / _n).ToString("0.00") + " ms a frame on average over " + _n + " frames (last " + LastTotal.ToString("0.00") + ")" : "GPU time not measured yet";
        }
    }
}
