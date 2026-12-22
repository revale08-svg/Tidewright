using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using HopelessWorlds;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace HopelessWater
{
    internal static class HullContactFx
    {
        const double Hold = 1.8, Cooldown = 0.22, Reach = 90;
        static readonly MyStringId WetMaterial = MyStringId.GetOrCompute("Square");
        static readonly List<Mark> Marks = new List<Mark>();
        static object _session;
        static bool _reported;

        internal static void Report(Exception ex)
        {
            if (!_reported) { _reported = true; Log.Line("hull water effects: " + ex.Message); }
        }

        internal struct Contact
        {
            public Vector3D Position, Up, Motion;
            public double Force, Speed, Radius;
        }

        struct Mark
        {
            public IMyCubeGrid Grid;
            public Vector3D A, B, C, D;
            public Vector3 Normal;
            public double Born, Strength;
            public Vector3I Cell;
            public IMySlimBlock Block;
            public bool HasBand;
        }

        static bool Recent(long id)
        {
            double now = WaterBody.Time;
            foreach (var mark in Marks)
                if (mark.Grid.EntityId == id && now >= mark.Born && now - mark.Born < Cooldown) return true;
            return false;
        }

        internal static void Record(IMyCubeGrid grid, Contact hit)
        {
            var session = MyAPIGateway.Session;
            if (!ReferenceEquals(session, _session))
            {
                Marks.Clear();
                _session = session;
            }
            if (Net.Dedicated || GpuWater.WakesOff || session?.Camera == null || hit.Speed < 1 ||
                Vector3D.DistanceSquared(hit.Position, session.Camera.Position) > Reach * Reach || Recent(grid.EntityId)) return;

            var world = grid.WorldMatrix;
            var towardSide = hit.Position - grid.WorldAABB.Center;
            towardSide -= hit.Up * Vector3D.Dot(towardSide, hit.Up);
            if (towardSide.LengthSquared() < 0.04)
                towardSide = Vector3D.Cross(hit.Motion, hit.Up);
            if (towardSide.LengthSquared() < 1e-6) return;
            towardSide.Normalize();

            var mark = new Mark { Grid = grid, Born = WaterBody.Time, Strength = Math.Min(1, hit.Speed / 4) };
            if (MyAPIGateway.Physics != null)
            {
                var tangent = Vector3D.Normalize(Vector3D.Cross(hit.Up, towardSide));
                double width = Math.Max(0.16, Math.Min(0.75, hit.Radius));
                double height = Math.Max(0.12, Math.Min(0.30, hit.Radius * 0.6));
                var left = hit.Position - tangent * width;
                var right = hit.Position + tangent * width;
                double depth = Math.Min(16, grid.WorldAABB.HalfExtents.Length() + 0.2);
                IHitInfo a, b, c, d, middle;
                if (OnHull(grid, left + hit.Up * 0.035, towardSide, depth, out a) &&
                    OnHull(grid, right + hit.Up * 0.035, towardSide, depth, out b) &&
                    OnHull(grid, right + hit.Up * height, towardSide, depth, out c) &&
                    OnHull(grid, left + hit.Up * height, towardSide, depth, out d) &&
                    OnHull(grid, hit.Position + hit.Up * (height + 0.035) * 0.5, towardSide, depth, out middle) &&
                    Vector3.Dot(a.Normal, middle.Normal) > 0.96f &&
                    Math.Abs(Vector3D.Dot(middle.Position - a.Position, a.Normal)) < 0.02 &&
                    Vector3.Dot(a.Normal, b.Normal) > 0.96f && Vector3.Dot(a.Normal, c.Normal) > 0.96f &&
                    Vector3.Dot(a.Normal, d.Normal) > 0.96f &&
                    Math.Abs(Vector3D.Dot(d.Position - a.Position, a.Normal)) < 0.02 &&
                    Math.Abs(Vector3D.Dot(c.Position - a.Position, a.Normal)) < 0.02 &&
                    Math.Abs(Vector3D.Dot(b.Position - a.Position, a.Normal)) < 0.02)
                {
                    var inverse = MatrixD.Invert(world);
                    Vector3D lift = (Vector3D)a.Normal * 0.004;
                    mark.A = Vector3D.Transform(a.Position + lift, inverse);
                    mark.B = Vector3D.Transform(b.Position + lift, inverse);
                    mark.C = Vector3D.Transform(c.Position + lift, inverse);
                    mark.D = Vector3D.Transform(d.Position + lift, inverse);
                    mark.Normal = Vector3.TransformNormal(a.Normal, (Matrix)inverse);
                    mark.Cell = grid.WorldToGridInteger(middle.Position - (Vector3D)middle.Normal * 0.04);
                    mark.Block = grid.GetCubeBlock(mark.Cell);
                    mark.HasBand = mark.Block != null;
                }
            }
            if (Marks.Count >= 64) Marks.RemoveAt(0);
            Marks.Add(mark);
        }

        static bool OnHull(IMyCubeGrid grid, Vector3D point, Vector3D outward, double range, out IHitInfo hit)
        {
            return MyAPIGateway.Physics.CastRay(point + outward * range, point - outward * range, out hit, 0) &&
                hit.HitEntity == grid && Vector3D.Dot(hit.Normal, outward) >= 0.35;
        }

        internal static void Draw(Vector3D eye)
        {
            var session = MyAPIGateway.Session;
            if (!ReferenceEquals(session, _session) || GpuWater.WakesOff)
            {
                Marks.Clear();
                _session = session;
                return;
            }

            double now = WaterBody.Time;
            for (int i = Marks.Count - 1; i >= 0; i--)
            {
                var mark = Marks[i];
                double age = now - mark.Born;
                if (age < 0 || age >= Hold || mark.Grid.MarkedForClose || mark.Grid.Closed)
                {
                    Marks.RemoveAt(i);
                    continue;
                }
                if (!mark.HasBand || !ReferenceEquals(mark.Grid.GetCubeBlock(mark.Cell), mark.Block)) continue;
                var world = mark.Grid.WorldMatrix;
                if (Vector3D.DistanceSquared(world.Translation, eye) > Reach * Reach) continue;
                var normal = Vector3.TransformNormal(mark.Normal, (Matrix)world);
                var a = Vector3D.Transform(mark.A, world);
                var b = Vector3D.Transform(mark.B, world);
                var c = Vector3D.Transform(mark.C, world);
                var d = Vector3D.Transform(mark.D, world);
                if (Vector3D.Dot(normal, eye - a) <= 0) continue;
                float fade = (float)(1 - age / Hold);
                var tint = new Vector4(0, 0, 0, (float)(0.22 * mark.Strength * fade * fade));
                MyTransparentGeometry.AddTriangleBillboard(a, b, c, normal, normal, normal, Vector2.Zero, Vector2.UnitX, Vector2.One,
                    WetMaterial, uint.MaxValue, a, tint, VRageRender.MyBillboard.BlendTypeEnum.Standard);
                MyTransparentGeometry.AddTriangleBillboard(a, c, d, normal, normal, normal, Vector2.Zero, Vector2.One, Vector2.UnitY,
                    WetMaterial, uint.MaxValue, a, tint, VRageRender.MyBillboard.BlendTypeEnum.Standard);
            }
        }
    }
}
