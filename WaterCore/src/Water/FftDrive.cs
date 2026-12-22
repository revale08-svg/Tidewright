// The Fourier field runs on its own thread. The game thread only reads the last finished snapshot,
// so a 12 ms build does not sit inside the frame the simulator is waiting on. One frame of latency
// is the same trade the GPU readback path accepts.
using System;
using System.Threading;
using VRageMath;

namespace HopelessWater
{
    internal static class FftDrive
    {
        struct Job
        {
            internal bool On;
            internal object Lake;
            internal float U10, Gravity, WindX, WindY, Depth;
            internal int Seed;
        }

        internal struct View
        {
            internal float E1x, E1y, E1z, E2x, E2y, E2z, Qx, Qy, Active;
            internal int Serial;
            internal float[] Slope1, Slope2, Sx, Sy, SxS, SyS;
        }

        static readonly object Gate = new object();
        static Job _job;
        static FftSnapshot[] _buf = new FftSnapshot[2];
        static int _pub;
        static int _serial;
        static Thread _thread;
        static volatile bool _run;
        static double _best = double.MaxValue;
        static int _logged;
        static float _e1x, _e1y, _e1z, _e2x, _e2y, _e2z, _qx, _qy;

        internal static void Start()
        {
            if (_thread != null) return;
            _run = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "HopelessWater.FFT";
            _thread.Start();
            Log.Line("fft: worker started");
        }

        internal static void BeginFrame() { _best = double.MaxValue; }

        internal static void Consider(WaterLake lake, Vector3D eye)
        {
            if (lake == null || lake.Sheet == null || lake.Waves == null) return;
            double d = Vector3D.DistanceSquared(eye, lake.Centre);
            if (d > _best) return;
            _best = d;
            var g = lake.Sheet.Grid;
            var plane = lake.Plane(eye);
            float wind = (float)lake.WindAngle;
            lock (Gate)
            {
                _job.On = true;
                _job.Lake = lake;
                _job.U10 = (float)lake.Waves.U10;
                _job.Gravity = (float)lake.Gravity;
                _job.WindX = (float)Math.Cos(wind);
                _job.WindY = (float)Math.Sin(wind);
                _job.Depth = Math.Max(4f, lake.Sheet.MaxDepth);
                _job.Seed = lake.Waves.RandomSeed == 0 ? 1 : lake.Waves.RandomSeed;
                _e1x = (float)g.E1.X; _e1y = (float)g.E1.Y; _e1z = (float)g.E1.Z;
                _e2x = (float)g.E2.X; _e2y = (float)g.E2.Y; _e2z = (float)g.E2.Z;
                _qx = (float)plane.X; _qy = (float)plane.Y;
            }
        }

        internal static bool TrySample(WaterLake lake, double x, double y, double cell, out double h, out double gx, out double gy)
        {
            h = 0; gx = 0; gy = 0;
            int pub = _pub;
            var snap = _buf[pub];
            if (snap == null || !object.ReferenceEquals(snap.Owner, lake)) return false;
            FftOcean.Sample(snap, x, y, cell, out h, out gx, out gy);
            if (Interlocked.Exchange(ref _logged, 1) == 0)
                Log.Line("fft: field " + snap.Serial + " in " + snap.Milliseconds.ToString("0.0") + " ms, long-wave rms " + snap.Rms0.ToString("0.00") + " m");
            return true;
        }

        internal static View Current()
        {
            var view = new View();
            int pub = _pub;
            var snap = _buf[pub];
            lock (Gate)
            {
                view.E1x = _e1x; view.E1y = _e1y; view.E1z = _e1z;
                view.E2x = _e2x; view.E2y = _e2y; view.E2z = _e2z;
                view.Qx = _qx; view.Qy = _qy;
                view.Active = snap != null && _job.On ? 1f : 0f;
            }
            if (snap != null)
            {
                view.Serial = snap.Serial;
                view.Slope1 = snap.Slope1;
                view.Slope2 = snap.Slope2;
                view.Sx = snap.Sx;
                view.Sy = snap.Sy;
                view.SxS = snap.SxS;
                view.SyS = snap.SyS;
            }
            return view;
        }

        static void Loop()
        {
            while (_run)
            {
                Job job;
                lock (Gate) job = _job;
                if (!job.On || job.Lake == null) { Thread.Sleep(40); continue; }
                int serial = _serial + 1;
                int slot = 1 - _pub;
                FftSnapshot snap = null;
                try
                {
                    // Write the spare slot. The published one stays readable for the whole build.
                    snap = FftOcean.Build(job.Lake, serial, job.U10, job.Gravity, job.WindX, job.WindY, job.Depth, job.Seed, WaterBody.Time, _buf[slot]);
                }
                catch (Exception ex)
                {
                    Log.Line("fft: build failed -- " + ex.Message);
                    Thread.Sleep(200);
                    continue;
                }
                lock (Gate)
                {
                    if (!object.ReferenceEquals(_job.Lake, job.Lake)) continue;
                    _buf[slot] = snap;
                    _pub = slot;
                    _serial = serial;
                }
                int spare = 33 - (int)snap.Milliseconds;
                if (spare > 0) Thread.Sleep(spare);
            }
        }
    }
}
