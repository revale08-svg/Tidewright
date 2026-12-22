// 2026-11-07 THE CAVES INSIDE AN ICEBERG. Owner: "look into our caverns research to make the cavern shape inside the icebergs more
// believable ... we own the whole object" -- so the caves are carved into the berg's own voxels after its body is made (a second pass,
// exact: a voxel's distance is recovered from its content where it is partial, and is at least half a metre where it is full).
//
// WHAT FORMS THE CAVES, AND THE SHAPES THAT FOLLOW (processes, not shapes -- the Caverns rule, vault "speleogenesis" note):
//   SEA CAVES   the waves cut into the berg at the waterline: a wide, low passage with a rounded roof whose floor is the sea, getting
//               lower inward, ending in a domed chamber where the cut met weaker ice. They follow a weak plane (the old crevasse
//               directions) with a little sinuosity.
//   ENGLACIAL CONDUITS  passages the berg carried from its glacier: a melt stream cut a meandering canyon down into the ice and the
//               roof closed over it (Gulley, Benn, Muller & Luckman 2009, "A cut-and-closure origin for englacial conduits", J. Glaciol.
//               55(189) 66-80): a KEYHOLE section -- a rounded roof tube over a narrow incised slot (Palmer's vadose canyon) -- that
//               meanders, steps down where the stream re-routed, and is choked in places by blocks fallen from the roof (Gulley's
//               "autochthonous breccias"). Where the glacier fed it, a MOULIN (a shaft) drops from the surface into it. Under the
//               water a passage is a rounded tube (closed by creep and by being water-filled -- Palmer's phreatic tube).
//   STRUCTURE   conduits follow the ice's weak planes (structural control of englacial conduits: Matanuska Glacier, J. Glaciol.): here
//               the berg's own layering (the dirty band plane) and its crevasse directions, as in Paris, Collon et al. 2021's cost.
//   WALLS       scallops: asymmetric cups, the steep side down-current, their size inverse to the flow speed; in ice caves cut by air
//               (Wikipedia "Scalloping (cave feature)"). Real ones are centimetres to decimetres; drawn 1.4 m across, 0.3 m deep so the
//               1 m voxels carry them (GAME CHOICE, exaggerated).
//   ICICLES     on the roofs near the mouths, where meltwater drips and refreezes.
//   SIZE        real conduits are 0.5-4 m in radius (Paris et al. 2021); owner (Caverns): "We will have to exagerate size in some places
//               for small ships to fly through" -- sea caves are drawn to fit a small ship, conduits at the large end of real (GAME CHOICE).
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWorlds
{
    public enum IceCaveKind : byte { Sea = 0, Conduit = 1, Moulin = 2, Chamber = 3, Tube = 4 }

    /// <summary>One piece of passage: a segment A->B with its section (sizes in metres, berg frame: z up, waterline at z 0).</summary>
    public struct IcePassage
    {
        public Vector3D A, B; public IceCaveKind Kind;
        public double Width, Height;      // sea cave: width and roof height over its floor; conduit: slot width and slot depth
        public double Radius;             // conduit roof tube, moulin and tube radius, chamber radius
        public double Floor;              // sea cave: floor height (under the water)
    }

    /// <summary>A view point for the renderer: berg frame, metres, and the heading to look along.</summary>
    public struct IceCaveView { public Vector3D At; public double YawDeg, PitchDeg; public string Name; }

    public sealed class IceCaves
    {
        public readonly List<IcePassage> Passages = new List<IcePassage>();
        public readonly List<Vector4D> Blocks = new List<Vector4D>();      // breakdown: x, y, z, radius (added ice)
        public readonly List<Vector4D> Icicles = new List<Vector4D>();     // tip x, y, z, length (cone up to the roof)
        public readonly List<IceCaveView> Views = new List<IceCaveView>();
        public int SeaCaves, Conduits, Moulins, Chambers, Chokes;
        public long VoxelsCarved, VoxelsAdded;

        /// <summary>Plans the caves of one berg. inside(x, y, z) is the berg's body field (metres inside, + in ice).</summary>
        public static IceCaves Plan(int seed, IceShape shape, double H, double L, double W, double D, Func<double, double, double, double> inside,
                                    double bandNx, double bandNz, double[] crNx, double[] crNy, double[] crA, int crevasses)
        {
            var c = new IceCaves();
            if (Math.Min(L, W) < 14 || H < 5) return c;                       // smaller than a ship's way in
            var r = new Random(seed * 4241 + 11);
            double scale = Math.Min(1.0, Math.Min(L, W) / 80.0);

            // ---- SEA CAVES at the waterline
            int seaN = 1 + (Math.Min(L, W) > 50 ? r.Next(2) : 0);
            for (int k = 0; k < seaN; k++)
            {
                double a = r.NextDouble() * 2 * Math.PI;
                if (crevasses > 0 && r.NextDouble() < 0.7) { int q = r.Next(crevasses); a = Math.Atan2(crNx[q], -crNy[q]) + (r.Next(2) == 0 ? 0 : Math.PI); }   // along a crack's direction
                Vector3D dir = new Vector3D(Math.Cos(a), Math.Sin(a), 0);
                Vector3D mouth = Edge(inside, dir, 0.5);
                if (double.IsNaN(mouth.X)) continue;
                double hc = Math.Max(3.5, Math.Min(12.0, 0.28 * H + 4 * scale));     // roof over the sea at the mouth (GAME CHOICE: a small ship fits)
                double wc = hc * (1.6 + 0.8 * r.NextDouble());
                double len = (0.25 + 0.2 * r.NextDouble()) * Math.Min(L, W);
                double floor = -2.0;
                Vector3D side = new Vector3D(-dir.Y, dir.X, 0);
                double lam = 6 * wc, amp = 0.15 * wc, ph = r.NextDouble() * 6.28;
                Vector3D prev = mouth - dir * 4;                                 // start outside, so the mouth is open
                int steps = Math.Max(4, (int)(len / 2));
                for (int s = 1; s <= steps; s++)
                {
                    double t = (double)s / steps, along = t * len;
                    Vector3D p = mouth - dir * along + side * (amp * Math.Sin(2 * Math.PI * along / lam + ph));
                    double shrink = 1 - 0.4 * t;                                    // lower and narrower inward (the waves lose their energy)
                    c.Passages.Add(new IcePassage { A = prev, B = p, Kind = IceCaveKind.Sea, Width = wc * shrink, Height = hc * shrink, Floor = floor });
                    prev = p;
                }
                double cr = Math.Max(4.0, 0.75 * wc);                               // the domed chamber at the back
                Vector3D ch = prev + new Vector3D(0, 0, 0.3 * cr);
                if (inside(ch.X, ch.Y, ch.Z + cr) > 2.5)                            // only where at least 2.5 m of roof remains
                {
                    c.Passages.Add(new IcePassage { A = ch, B = ch, Kind = IceCaveKind.Chamber, Radius = cr });
                    c.Chambers++;
                    int nb = 3 + r.Next(5);                                         // roof fall on the chamber's floor
                    for (int b = 0; b < nb; b++)
                    {
                        double ba = r.NextDouble() * 6.28, bd = r.NextDouble() * 0.7 * cr, br = 0.6 + 1.2 * r.NextDouble();
                        c.Blocks.Add(new Vector4D(ch.X + Math.Cos(ba) * bd, ch.Y + Math.Sin(ba) * bd, floor + 0.4 * br + 1.0, br));
                    }
                }
                // icicles on the roof in the first 15 m
                for (int s = 0; s < 10; s++)
                {
                    double along = r.NextDouble() * Math.Min(15, len * 0.6), off = (r.NextDouble() - 0.5) * 0.8 * wc;
                    Vector3D p = mouth - dir * along + side * off;
                    double roof = hc * (1 - 0.4 * along / len) * Math.Sqrt(Math.Max(0, 1 - Math.Pow(off / (0.5 * wc), 2)));
                    if (roof < 2) continue;
                    double il = 0.8 + 1.7 * r.NextDouble();
                    c.Icicles.Add(new Vector4D(p.X, p.Y, floor + roof - il, il));
                }
                c.SeaCaves++;
                c.Views.Add(new IceCaveView { At = mouth + dir * 6 + new Vector3D(0, 0, 1.6), YawDeg = Yaw(-dir), PitchDeg = 2, Name = "sea cave " + k + ", from outside the mouth" });
                c.Views.Add(new IceCaveView { At = mouth - dir * (0.45 * len) + new Vector3D(0, 0, 1.6), YawDeg = Yaw(-dir), PitchDeg = 8, Name = "sea cave " + k + ", half way in" });
                c.Views.Add(new IceCaveView { At = prev + new Vector3D(0, 0, 1.6), YawDeg = Yaw(dir), PitchDeg = 4, Name = "sea cave " + k + ", from the chamber looking out" });
            }

            // ---- ENGLACIAL CONDUITS (keyhole canyons) with a moulin each, if the berg stands high enough to hold them
            int conN = H >= 10 ? 1 + (Math.Min(L, W) > 60 ? r.Next(2) : 0) : 0;
            for (int k = 0; k < conN; k++)
            {
                double rr = Math.Max(1.8, Math.Min(3.5, 1.5 + 0.03 * Math.Min(L, W)));   // roof tube radius (real 0.5-4 m: the large end)
                double slotW = rr * (0.7 + 0.3 * r.NextDouble()), slotD = rr * (1.5 + 1.5 * r.NextDouble());
                // the whole keyhole (slot + tube) and a roof of 2.5 m must fit in the ice above the water: shrink the slot, then the tube
                double room = 0.75 * H - 1.0 - 2.5;
                if (slotD + 2 * rr > room) slotD = Math.Max(rr, room - 2 * rr);
                if (slotD + 2 * rr > room) { rr = Math.Max(1.2, room / 3); slotD = rr; slotW = Math.Min(slotW, 0.9 * rr); }
                double z0 = 1.0 + Math.Max(0, Math.Min(0.25 * H, room - slotD - 2 * rr));   // the canyon floor, above the water (vadose)
                // the moulin: on a crevasse when there is one, else at a seeded point; the berg must be thick there
                Vector3D top = Vector3D.Zero; bool found = false;
                for (int tries = 0; tries < 40 && !found; tries++)
                {
                    double px = (r.NextDouble() - 0.5) * 0.5 * L, py = (r.NextDouble() - 0.5) * 0.5 * W;
                    double ox = 0, oy = 0;
                    if (crevasses > 0 && tries < 25)
                    {
                        int q = r.Next(crevasses); double s = (r.NextDouble() - 0.5) * 0.5 * Math.Min(L, W);
                        px = crNx[q] * crA[q] - crNy[q] * s; py = crNy[q] * crA[q] + crNx[q] * s;
                        ox = crNx[q] * 6; oy = crNy[q] * 6;                     // on a crack the ice is cut: judge the roof beside it
                    }
                    if (inside(px + ox, py + oy, z0 + slotD + 2 * rr + 2.5) > 0 && inside(px + ox, py + oy, z0) > 2) { top = new Vector3D(px + ox, py + oy, z0); found = true; }
                }
                if (!found) continue;
                // 2026-11-07 (owner: the star-shaped hole): the shaft stands BESIDE the crack (where its roof was judged), so the crack
                // does not cut lobes into its mouth; real moulins are round shafts that open into a funnel at the surface
                double ztop = z0; while (inside(top.X, top.Y, ztop + 1) > 0 && ztop < H + 5) ztop += 1;
                double mr = rr * (1.0 + 0.5 * r.NextDouble());
                c.Passages.Add(new IcePassage { A = new Vector3D(top.X, top.Y, z0 + 0.5 * rr), B = new Vector3D(top.X, top.Y, ztop + 2), Kind = IceCaveKind.Moulin, Radius = mr });
                c.Moulins++;
                // the canyon from the moulin's foot to the berg's side, meandering, along the layering's dip, stepping down where it re-routed
                // it runs along the berg's long axis (the longest way through the ice), one way or the other, with a seeded swing
                double a = (r.Next(2) == 0 ? 0 : Math.PI) + (r.NextDouble() - 0.5) * 0.8;
                if (W > L) a += Math.PI / 2;
                Vector3D dir = new Vector3D(Math.Cos(a), Math.Sin(a), 0), side = new Vector3D(-dir.Y, dir.X, 0);
                Vector3D best = Vector3D.Zero; double bestDepth = -1e9;
                double lam = (10 + 4 * r.NextDouble()) * slotW * 2, amp = (0.6 + 0.6 * r.NextDouble()) * slotW * 2;   // meander wavelength about ten widths (GAME CHOICE)
                double dip = -Math.Abs(bandNx) * 0.15;                                    // follows the layering down gently
                Vector3D p = new Vector3D(top.X, top.Y, z0), prev = p; double z = z0, ph = r.NextDouble() * 6.28;
                bool choked = false;
                for (double along = 1.5; along < 1.2 * Math.Max(L, W); along += 1.5)
                {
                    z += dip * 1.5;
                    if (r.NextDouble() < 0.02 && z > 3 + slotD) z -= 2 + 2 * r.NextDouble();   // a knickpoint: the stream re-routed lower
                    Vector3D q = new Vector3D(top.X, top.Y, 0) + dir * along + side * (amp * Math.Sin(2 * Math.PI * along / lam + ph)); q.Z = z;
                    bool kindTube = z < 0.5;                                               // under the water: a rounded tube
                    c.Passages.Add(new IcePassage { A = prev, B = q, Kind = kindTube ? IceCaveKind.Tube : IceCaveKind.Conduit, Width = slotW, Height = slotD, Radius = kindTube ? rr * 1.1 : rr });
                    if (!choked && along > 15 && r.NextDouble() < 0.03)                    // a roof fall chokes the canyon here (Gulley's breccia)
                    {
                        choked = true; c.Chokes++;
                        for (int b = 0; b < 6; b++) { double br = 0.5 + 0.9 * r.NextDouble(); c.Blocks.Add(new Vector4D(q.X + (r.NextDouble() - 0.5) * slotW, q.Y + (r.NextDouble() - 0.5) * slotW, z + br * 0.6 + b * 0.5, br)); }
                    }
                    prev = q;
                    double deep = inside(q.X, q.Y, q.Z + 0.5 * slotD);
                    if (deep < -3) break;                                                  // out through the side: a portal
                    if (along > 8 && deep > bestDepth) { bestDepth = deep; best = q; }       // the deepest point inside the ice: the view
                }
                if (bestDepth > 0)
                {
                    c.Views.Add(new IceCaveView { At = best + new Vector3D(0, 0, 1.6), YawDeg = Yaw(dir), PitchDeg = 12, Name = "englacial canyon " + k + ", deep inside, looking down-stream" });
                    c.Views.Add(new IceCaveView { At = best + new Vector3D(0, 0, 1.6), YawDeg = Yaw(-dir), PitchDeg = 12, Name = "englacial canyon " + k + ", deep inside, looking up-stream" });
                }
                c.Views.Add(new IceCaveView { At = new Vector3D(top.X, top.Y, z0 + 1.6), YawDeg = Yaw(dir), PitchDeg = 70, Name = "foot of the moulin " + k + ", looking up the shaft" });
                c.Conduits++;
            }
            return c;
        }

        static double Yaw(Vector3D d) { return Math.Atan2(d.X, d.Y) * 180 / Math.PI; }   // renderer yaw: 0 along +y (berg), measured toward +x

        /// <summary>The berg's side along a horizontal direction at height z (first point outside, marching out from the centre).</summary>
        static Vector3D Edge(Func<double, double, double, double> inside, Vector3D dir, double z)
        {
            for (double s = 0; s < 600; s += 0.5)
                if (inside(dir.X * s, dir.Y * s, z) < 0) return new Vector3D(dir.X * s, dir.Y * s, z);
            return new Vector3D(double.NaN, 0, 0);
        }

        /// <summary>Signed distance to the cave air (negative inside a cave), metres.</summary>
        public double AirDistance(double x, double y, double z, int i)
        {
            var g = Passages[i];
            var p = new Vector3D(x, y, z);
            if (g.Kind == IceCaveKind.Chamber)
            {
                var q = p - g.A; q.Z *= 1.6;                                               // a flattened dome
                return q.Length() - g.Radius;
            }
            Vector3D ab = g.B - g.A; double l2 = ab.LengthSquared();
            double t = l2 > 1e-9 ? MathHelper.Clamp(Vector3D.Dot(p - g.A, ab) / l2, 0, 1) : 0;
            Vector3D c = g.A + ab * t, rel = p - c;
            if (g.Kind == IceCaveKind.Tube) return rel.Length() - g.Radius;
            if (g.Kind == IceCaveKind.Moulin) { double fu = MathHelper.Clamp((t - 0.7) / 0.3, 0, 1); return rel.Length() - g.Radius * (1 + 1.6 * fu * fu); }   // the funnel at the top
            // local frame: across (horizontal, perpendicular to the passage) and up
            Vector3D along = l2 > 1e-9 ? ab / Math.Sqrt(l2) : Vector3D.UnitX;
            Vector3D across = new Vector3D(-along.Y, along.X, 0); double al = across.Length(); if (al < 1e-6) across = Vector3D.UnitX; else across /= al;
            double u = Vector3D.Dot(rel, across), v = rel.Z;                              // v: up from the centre line's height
            if (g.Kind == IceCaveKind.Sea)
            {
                double vf = z - g.Floor;                                                   // up from the floor
                double ex = u / (0.5 * g.Width), ey = vf / g.Height;
                double q = Math.Sqrt(ex * ex + Math.Max(0, ey) * Math.Max(0, ey));
                double dist = (q - 1) * Math.Min(0.5 * g.Width, g.Height);
                return Math.Max(dist, -vf);                                                // solid under the floor
            }
            // keyhole: a slot from the floor (v 0) up to the roof tube, whose centre is slotDepth + radius over the floor
            double tubeC = g.Height + g.Radius;
            double dTube = Math.Sqrt(u * u + (v - tubeC) * (v - tubeC)) - g.Radius;
            double sx = Math.Abs(u) - 0.5 * g.Width, sy = Math.Max(-v, v - tubeC);       // the slot box: |u| < w/2, 0 < v < tubeC
            double dSlot = Math.Max(sx, sy);
            if (sx > 0 && sy > 0) dSlot = Math.Sqrt(sx * sx + sy * sy);
            return Math.Min(dTube, dSlot);
        }

        /// <summary>Carves the caves into the body (and adds the fallen blocks and icicles). cx, cy: the box's centre in voxels.</summary>
        public void Carve(IcebergBody b, Func<double, double, double, double> scallop)
        {
            double cx = b.NX * 0.5, cy = b.NY * 0.5;
            for (int i = 0; i < Passages.Count; i++)
            {
                var g = Passages[i];
                double reach = Math.Max(Math.Max(g.Width, g.Height), g.Radius) + g.Radius + g.Height + 3;
                Vector3D lo = Vector3D.Min(g.A, g.B) - new Vector3D(reach), hi = Vector3D.Max(g.A, g.B) + new Vector3D(reach);
                if (g.Kind == IceCaveKind.Sea) { lo.Z = Math.Min(lo.Z, g.Floor - 2); }
                int x0 = Math.Max(0, (int)Math.Floor(lo.X + cx)), x1 = Math.Min(b.NX - 1, (int)Math.Ceiling(hi.X + cx));
                int y0 = Math.Max(0, (int)Math.Floor(lo.Y + cy)), y1 = Math.Min(b.NY - 1, (int)Math.Ceiling(hi.Y + cy));
                int z0 = Math.Max(0, (int)Math.Floor(lo.Z + b.WaterZ)), z1 = Math.Min(b.NZ - 1, (int)Math.Ceiling(hi.Z + b.WaterZ));
                for (int z = z0; z <= z1; z++)
                    for (int y = y0; y <= y1; y++)
                        for (int x = x0; x <= x1; x++)
                        {
                            int q = x + b.NX * (y + b.NY * z);
                            int cont = b.Content[q]; if (cont == 0) continue;
                            double px = x + 0.5 - cx, py = y + 0.5 - cy, pz = z + 0.5 - b.WaterZ;
                            double air = AirDistance(px, py, pz, i);
                            if (air > 2.0) continue;
                            if (air > -1.5 && air < 1.5) air += scallop(px, py, pz);              // the walls' scallops
                            double d = cont >= 255 ? 0.5 : cont / 255.0 - 0.5;                   // the body's distance (exact near its surface)
                            double nd = Math.Min(d, air);
                            double c = nd + 0.5; byte nc = (byte)(c <= 0 ? 0 : c >= 1 ? 255 : Math.Round(c * 255));
                            if (nc < cont) { b.Content[q] = nc; VoxelsCarved++; }
                            if (air < 1.6 && nc > 0 && b.Material[q] != Iceberg.MatDirt) b.Material[q] = pz < 1.2 ? Iceberg.MatWashed : Iceberg.MatBlue;   // the sea washes the low walls   // fresh, clean ice on the walls
                        }
            }
            // fallen blocks (white: shattered, bubbly) and icicles (blue), added
            foreach (var bl in Blocks) AddShape(b, cx, cy, bl.X, bl.Y, bl.Z, bl.W + 1, (x, y, z) => bl.W - Math.Sqrt((x - bl.X) * (x - bl.X) + (y - bl.Y) * (y - bl.Y) + (z - bl.Z) * (z - bl.Z) * 1.4), Iceberg.MatWhite);
            foreach (var ic in Icicles)
                AddShape(b, cx, cy, ic.X, ic.Y, ic.Z + 0.5 * ic.W, ic.W + 1, (x, y, z) =>
                {
                    double up = z - ic.Z; if (up < 0 || up > ic.W + 0.5) return -1;
                    double rad = 0.55 * Math.Min(1.0, up / ic.W + 0.15);                // a cone, widest at the roof
                    return rad - Math.Sqrt((x - ic.X) * (x - ic.X) + (y - ic.Y) * (y - ic.Y));
                }, Iceberg.MatBlue);
        }

        void AddShape(IcebergBody b, double cx, double cy, double sx, double sy, double sz, double reach, Func<double, double, double, double> f, byte mat)
        {
            int x0 = Math.Max(0, (int)Math.Floor(sx - reach + cx)), x1 = Math.Min(b.NX - 1, (int)Math.Ceiling(sx + reach + cx));
            int y0 = Math.Max(0, (int)Math.Floor(sy - reach + cy)), y1 = Math.Min(b.NY - 1, (int)Math.Ceiling(sy + reach + cy));
            int z0 = Math.Max(0, (int)Math.Floor(sz - reach + b.WaterZ)), z1 = Math.Min(b.NZ - 1, (int)Math.Ceiling(sz + reach + b.WaterZ));
            for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        double dd = f(x + 0.5 - cx, y + 0.5 - cy, z + 0.5 - b.WaterZ);
                        double c = dd + 0.5; if (c <= 0) continue; byte nc = (byte)(c >= 1 ? 255 : Math.Round(c * 255));
                        int q = x + b.NX * (y + b.NY * z);
                        if (nc > b.Content[q]) { b.Content[q] = nc; b.Material[q] = mat; VoxelsAdded++; }
                    }
        }
    }
}
