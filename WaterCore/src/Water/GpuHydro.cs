// HYDRO'S WATER ON THE GPU, WITH ITS OWN PROGRAM (2026-11-10, task #109). Overlord: "We may need to make a separate one to make Hydro
// look right" -- the shared water code was made for still water; on a river its detail stood still while the water ran (stretched).
//
// THE PATH: Hydro's level-of-detail mesh (NearLod, built on the game thread as before) is no longer handed to the game as billboards,
// one current a triangle. Each triangle's three corners go into a buffer (GpuHVert) with the current AT EACH CORNER, and GpuWater
// draws them with Hydro's own program (GpuShader.MakeHydro: mode 5, HW_FLOWMAP): the current is interpolated across the triangle, so
// it is smooth from pixel to pixel (no 0.9.0 checker), and the detail waves are carried down it by a two-layer flow map (Vlachos
// 2010). The colour, fog, light, ice, moon and shadow are the shared code's, the same as Water's sea (no seam at a mouth).
// The billboard path stays: it is used whenever this one is not ready (the program not compiled, Off, or no GPU water).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using VRageMath;

namespace HopelessWater
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuHVert
    {
        internal Vector4 Pos;    // from the planet's centre (m); w: the corner's slope x (Look.Slope)
        internal Vector4 Flow;   // the current at the corner (world m/s); w: the slope y
        internal Vector4 Bd0, Bd1, Bd2;   // the billboard data the shared code reads (Emitter.Tri's encoding), the same on a triangle's 3 corners
    }

    internal static class GpuHydro
    {
        internal const int MaxVerts = 3 * 16000;      // over NearLod's triangle budget
        internal static bool Off;                      // test switch / fallback (the billboards)
        internal static volatile bool Ready;           // GpuWater: Hydro's program compiled and its buffer made
        internal static long Frames, Tris, Overflow;
        static GpuHVert[] _fill = new GpuHVert[MaxVerts], _done = new GpuHVert[MaxVerts];
        static int _fillN, _doneN; static Vector3D _fillCentre, _doneCentre; static int _doneTick;
        static readonly object _lock = new object();

        /// <summary>Hydro's game thread: draw this frame's triangles here (not as billboards)?</summary>
        // and only while the GPU water is drawing frames (it draws Hydro in its pass; with no body of Water's near, no pass: the billboards)
        // 2026-11-10: Water's pass draws Hydro's mesh; it also runs for Hydro alone (GpuWater.Build: HydroOnly) -- so Hydro sends its mesh
        // whenever the pass can run, and falls back to the billboards only if the pass then draws nothing for 1.5 s (tried again every 5 s)
        static int _unseenSince;
        internal static bool Active
        {
            get
            {
                if (!Ready || Off || GpuWater.Off || GpuWater.Fault != null || !GpuWater.Hooked) return false;
                if (GpuWater.Live) { _unseenSince = 0; return true; }
                int now = Environment.TickCount;
                if (_unseenSince == 0) _unseenSince = now;
                if (unchecked(now - _unseenSince) < 1500) return true;
                if (unchecked(now - _unseenSince) > 6500) { _unseenSince = now; return true; }
                return false;
            }
        }

        /// <summary>A mesh sent in the last half second (and its planet's centre)?</summary>
        internal static bool Fresh(out Vector3D centre) { lock (_lock) { centre = _doneCentre; return Ready && !Off && _doneN > 0 && unchecked(Environment.TickCount - _doneTick) < 500; } }
        /// <summary>probe: why Hydro's own program is not used now</summary>
        internal static string Why { get { return !Ready ? "not compiled (yet)" : Off ? "switched off" : GpuWater.Off || GpuWater.Fault != null ? "the GPU water is off (" + (GpuWater.Fault ?? "off") + ")" : !GpuWater.Hooked ? "the GPU water pass is not hooked" : !GpuWater.Live ? "the GPU water pass drew nothing for 1.5 s (billboards until the next try)" : "it is used"; } }

        internal static void Begin(Vector3D planetCentre) { _fillN = 0; _fillCentre = planetCentre; }

        internal static void Add(Vector3D pa, Vector3D pb, Vector3D pc, Vector2 sa, Vector2 sb, Vector2 sc, Vector3 fa, Vector3 fb, Vector3 fc, Vector4 bd0, Vector4 bd1, Vector4 bd2)
        {
            if (_fillN + 3 > MaxVerts) { Overflow++; return; }
            Put(pa, sa, fa, bd0, bd1, bd2); Put(pb, sb, fb, bd0, bd1, bd2); Put(pc, sc, fc, bd0, bd1, bd2);
            Tris++;
        }

        static void Put(Vector3D p, Vector2 s, Vector3 f, Vector4 bd0, Vector4 bd1, Vector4 bd2)
        {
            var q = p - _fillCentre;
            _fill[_fillN++] = new GpuHVert { Pos = new Vector4((float)q.X, (float)q.Y, (float)q.Z, s.X), Flow = new Vector4(f, s.Y), Bd0 = bd0, Bd1 = bd1, Bd2 = bd2 };
        }

        /// <summary>Hydro's game thread, after the frame's triangles: hand them to the render thread.</summary>
        internal static void End()
        {
            lock (_lock) { var t = _done; _done = _fill; _fill = t; _doneN = _fillN; _doneCentre = _fillCentre; _doneTick = Environment.TickCount; }
            _fillN = 0; Frames++;
        }

        /// <summary>The Lab: the latest frame's vertices as they are (no age limit).</summary>
        internal static int Last(out GpuHVert[] verts, out Vector3D centre) { lock (_lock) { verts = _done; centre = _doneCentre; return _doneN; } }

        /// <summary>The render thread: the latest frame's vertices (copied), its planet's centre; none if older than half a second.</summary>
        internal static int Take(GpuHVert[] into, out Vector3D centre)
        {
            lock (_lock)
            {
                centre = _doneCentre;
                if (_doneN == 0 || Environment.TickCount - _doneTick > 500) return 0;
                int n = Math.Min(_doneN, into.Length); Array.Copy(_done, into, n); return n;
            }
        }
    }
}
