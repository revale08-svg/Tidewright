// WHERE THE SURFACE IS DRAWN: a grid laid evenly over the SCREEN and projected down onto the water
// (the projected grid, Johanson 2004, "Real-time water rendering -- introducing the projected grid
// concept"). Every triangle then covers about the same part of the screen however near or far the
// water is: fine at your feet, broad at the horizon, and none wasted where no water can be seen.
// Rows are then packed toward the near water, so a horizon view does not spend the
// mesh on grazing edges. Columns stay even across the screen. Game-free.
//
// The water's still surface is a sphere about the planet's centre. Each grid point is a ray from the
// eye through the screen; where it meets the sphere (in front of the eye, nearer than MaxRange) is a
// grid vertex. From above, rays that pass over the horizon miss; from below, only rays rising to the
// surface meet it. The rows are fitted to the band of the screen where the water can be: one scan of
// three columns finds it, the rest of the rows go there.
using System;
using VRageMath;

namespace HopelessWater
{
    internal sealed class ProjectedGrid
    {
        public int Cols, Rows;
        public Vector3D[] P;            // on the still sphere (world)
        public bool[] Hit;
        public double[] Range;          // eye to the point, m
        public double[] CellSize;       // actual projected mesh span, including grazing-angle stretch
        public double CellAngle;        // radians of screen per cell (so a cell is Range * CellAngle metres)
        public double YLo, YHi;         // the image band used (tangent units)
        public double[] RowY;           // screen row, packed toward the near water
        public int Valid;

        public ProjectedGrid(int cols, int rows)
        {
            Cols = cols; Rows = rows;
            P = new Vector3D[(cols + 1) * (rows + 1)]; Hit = new bool[P.Length]; Range = new double[P.Length]; CellSize = new double[P.Length];
            RowY = new double[rows + 1];
        }

        /// <summary>Ray from 'eye' along unit 'd' against the sphere |p - c| = r: the distance to the
        /// surface, or -1. From outside the sphere the near crossing, from inside the far one.</summary>
        internal static double Cross(Vector3D eye, Vector3D d, Vector3D c, double r)
        {
            Vector3D o = eye - c;
            double b = Vector3D.Dot(o, d), q = o.LengthSquared() - r * r;
            double disc = b * b - q;
            if (disc < 0) return -1;
            double s = Math.Sqrt(disc);
            double t = q > 0 ? -b - s : -b + s;
            return t > 0 ? t : -1;
        }

        /// <summary>Revale's HorizonAxes (0.6.3, ported from his build): h = forward x radial up, v = h x forward
        /// (turned to point up the planet), and the half-spans along them that cover the camera's own rectangle.
        /// Unchanged (the camera's axes) where the eye is at the centre or looks straight along the radial.</summary>
        internal static void HorizonAxes(Vector3D eye, Vector3D fwd, Vector3D right, Vector3D up, Vector3D centre, double tanX, double tanY,
                                         out Vector3D axisH, out Vector3D axisV, out double spanH, out double spanV)
        {
            axisH = right; axisV = up; spanH = tanX; spanV = tanY;
            Vector3D radial = eye - centre;
            double r2 = radial.LengthSquared();
            if (r2 < 1) return;
            radial /= Math.Sqrt(r2);
            Vector3D h = Vector3D.Cross(fwd, radial);
            double h2 = h.LengthSquared();
            if (h2 < 1e-8) return;
            h /= Math.Sqrt(h2);
            Vector3D v = Vector3D.Cross(h, fwd);
            double v2 = v.LengthSquared();
            if (v2 < 1e-8) return;
            v /= Math.Sqrt(v2);
            if (Vector3D.Dot(v, radial) < 0) { v = -v; h = -h; }
            double sh = Math.Abs(Vector3D.Dot(right, h)) * tanX + Math.Abs(Vector3D.Dot(up, h)) * tanY;
            double sv = Math.Abs(Vector3D.Dot(right, v)) * tanX + Math.Abs(Vector3D.Dot(up, v)) * tanY;
            if (sh < 1e-4 || sv < 1e-4) return;
            axisH = h; axisV = v; spanH = sh; spanV = sv;
        }

        /// <summary>Lay the grid. fwd/right/up: the camera's unit axes; tanX/tanY: half the view's width and
        /// height in tangent units (with a margin); maxRange: how far water is drawn.</summary>
        public void Build(Vector3D eye, Vector3D fwd, Vector3D right, Vector3D up, double tanX, double tanY, Vector3D centre, double radius, double maxRange)
        {
            // 0.6.3 (Revale): the rows follow gravity, not the camera, so a rolled view no longer stair-steps the
            // horizon. The grid's axes are the horizon line and the radial up projected across the view, wide
            // enough (spans) to cover the whole rolled screen.
            HorizonAxes(eye, fwd, right, up, centre, tanX, tanY, out right, out up, out tanX, out tanY);
            // The band of the image where rays meet the water, scanned on three columns.
            const int Scan = 128;
            double lo = double.MaxValue, hi = double.MinValue;
            for (int col = -1; col <= 1; col++)
            {
                bool previous = false;
                double previousY = -tanY;
                for (int k = 0; k <= Scan; k++)
                {
                    double y = -tanY + 2 * tanY * k / Scan;
                    var d = Vector3D.Normalize(fwd + right * (col * tanX) + up * y);
                    double t = Cross(eye, d, centre, radius);
                    bool hit = t > 0 && t <= maxRange;
                    if (hit) { lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
                    if (k > 0 && hit != previous)
                    {
                        // Refine the sphere/range crossing rather than snapping the grid band
                        // to one of 128 scan rows as the camera moves.
                        double boundary = Boundary(eye, fwd, right, up, col * tanX, previousY, y, previous,
                                                   centre, radius, maxRange);
                        lo = Math.Min(lo, boundary); hi = Math.Max(hi, boundary);
                    }
                    previous = hit; previousY = y;
                }
            }
            Valid = 0;
            if (lo > hi) { YLo = YHi = 0; return; }
            // One scan step of margin each way, inside the view.
            double step = 2 * tanY / Scan;
            YLo = Math.Max(-tanY, lo - step); YHi = Math.Min(tanY, hi + step);
            CellAngle = Math.Max(2 * tanX / Cols, (YHi - YLo) / Rows);
            PackRows(eye, fwd, up, centre, radius, maxRange);
            for (int j = 0; j <= Rows; j++)
            {
                double y = RowY[j];
                for (int i = 0; i <= Cols; i++)
                {
                    double x = -tanX + 2 * tanX * i / Cols;
                    var d = Vector3D.Normalize(fwd + right * x + up * y);
                    double t = Cross(eye, d, centre, radius);
                    int v = i + (Cols + 1) * j;
                    if (t > 0 && t <= maxRange) { P[v] = eye + d * t; Hit[v] = true; Range[v] = t; Valid++; }
                    else Hit[v] = false;
                }
            }
            // The first missed vertex beside the visible surface becomes a vertex on
            // the true ray/sphere boundary. Its triangles fill the last partial grid
            // cell instead of leaving a one-cell staircase against the sky.
            for (int i = 0; i <= Cols; i++)
            {
                bool previous = Hit[i];
                for (int j = 1; j <= Rows; j++)
                {
                    int v = i + (Cols + 1) * j, prior = v - (Cols + 1);
                    bool current = Hit[v];
                    if (current != previous)
                    {
                        double x = -tanX + 2 * tanX * i / Cols;
                        double y0 = RowY[j - 1];
                        double y1 = RowY[j];
                        double boundary = Boundary(eye, fwd, right, up, x, y0, y1, previous,
                                                   centre, radius, maxRange);
                        var dir = Vector3D.Normalize(fwd + right * x + up * boundary);
                        double range = Cross(eye, dir, centre, radius);
                        int edge = previous ? v : prior;
                        P[edge] = eye + dir * range;
                        Range[edge] = range;
                        Hit[edge] = true;
                        Valid++;
                    }
                    previous = current;
                }
            }
            // A side ray pinned to the tangent can disagree with its own near root
            // by a few hundredths of a millimetre. Two re-projections settle it;
            // a third starts to walk along the tangent again.
            for (int v = 0; v < P.Length; v++)
            {
                if (!Hit[v]) continue;
                var d0 = Vector3D.Normalize(P[v] - eye);
                Vector3D o = eye - centre;
                double b0 = Vector3D.Dot(o, d0), q = o.LengthSquared() - radius * radius;
                double disc0 = b0 * b0 - q;
                if (disc0 < 0) continue;
                double nr0 = -b0 - Math.Sqrt(disc0);
                if (nr0 <= 0 || Math.Abs(nr0 - Range[v]) <= 1e-5) continue;
                var p = P[v];
                double nr = Range[v];
                for (int n = 0; n < 2; n++)
                {
                    var d = Vector3D.Normalize(p - eye);
                    double b = Vector3D.Dot(o, d);
                    double disc = b * b - q;
                    if (disc < 0) break;
                    nr = -b - Math.Sqrt(disc);
                    if (nr <= 0 || nr > maxRange) break;
                    p = eye + d * nr;
                }
                P[v] = p;
                Range[v] = nr;
            }
            // A projected cell grows rapidly along a grazing ray. Distance times
            // angular size alone misses that stretch and lets unresolved mesh waves
            // jump as the camera skims the water.
            for (int j = 0; j <= Rows; j++)
                for (int i = 0; i <= Cols; i++)
                {
                    int v = i + (Cols + 1) * j;
                    if (!Hit[v]) { CellSize[v] = 0; continue; }
                    double baseCell = Range[v] * CellAngle;
                    double cell2 = baseCell * baseCell;
                    if (i > 0 && Hit[v - 1]) cell2 = Math.Max(cell2, (P[v] - P[v - 1]).LengthSquared());
                    if (i < Cols && Hit[v + 1]) cell2 = Math.Max(cell2, (P[v] - P[v + 1]).LengthSquared());
                    if (j > 0 && Hit[v - (Cols + 1)]) cell2 = Math.Max(cell2, (P[v] - P[v - (Cols + 1)]).LengthSquared());
                    if (j < Rows && Hit[v + (Cols + 1)]) cell2 = Math.Max(cell2, (P[v] - P[v + (Cols + 1)]).LengthSquared());
                    CellSize[v] = Math.Sqrt(cell2);
                }
        }

        // A screen-uniform row spends most of its triangles on the horizon, where a grazing
        // edge is tens of metres and a wave becomes a streak. Pack rows toward the near
        // water when the view reaches the horizon, the same job as a clipmap's inner ring.
        // Columns stay even on the screen. A downward look, where near and far are close,
        // stays uniform so the whole lake in frame keeps its vertices.
        void PackRows(Vector3D eye, Vector3D fwd, Vector3D up, Vector3D centre, double radius, double maxRange)
        {
            double tLo = BandDistance(eye, fwd, up, YLo, centre, radius, maxRange);
            double tHi = BandDistance(eye, fwd, up, YHi, centre, radius, maxRange);
            bool loNear = tLo <= tHi;
            double yNear = loNear ? YLo : YHi;
            double yFar = loNear ? YHi : YLo;
            double near = Math.Min(tLo, tHi);
            double far = Math.Max(tLo, tHi);
            double ratio = far / Math.Max(near, 1.0);
            RowY[0] = yNear;
            if (Rows > 0) RowY[Rows] = yFar;
            if (Rows < 2 || ratio < 3.0)
            {
                for (int j = 0; j <= Rows; j++)
                {
                    double u = Rows == 0 ? 0 : j / (double)Rows;
                    RowY[j] = yNear + (yFar - yNear) * u;
                }
                return;
            }
            double reach = near < 1e11 ? near : 1;
            double lo = 0, hi = 1;
            for (int n = 0; n < 20; n++)
            {
                double t = (lo + hi) * 0.5;
                double yk = yNear + (yFar - yNear) * t;
                double tk = BandDistance(eye, fwd, up, yk, centre, radius, maxRange);
                if (tk < 1e11) { lo = t; if (tk > reach) reach = tk; }
                else hi = t;
            }
            double dist = Math.Max(near < 1e11 ? near : 1.0, 1.0);
            double y = yNear;
            for (int j = 1; j < Rows; j++)
            {
                int left = Rows - j;
                // Inner rows stay a few metres, so a crest has more than one edge.
                // Outer rows may grow, but not into a single leap to the horizon.
                // The live sheet is 78 rows, so the inner steps can be a few metres.
                // The smaller test grids stay on the 14 m step they can still afford.
                double innerCap = Rows >= 60 ? 2.0 : 14.0;
                double cap = j < Rows * 0.7 ? innerCap : Math.Max(innerCap, 36.0);
                double want = Math.Min(cap, Math.Max(1.5, dist * 0.08));
                double pace = Math.Max(0.0, reach - dist) / left;
                if (pace > cap) want = cap;
                // A missed band edge is not a distance. Stay inside the reached
                // water so a side column is not pinned to the tangent.
                double shelf = reach * 0.80;
                if (dist + want > shelf) want = Math.Max(0.4, shelf - dist);
                double yNext = Advance(eye, fwd, up, centre, radius, maxRange, y, yFar, dist + want);
                double span = yFar - y;
                if (Math.Abs(span) > 1e-8)
                {
                    double u = (yNext - y) / span;
                    if (u < 0.001) u = 0.001;
                    if (u > 0.92) u = 0.92;
                    yNext = y + span * u;
                }
                RowY[j] = yNext;
                y = RowY[j];
                double next = BandDistance(eye, fwd, up, y, centre, radius, maxRange);
                if (next < 1e11) dist = next;
            }
        }

        double Advance(Vector3D eye, Vector3D fwd, Vector3D up, Vector3D centre, double radius, double maxRange,
                       double y0, double yFar, double target)
        {
            double tLo = 0, tHi = 1;
            for (int n = 0; n < 16; n++)
            {
                double t = (tLo + tHi) * 0.5;
                double y = y0 + (yFar - y0) * t;
                double tm = BandDistance(eye, fwd, up, y, centre, radius, maxRange);
                if (tm < target) tLo = t;
                else tHi = t;
            }
            double u = (tLo + tHi) * 0.5;
            return y0 + (yFar - y0) * u;
        }

        static double BandDistance(Vector3D eye, Vector3D fwd, Vector3D up, double y, Vector3D centre, double radius, double maxRange)
        {
            var d = Vector3D.Normalize(fwd + up * y);
            double t = Cross(eye, d, centre, radius);
            return t > 0 && t <= maxRange ? t : 1e12;
        }

        static double Boundary(Vector3D eye, Vector3D fwd, Vector3D right, Vector3D up,
                               double x, double y0, double y1, bool firstHit,
                               Vector3D centre, double radius, double maxRange)
        {
            double a = y0, b = y1;
            for (int n = 0; n < 24; n++)
            {
                double m = (a + b) * 0.5;
                var d = Vector3D.Normalize(fwd + right * x + up * m);
                double t = Cross(eye, d, centre, radius);
                if ((t > 0 && t <= maxRange) == firstHit) a = m; else b = m;
            }
            return firstHit ? a : b; // keep the returned ray just inside the water
        }
    }
}
