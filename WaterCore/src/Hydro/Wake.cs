// THE PLAYER'S BODY PUSHES THE WATER (0.6.0), carried over from Hopeless Water 0.6.3 (MovingSurface.Ripple),
// the same rule and the same numbers, on Hydro's water:
//   - the field (Ripples) lies on the player's region and follows the player by whole cells;
//   - while the body crosses the surface, going down takes the place of water, which rises around it (and
//     the reverse): the waterline area of the body times its vertical speed, as volume, at 0.8 m around it;
//   - moving through it, water piles ahead and drops behind: a strip 0.45 m wide and 0.3 m deep (CHOSEN in
//     Water) at the body's speed, 0.4 m ahead and behind;
//   - the waterline area is the body's volume shared up its height as SwimModel shares it.
// Decoration: the simulation's own water is not changed by it (the ripples keep their volume, and are drawn
// over the surface by RipplePatch).
using System;
using Sandbox.Game.Entities.Character;
using Sandbox.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class Wake
    {
        internal static Ripples Field;
        static Region _owner;
        internal static long Pushes;

        /// <summary>Each simulation update (60 a second).</summary>
        internal static void Step()
        {
            var R = HydroSession.Region;
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
            // 2026-10-25 the field follows whatever the player controls -- the character, or the cockpit of the grid it pilots.
            // Before, piloting a grid left no field at all, so RipplePatch drew nothing finer, and Hopeless Water's wake (drawn
            // through it) never showed (owner: "a grid provided no wake"). Only a character pushes it here (Body, below).
            var ent = ctl != null ? ctl.Entity : null;
            var ch = ent as MyCharacter;
            if (R == null || ent == null || ent.PositionComp == null) { Field = null; _owner = null; return; }
            Vector3D at = ent.PositionComp.GetPosition();
            double gx, gy, gh;
            if (!R.ToGrid(at, out gx, out gy, out gh) || gx < 0 || gy < 0 || gx >= R.N || gy >= R.N) { Field = null; _owner = null; return; }
            double x = gx * R.Dx, y = gy * R.Dx;
            if (Field == null || !ReferenceEquals(_owner, R)) { Field = new Ripples(); Field.Reset(x, y, R); _owner = R; }
            Field.Follow(x, y);
            var w = HydroSession.WaterAt(at);
            if (ch != null && w.Hit && !ch.IsDead && ch.Parent == null && ch.Physics != null)
            {
                Vector3D up = w.Up;
                // Against the water (new in Hydro, which has currents): a body standing in a river parts it as a
                // body walking through still water does.
                Vector3 v = ch.Physics.LinearVelocity - (Vector3)w.Current;
                double vUp = Vector3D.Dot(v, up);
                Vector3D vh = (Vector3D)v - up * vUp;
                var def = ch.Definition;
                double H = def != null && def.CharacterHeight > 1f ? def.CharacterHeight : 1.8;
                double feet = w.Depth, sp = vh.Length(), dX = 0, dY = 0;
                if (sp > 0.05)
                {
                    double ax, ay, ah;
                    if (R.ToGrid(at + vh / sp * 0.4, out ax, out ay, out ah)) { dX = ax * R.Dx - x; dY = ay * R.Dx - y; } else sp = 0;
                }
                // 2026-10-24: where Hopeless Water's interaction runs, it pushes this water (its field, drawn by RipplePatch); not twice
                if (!Partner.WaterInteracts) Pushes += Body(Field, x, y, dX, dY, feet, H, ch.BaseMass, vUp, sp);
            }
            Field.Tick();
        }

        /// <summary>Game-free (test/RippleCheck): one 1/60 s of a body at (x, y) in the field's plane, 'feet' metres
        /// into the water, 'height' tall, 'mass' kg of its own, moving vUp along the water's up and 'across' m/s
        /// over it towards (dX, dY) (0.4 m ahead, in the plane). Returns the pushes made.</summary>
        internal static int Body(Ripples f, double x, double y, double dX, double dY, double feet, double height, double mass, double vUp, double across)
        {
            if (!(feet > 0 && feet < height)) return 0;
            int n = 0;
            double vol = Math.Max(0.02, mass / SwimModel.BodyDensity);
            double z = feet, sh = SwimModel.ShoulderAt * height;
            double area = z <= sh ? vol * (1 - SwimModel.HeadShare) / sh : vol * SwimModel.HeadShare / (height - sh);   // waterline area, m2
            double dt = Ripples.Step;
            // Going down: the body takes the place of water, which rises around it (and the reverse).
            double dv = -area * vUp * dt;
            if (Math.Abs(dv) > 1e-6) { f.Push(x, y, 0.8, dv); n++; }
            // Moving through it: water piles ahead and drops behind (a strip 0.45 m wide, 0.3 m deep -- CHOSEN in Water).
            if (across > 0.05)
            {
                double q = 0.45 * 0.3 * across * dt;
                f.Push(x + dX, y + dY, 0.35, q);
                f.Push(x - dX, y - dY, 0.35, -q);
                n += 2;
            }
            return n;
        }

        internal static void Clear() { Field = null; _owner = null; }

        internal static string Status()
        {
            var f = Field;
            return f == null ? "ripples: none (no region under you)" : "ripples: highest " + f.Peak().ToString("0.000") + " m, " + Pushes + " pushes";
        }
    }
}
