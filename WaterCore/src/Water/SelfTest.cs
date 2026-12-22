// THE WATER PROVES ITSELF ON SCREEN.
//
// 0.3.0's checks said "compiled, assigned, scene bound" and the owner saw no water at all: every check
// was about plumbing, none about pixels. This one reads pixels. A few seconds after a world is ready it
// puts a 1.5 m test square 3 m in front of the camera, and takes screenshots through the game's own
// screenshot path (MyRenderProxy.TakeScreenshot):
//   0  without the square                         -- the baseline
//   1  the square in the shader's magenta view    -- does our shader reach the screen at all?
//   2  the square as water (scene composite on)   -- is the water visible against what is behind it?
//   3  only if 2 was not: as water, composite off  -- the translucent fallback
// It reads the centre of each screenshot back (System.Drawing) and decides:
//   no magenta                 -> our shader never reaches the screen: it is switched off for the run
//                                 and every lake is rebuilt with the stock glass shaders
//   magenta, 2 looks like 0    -> the composite is invisible: drawn translucent instead
//   magenta, 3 also like 0     -> nothing we draw is visible: glass, as above
// If the camera moves or turns during the test the result proves nothing, so the test is abandoned and
// tried again later. The screenshots stay in <log folder>\SelfTest\ so they can be looked at.
using System;
using System.Diagnostics;
using System.IO;
using Sandbox.ModAPI;
using VRageMath;
using VRageRender;

namespace HopelessWater
{
    internal static class SelfTest
    {
        enum Step { Idle, Baseline, Magenta, Water, Translucent }
        static Step _step = Step.Idle;
        static readonly Stopwatch _clock = new Stopwatch();
        static string _dir, _shot;
        static int _drawsAt, _attempts;
        static uint _plate = uint.MaxValue;
        static WaterSurface _surface;
        static MatrixD _cam;
        static Vector3 _m0, _m1, _m2, _m3;
        internal static string Last = "not run";
        internal static long RetryAtMs = -1;
        static readonly Stopwatch _since = Stopwatch.StartNew();

        internal static bool Running { get { return _step != Step.Idle; } }

        internal static string Start()
        {
            if (_step != Step.Idle) return "water self-test already running";
            if (!RenderBridge.Ready) return "water self-test not run: " + RenderBridge.Status();
            if (!ShaderBridge.Patched || ShaderBridge.Failed != null) return "water self-test not run: " + ShaderBridge.Status();
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            if (cam == null) return "water self-test not run: no camera";
            _cam = cam.WorldMatrix;
            _attempts++;
            _dir = Path.Combine(Log.Folder, "SelfTest", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(_dir);
            Shoot(Step.Baseline, "0-baseline.png");
            Log.Line("self-test: started (attempt " + _attempts + "), screenshots in " + _dir);
            return "water self-test: a small square appears in front of you for a few seconds -- hold still";
        }

        static void Shoot(Step step, string file)
        {
            _step = step;
            _shot = Path.Combine(_dir, file);
            MyRenderProxy.TakeScreenshot(new Vector2(0.5f, 0.5f), _shot, false, true, false);
            _clock.Restart();
        }

        static bool Moved()
        {
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            if (cam == null) return true;
            var m = cam.WorldMatrix;
            return Vector3D.Distance(m.Translation, _cam.Translation) > 0.15 || Vector3D.Dot(m.Forward, _cam.Forward) < 0.9986; // 3 degrees
        }

        static bool ShotReady()
        {
            try
            {
                if (!File.Exists(_shot)) return false;
                using (var fs = new FileStream(_shot, FileMode.Open, FileAccess.Read, FileShare.None)) { return fs.Length > 0; }
            }
            catch { return false; }       // still being written
        }

        internal static void Tick()
        {
            if (_step == Step.Idle)
            {
                if (RetryAtMs >= 0 && _since.ElapsedMilliseconds >= RetryAtMs) { RetryAtMs = -1; var r = Start(); if (!Running) Log.Line("self-test: retry not started -- " + r); }
                return;
            }
            try
            {
                if (Moved()) { Abandon("the camera moved"); return; }
                if (_clock.ElapsedMilliseconds > 10000) { Abandon("timed out in step " + _step + (File.Exists(_shot) ? "" : " (no screenshot written)")); return; }
                switch (_step)
                {
                    case Step.Baseline:
                        if (!ShotReady()) return;
                        _m0 = Centre(_shot);
                        ShowPlate();
                        _surface.DebugView = 1; _drawsAt = _surface.Draws; _step = Step.Magenta; _clock.Restart(); _shot = null;
                        return;
                    case Step.Magenta:
                    case Step.Water:
                    case Step.Translucent:
                        if (_shot == null)
                        {
                            if (_surface.Draws < _drawsAt + 12) return;           // let it be drawn a few frames
                            Shoot(_step, _step == Step.Magenta ? "1-magenta.png" : _step == Step.Water ? "2-water.png" : "3-translucent.png");
                            return;
                        }
                        if (!ShotReady()) return;
                        Next();
                        return;
                }
            }
            catch (Exception ex) { Abandon("threw: " + ex); }
        }

        static void Next()
        {
            if (_step == Step.Magenta)
            {
                _m1 = Centre(_shot);
                bool magenta = IsMagenta(_m1);
                Log.Line("self-test: magenta view -- centre " + Fmt(_m1) + " (baseline " + Fmt(_m0) + ") -> " + (magenta ? "our shader reaches the screen" : "NOT SEEN"));
                if (!magenta) { Finish(false, "the water shader does not reach the screen (no magenta where the test square is)"); return; }
                _surface.DebugView = 0; _drawsAt = _surface.Draws; _step = Step.Water; _clock.Restart(); _shot = null;
                return;
            }
            if (_step == Step.Water)
            {
                _m2 = Centre(_shot);
                float d = Diff(_m2, _m0);
                Log.Line("self-test: water (scene composite " + (ShaderBridge.SceneEnabled ? "on" : "off") + ") -- centre " + Fmt(_m2) + ", differs from the baseline by " + d.ToString("0.000"));
                if (d > Visible) { Finish(true, "water visible (composite " + (ShaderBridge.SceneEnabled ? "on" : "off") + ", difference " + d.ToString("0.000") + ")"); return; }
                ShaderBridge.SceneEnabled = false;
                _drawsAt = _surface.Draws; _step = Step.Translucent; _clock.Restart(); _shot = null;
                return;
            }
            if (_step == Step.Translucent)
            {
                _m3 = Centre(_shot);
                float d = Diff(_m3, _m0);
                Log.Line("self-test: water, composite off -- centre " + Fmt(_m3) + ", differs from the baseline by " + d.ToString("0.000"));
                if (d > Visible) { Finish(true, "the scene composite was invisible, so the water is drawn translucent (difference " + d.ToString("0.000") + ")"); return; }
                Finish(false, "neither the composite nor the translucent water is visible");
            }
        }

        static void Finish(bool ok, string what)
        {
            HidePlate();
            _step = Step.Idle;
            Last = (ok ? "PASS: " : "FAIL: ") + what + " -- screenshots in " + _dir;
            Log.Line("self-test: " + Last);
            if (!ok)
            {
                ShaderBridge.Fail("self-test: " + what);
                Plugin.RebuildAll("self-test fell back to glass");
            }
        }

        static void Abandon(string why)
        {
            HidePlate();
            _step = Step.Idle;
            Last = "abandoned: " + why;
            Log.Line("self-test: abandoned -- " + why + (_attempts < 3 ? "; trying again in 30 s" : "; giving up for this session (" + Brand.Command + " selftest runs it again)"));
            if (_attempts < 3) RetryAtMs = _since.ElapsedMilliseconds + 30000;
        }

        static void ShowPlate()
        {
            var fwd = _cam.Forward; var right = _cam.Right;
            Vector3D at = _cam.Translation + fwd * 3.0;
            // The square faces the camera: its "up" is towards the viewer, so the water looks straight down on it.
            _surface = WaterSurfaces.Register("selftest", at, -fwd, right, SheetLakes.LakeAmplitude, 9.81, 0.0);
            var mesh = Probe.Plate(1.5f, 6, (Vector3)right, (Vector3)(-fwd));
            _plate = RenderBridge.Show(Brand.ModelPrefix + "selftest/" + Guid.NewGuid().ToString("N").Substring(0, 8), mesh, _surface.Material, at);
        }

        static void HidePlate()
        {
            if (_plate != uint.MaxValue) RenderBridge.Hide(_plate);
            _plate = uint.MaxValue;
            if (_surface != null) _surface.DebugView = 0;
            WaterSurfaces.Forget("selftest");
        }

        /// <summary>Mean colour (0..1) of the central 8 % x 8 % of a screenshot.</summary>
        internal static Vector3 Centre(string path)
        {
            using (var bmp = new System.Drawing.Bitmap(path))
            {
                int w = bmp.Width, h = bmp.Height, hw = Math.Max(2, w * 4 / 100), hh = Math.Max(2, h * 4 / 100);
                double r = 0, g = 0, b = 0; int n = 0;
                for (int y = h / 2 - hh; y < h / 2 + hh; y += 2)
                    for (int x = w / 2 - hw; x < w / 2 + hw; x += 2)
                    {
                        var c = bmp.GetPixel(x, y);
                        r += c.R; g += c.G; b += c.B; n++;
                    }
                return new Vector3((float)(r / n / 255), (float)(g / n / 255), (float)(b / n / 255));
            }
        }

        /// <summary>The centre is the shader's magenta: red and blue well above green (tone mapping and
        /// fog may dim it, so the test is on proportions, not on (1, 0, 1)).</summary>
        internal static bool IsMagenta(Vector3 m) { return m.X > 0.2f && m.Z > 0.2f && m.X > m.Y * 1.6f && m.Z > m.Y * 1.6f; }

        /// <summary>Mean channel difference (0..1) above which the test square is taken as seen.</summary>
        internal const float Visible = 0.04f;

        internal static float Diff(Vector3 a, Vector3 b) { return (Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z)) / 3f; }

        static string Fmt(Vector3 v) { return "(" + v.X.ToString("0.00") + ", " + v.Y.ToString("0.00") + ", " + v.Z.ToString("0.00") + ")"; }
    }
}
