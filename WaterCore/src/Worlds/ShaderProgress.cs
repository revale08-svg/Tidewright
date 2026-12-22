// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Namespace HopelessWorlds.
// THE WATER SHADERS' PROGRESS SCREEN (0.14.0): Revale's ShaderProgress (Hopeless Water visual34, 2026-10-20), ported. His log:
// the main menu loaded, then 63 custom billboard variants compiled on the render thread behind the menu video.
// The screen now opens as soon as the menu phase starts, covers that video, and the count follows the
// background compile. The compiler and the variant list live inside the game, so this cannot run before launch.
// Only the plugin that owns the compiler patch (Pixels.Mine) shows it. If the screen cannot open, the compile starts anyway.
using System;
using System.Runtime.InteropServices;
using System.Text;
using Sandbox.Game;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace HopelessWorlds
{
    internal static class ShaderProgress
    {
        static MyGuiScreenProgress _screen;
        static MyGuiControlProgressBar _bar;
        static bool _attempted, _awake;
        internal static string Note = "not started";

        // user32: a window whose UI thread does not answer for about five seconds is replaced by a white
        // stand-in and titled Not Responding. One billboard compile holds the render thread longer than that,
        // and the game thread waits on that frame, so Windows ghosts the window in the middle of this screen.
        [DllImport("user32.dll")]
        static extern void DisableProcessWindowsGhosting();

        /// <summary>Game thread, once, before the paced compiles. Windows then leaves the window up.</summary>
        internal static void KeepAwake()
        {
            if (_awake) return;
            _awake = true;
            try
            {
                DisableProcessWindowsGhosting();
                WLog.Line("water pixels: Windows will keep the game window while the shaders compile");
            }
            catch (Exception ex) { WLog.Line("water pixels: could not stop the frozen-window stand-in -- " + ex.Message); }
        }

        /// <summary>Game thread, every update while no world is loaded.</summary>
        internal static void Tick()
        {
            if (_attempted) return;
            if (!Pixels.Mine || Pixels.Fault != null) return;
            _attempted = true;
            try
            {
                _screen = new MyGuiScreenProgress(new StringBuilder("Shaders Compiling"), isTopMostScreen: true, enableBackgroundFade: true);
                // The progress screen's panel is 0.37375 by 23/75. Its inner line is 71.8% of that width.
                // A 0.46 bar is wider than the panel, so it hung out of the box. This one sits in the
                // gap under that line, short of the bottom edge.
                _bar = new MyGuiControlProgressBar(new Vector2(0f, 0.128f), new Vector2(0.37375f * 0.718f, 0.016f), new Color(64, 190, 213));
                _bar.Value = 0;
                _screen.Controls.Add(_bar);
                _screen.Tick += Update;
                MyGuiSandbox.AddScreen(_screen);
                Note = "progress screen open";
                WLog.Line("water pixels: shader screen opened over the menu; the variants compile off the render thread");
            }
            catch (Exception ex) { _screen = null; _bar = null; Note = "no progress screen (" + ex.Message + ")"; WLog.Line("water pixels: menu progress screen unavailable -- " + ex.Message); }
            Pixels.StartStartupCompilation();
        }

        static void Update()
        {
            if (_screen == null) return;
            int total = Math.Max(Pixels.StartupTotal, Pixels.PreTotal);
            int done = Math.Max(Pixels.Recompiled, Pixels.PreDone);
            if (Pixels.StartupFinished || Pixels.Fault != null)
            {
                _screen.Tick -= Update;
                _screen.CloseScreen();
                _screen = null; _bar = null;
                Note = "done (" + done + " of " + total + ")";
                return;
            }
            if (total < 1)
            {
                _screen.Text = new StringBuilder("Shaders Compiling");
                return;
            }
            done = Math.Min(total, Math.Max(0, done));
            _bar.Value = (float)done / total;
            _screen.Text = new StringBuilder("Shaders Compiling  " + done + " / " + total);
        }
    }
}
