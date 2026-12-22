// Upload the finished Fourier slopes and bind them for the billboard pixel shader.
// t3 is the lit-scene copy. These use t5, t6 and t8, which the billboard draw does not claim.
// The long-wave height never goes through here: the mesh and the swimmer read it on the CPU.
//
// RenderStandard runs on a deferred context when the transparent pass is parallel. UpdateSubresource
// on that context access-violates once the copy is a 256² RGBA32F field (visual55, thread 16).
// The copy is queued onto MyRender11.EnqueueUpdate, which runs on the immediate context at the
// start of the next frame. The deferred pass only binds the shader resources, and only after
// that copy has landed.
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using SharpDX;

namespace HopelessWater
{
    internal static class FftPass
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        static MethodInfo _borrow, _update, _pixel, _setSrv, _enqueue, _setBorrowed;
        static PropertyInfo _rcProp, _deferredProp;
        static FieldInfo _frameNum;
        static object _pool, _format;
        static object _slope1, _slope2, _paramsTex;
        static int _uploaded = -1;
        static int _stageSerial = -1;
        static int _queued;
        static int _gpuReady;
        static int _loggedUpload;
        static readonly float[] StageParams = new float[16];
        static float[] _stage1, _stage2, _zero;
        static readonly Action Flush = FlushUpload;
        internal static bool Ready;
        internal static int Failures;

        internal static void TryInit(Harmony harmony)
        {
            try
            {
                var renderer = AccessTools.TypeByName("VRageRender.MyBillboardRenderer");
                var managers = AccessTools.TypeByName("VRage.Render11.Common.MyManagers");
                var rc = AccessTools.TypeByName("VRage.Render11.RenderContext.MyRenderContext");
                var stage = AccessTools.TypeByName("VRage.Render11.RenderContext.MyCommonStage");
                var render11 = AccessTools.TypeByName("VRageRender.MyRender11");
                if (renderer == null || managers == null || rc == null || stage == null || render11 == null) return;
                var render = renderer.GetMethods(All).FirstOrDefault(m => m.Name == "RenderStandard" && m.GetParameters().Length == 2);
                var poolField = managers.GetField("RwTexturesPool", All);
                _borrow = poolField == null ? null : poolField.FieldType.GetMethods(All).FirstOrDefault(m => m.Name == "BorrowRtv" && m.GetParameters().Length == 6);
                _update = rc.GetMethods(All).FirstOrDefault(m => m.Name == "UpdateSubresource" && m.GetParameters().Length == 3);
                _pixel = rc.GetMethod("get_PixelShader", All);
                _setSrv = stage.GetMethods(All).FirstOrDefault(m => m.Name == "SetSrv" && m.GetParameters().Length == 2);
                _deferredProp = rc.GetProperty("IsDeferred", All);
                _rcProp = render11.GetProperty("RC", All);
                _enqueue = render11.GetMethod("EnqueueUpdate", All);
                var borrowed = AccessTools.TypeByName("VRage.Render11.Resources.Textures.MyBorrowedTexture");
                _setBorrowed = borrowed == null ? null : borrowed.GetMethod("SetBorrowed", All);
                _frameNum = poolField == null ? null : poolField.FieldType.GetField("m_currentFrameNum", All);
                if (render == null || poolField == null || _borrow == null || _update == null || _pixel == null || _setSrv == null || _enqueue == null || _rcProp == null || _setBorrowed == null || _frameNum == null)
                    throw new MissingMemberException("fft texture members");
                _pool = poolField;
                var fmt = _borrow.GetParameters()[3].ParameterType;
                _format = Enum.Parse(fmt, "R32G32B32A32_Float");
                harmony.Patch(render, new HarmonyMethod(typeof(FftPass).GetMethod("Before", All)),
                    new HarmonyMethod(typeof(FftPass).GetMethod("After", All)));
                Ready = true;
                Log.Line("fft: billboard slope bind ready");
            }
            catch (Exception ex)
            {
                Ready = false;
                Log.Line("fft: slope bind disabled -- " + ex.Message);
            }
        }

        static void Before(object __0)
        {
            if (!Ready || !HopelessWorlds.Pixels.Active || !MovingSurface.Active) return;   // 0.10.0: the shared Pixels (BillboardShader in his tree)
            object ps = null;
            try
            {
                Own();
                if (_slope1 == null || !Usable(_slope1)) return;
                var view = FftDrive.Current();
                StageParams[0] = view.E1x; StageParams[1] = view.E1y; StageParams[2] = view.E1z; StageParams[3] = view.Active;
                StageParams[4] = view.E2x; StageParams[5] = view.E2y; StageParams[6] = view.E2z; StageParams[7] = FftOcean.L1;
                StageParams[8] = view.Qx; StageParams[9] = view.Qy; StageParams[10] = FftOcean.L2; StageParams[11] = FftOcean.N1;
                int need = FftOcean.N1 * FftOcean.N1 * 4;
                if (view.Slope1 != null && view.Slope2 != null && view.Slope1.Length == need && view.Slope2.Length == need && view.Serial != _uploaded)
                {
                    _stage1 = view.Slope1;
                    _stage2 = view.Slope2;
                    _stageSerial = view.Serial;
                }
                bool deferred = _deferredProp != null && (bool)_deferredProp.GetValue(__0, null);
                if (!deferred)
                    FlushOn(__0);
                else if (Interlocked.CompareExchange(ref _queued, 1, 0) == 0)
                    _enqueue.Invoke(null, new object[] { Flush });
                if (!deferred || _gpuReady != 0)
                {
                    ps = _pixel.Invoke(__0, null);
                    _setSrv.Invoke(ps, new object[] { 5, _slope1 });
                    _setSrv.Invoke(ps, new object[] { 6, _paramsTex });
                    _setSrv.Invoke(ps, new object[] { 8, _slope2 });
                }
            }
            catch (Exception ex)
            {
                Failures++;
                Ready = false;
                Log.Line("fft: slope upload disabled -- " + ex.Message);
                if (ps != null) Clear(ps);
            }
        }

        static void FlushUpload()
        {
            try
            {
                object rc = _rcProp.GetValue(null, null);
                if (rc != null) FlushOn(rc);
            }
            catch (Exception ex)
            {
                Failures++;
                Ready = false;
                Log.Line("fft: slope upload disabled -- " + ex.Message);
            }
            finally
            {
                _queued = 0;
            }
        }

        static void FlushOn(object rc)
        {
            Own();
            if (_paramsTex == null || !Usable(_paramsTex) || !Usable(_slope1)) return;
            Upload(rc, _paramsTex, StageParams, 4, 1);
            if (_stage1 != null && _stageSerial != _uploaded)
            {
                Upload(rc, _slope1, _stage1, FftOcean.N1, FftOcean.N1);
                Upload(rc, _slope2, _stage2, FftOcean.N1, FftOcean.N1);
                _uploaded = _stageSerial;
            }
            else if (_uploaded < 0)
            {
                if (_zero == null) _zero = new float[FftOcean.N1 * FftOcean.N1 * 4];
                Upload(rc, _slope1, _zero, FftOcean.N1, FftOcean.N1);
                Upload(rc, _slope2, _zero, FftOcean.N1, FftOcean.N1);
                _uploaded = 0;
            }
            _gpuReady = 1;
            if (Interlocked.Exchange(ref _loggedUpload, 1) == 0)
                Log.Line("fft: slopes uploaded on the render thread");
        }

        static void After(object __0)
        {
            if (!Ready || _gpuReady == 0) return;
            try
            {
                var ps = _pixel.Invoke(__0, null);
                Clear(ps);
            }
            catch (Exception ex)
            {
                Failures++;
                Ready = false;
                Log.Line("fft: slope unbind failed -- " + ex.Message);
            }
        }

        static void Clear(object ps)
        {
            _setSrv.Invoke(ps, new object[] { 5, null });
            _setSrv.Invoke(ps, new object[] { 6, null });
            _setSrv.Invoke(ps, new object[] { 8, null });
        }

        // The borrowed-texture pool drops anything not claimed for 16 frames, then the next
        // UpdateSubresource writes a freed native texture and the process dies. Claim every
        // frame so LastUsedInFrameNum stays current. A recreated texture must be filled again.
        static void Own()
        {
            var pool = ((FieldInfo)_pool).GetValue(null);
            object s1 = Claim(pool, _slope1, "RevaleWater.FftSlope1", FftOcean.N1, FftOcean.N1);
            object s2 = Claim(pool, _slope2, "RevaleWater.FftSlope2", FftOcean.N1, FftOcean.N1);
            object p = Claim(pool, _paramsTex, "RevaleWater.FftParams", 4, 1);
            if (!object.ReferenceEquals(s1, _slope1) || !object.ReferenceEquals(s2, _slope2) || !object.ReferenceEquals(p, _paramsTex))
                _uploaded = -1;
            _slope1 = s1;
            _slope2 = s2;
            _paramsTex = p;
        }

        static object Claim(object pool, object current, string name, int width, int height)
        {
            if (Usable(current))
            {
                int frame = _frameNum == null ? 0 : (int)_frameNum.GetValue(pool);
                _setBorrowed.Invoke(current, new object[] { name, frame });
                return current;
            }
            return _borrow.Invoke(pool, new object[] { name, width, height, _format, 1, 0 });
        }

        static bool Usable(object texture)
        {
            if (texture == null) return false;
            try
            {
                var innerProp = texture.GetType().GetProperty("RtvTexture", All);
                object inner = innerProp == null ? null : innerProp.GetValue(texture, null);
                if (inner == null) return false;
                var nativeProp = inner.GetType().GetProperty("Resource", All);
                object native = nativeProp == null ? null : nativeProp.GetValue(inner, null);
                if (native == null) return false;
                var dead = native.GetType().GetProperty("IsDisposed", All);
                return dead == null || !(bool)dead.GetValue(native, null);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void Upload(object rc, object texture, float[] data, int width, int height)
        {
            int count = width * height * 4;
            if (data == null || data.Length < count || texture == null) return;
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var box = new DataBox(pin.AddrOfPinnedObject(), width * 16, count * 4);
                _update.Invoke(rc, new object[] { box, texture, 0 });
            }
            finally { pin.Free(); }
        }
    }
}
