using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    // Archimedes: only material and air that excludes seawater displace it.
    // Flooding uses lost buoyancy with a finite ingress rate at the lowest opening.
    internal sealed class HullDisplacement
    {
        const int CellLimit = 65536, SampleLimit = 192;
        const double RefreshSeconds = 0.20;
        internal const double SteelDensity = 7850;
        readonly HullWaterVolume _volume = new HullWaterVolume();
        readonly Dictionary<Vector3I, double> _air = new Dictionary<Vector3I, double>();
        readonly Dictionary<Vector3I, double> _material = new Dictionary<Vector3I, double>();
        readonly Dictionary<Vector3I, Opening> _open = new Dictionary<Vector3I, Opening>();
        readonly List<Vector3I> _previous = new List<Vector3I>();
        readonly List<Admission> _admission = new List<Admission>();
        readonly Dictionary<Vector3I, Sample> _buckets = new Dictionary<Vector3I, Sample>();
        readonly List<Sample> _samples = new List<Sample>();
        readonly List<IMySlimBlock> _tankBlocks = new List<IMySlimBlock>();
        readonly Dictionary<Vector3I, double> _lastTankRatio = new Dictionary<Vector3I, double>();
        double _last = double.NegativeInfinity, _lastMaterial = double.NegativeInfinity, _lastTankCheck = double.NegativeInfinity;
        bool _lastGasBallastSetting;
        HullWaterVolume.Layout _geometry;
        internal double Flooded { get; private set; }
        internal Vector3D LastBuoyancyForce { get; private set; }
        internal Vector3D LastCenterOfBuoyancy { get; private set; }
        internal float LastPercentUnderwater { get; private set; }

        struct Opening { public double Depth, Air; public int Cells; }
        struct Admission { public Vector3I Cell, Gate; }
        struct Sample
        {
            public double Volume;
            public Vector3D Centre;
            public Vector3I Lower, Upper;
            public Vector3D Half;
        }

        internal void Refresh(IMyCubeGrid grid, WaterSample sea, double gravity, double now)
        {
            if (now - _last < RefreshSeconds) return;
            double dt = Math.Min(0.5, now - _last);
            _last = now;
            double size = grid.GridSize, cellVolume = size * size * size;
            var world = grid.WorldMatrix;
            var layout = _volume.Topology(grid, sea.Up, CellLimit);
            // The volume of construction material depends on the installed
            // block definition and build stage. Cargo changes the grid's weight.
            if (!ReferenceEquals(_geometry, layout) || now - _lastMaterial >= 1)
            {
                ReadMaterial(_volume.Blocks, cellVolume);
                _lastMaterial = now;
            }
            else if (_tankBlocks.Count > 0 && (now - _lastTankCheck >= 0.25
                || TidewrightConfig.GasTankBallast != _lastGasBallastSetting))
            {
                _lastTankCheck = now;
                bool changed = TidewrightConfig.GasTankBallast != _lastGasBallastSetting;
                if (!changed)
                {
                    for (int ti = 0; ti < _tankBlocks.Count; ti++)
                    {
                        var block = _tankBlocks[ti];
                        if (block == null || block.FatBlock == null || block.FatBlock.MarkedForClose) continue;
                        var gasTank = block.FatBlock as IMyGasTank;
                        double filled = gasTank != null ? gasTank.FilledRatio : 0.0;
                        var key = block.Min;
                        double prior;
                        if (!_lastTankRatio.TryGetValue(key, out prior) || Math.Abs(filled - prior) > 0.01) { changed = true; break; }
                    }
                }
                if (changed)
                {
                    ReadMaterial(_volume.Blocks, cellVolume);
                    _lastMaterial = now;
                    _lastGasBallastSetting = TidewrightConfig.GasTankBallast;
                }
            }
            _geometry = layout;

            _open.Clear();
            _admission.Clear();
            _previous.Clear();
            _previous.AddRange(_air.Keys);
            if (sea.Hit && sea.Depth + grid.WorldAABB.HalfExtents.Length() < 0)
                _air.Clear(); // Drain once the entire hull is clear of the water.
            foreach (var cell in layout.Air)
            {
                if (_air.ContainsKey(cell)) continue;
                Vector3I gate; bool closed;
                if (!layout.TryOpening(cell, out gate, out closed)) continue;
                _air.Add(cell, !closed && sea.Hit && Head(sea, layout.Up, gate, world, size) > 0 ? 0 : 1);
            }

            // Cells kept from the previous hull let a new breach fill over time.
            // A hole already present when a world loads starts at equilibrium.
            foreach (var cell in _previous)
            {
                if (!_air.ContainsKey(cell)) continue;
                Vector3I gate; bool closed;
                if (!layout.TryOpening(cell, out gate, out closed))
                {
                    _air.Remove(cell);
                    continue;
                }
                if (closed || !sea.Hit || Head(sea, layout.Up, cell, world, size) <= 0) continue;
                Opening open;
                if (!_open.TryGetValue(gate, out open))
                    open.Depth = Head(sea, layout.Up, gate, world, size);
                if (open.Depth <= 0) continue;
                open.Cells++;
                open.Air += _air[cell];
                _open[gate] = open;
                _admission.Add(new Admission { Cell = cell, Gate = gate });
            }
            foreach (var entry in _admission)
            {
                var open = _open[entry.Gate];
                double rate = Ingress(size * size, open.Depth * open.Air / open.Cells, gravity);
                _air[entry.Cell] = Math.Max(0,
                    _air[entry.Cell] - dt * rate / (open.Cells * cellVolume));
            }
            Flooded = 0;
            foreach (var cell in _air)
                Flooded += (1 - cell.Value) * cellVolume;
            BuildSamples(grid.Min, grid.Max, layout.Up, size, cellVolume);
        }

        static double Head(WaterSample sea, Vector3I up, Vector3I gate, MatrixD world, double size)
        {
            var opening = ((Vector3D)gate - (Vector3D)up * 0.5) * size;
            return sea.DepthOf(Vector3D.Transform(opening, world)) - sea.Wave;
        }

        internal static double Ingress(double area, double head, double gravity)
        {
            return 0.62 * Math.Max(0, area) * Math.Sqrt(2 * Math.Max(0, gravity) * Math.Max(0, head));
        }

        internal static double MaterialVolume(double mass, double envelope, bool sealedTank)
        {
            return Math.Min(envelope, Math.Max(sealedTank ? envelope * 0.7 : 0, mass / SteelDensity));
        }

        internal static double TankMaterialVolume(double mass, double envelope, bool sealedTank, double filledRatio, bool gasTankBallast)
        {
            if (!sealedTank) return Math.Min(envelope, mass / SteelDensity);
            double emptyShare = gasTankBallast ? Math.Max(0.0, Math.Min(1.0, 1.0 - filledRatio)) : 1.0;
            return Math.Min(envelope, Math.Max(envelope * 0.7 * emptyShare, mass / SteelDensity));
        }

        internal bool HasAirCell(Vector3I cell)
        {
            double v;
            return _air.TryGetValue(cell, out v) && v > 0.05;
        }

        void ReadMaterial(IReadOnlyList<IMySlimBlock> blocks, double cellVolume)
        {
            _material.Clear();
            _tankBlocks.Clear();
            _lastTankRatio.Clear();
            bool gasBallast = TidewrightConfig.GasTankBallast;
            foreach (var block in blocks)
            {
                var definition = block.BlockDefinition as MyCubeBlockDefinition;
                if (definition == null || !definition.HasPhysics) continue;
                var extent = block.Max - block.Min + Vector3I.One;
                double cells = (double)extent.X * extent.Y * extent.Z;
                bool tank = definition is MyGasTankDefinition && block.BuildLevelRatio >= definition.CriticalIntegrityRatio
                    && block.FatBlock != null && block.FatBlock.IsFunctional;
                double envelope = cells * cellVolume;
                double part;
                if (tank)
                {
                    _tankBlocks.Add(block);
                    var gasTank = block.FatBlock as IMyGasTank;
                    double filled = gasTank != null ? gasTank.FilledRatio : 0.0;
                    _lastTankRatio[block.Min] = filled;
                    part = TankMaterialVolume(definition.Mass * block.BuildLevelRatio, envelope, true, filled, gasBallast) / cells;
                }
                else part = MaterialVolume(definition.Mass * block.BuildLevelRatio, envelope, false) / cells;
                for (int x = block.Min.X; x <= block.Max.X; x++)
                    for (int y = block.Min.Y; y <= block.Max.Y; y++)
                        for (int z = block.Min.Z; z <= block.Max.Z; z++)
                            _material[new Vector3I(x, y, z)] = part;
            }
            _lastGasBallastSetting = gasBallast;
        }

        void BuildSamples(Vector3I min, Vector3I max, Vector3I up, double size, double cellVolume)
        {
            _samples.Clear();
            var span = max - min + Vector3I.One;
            var centre = ((Vector3D)min + (Vector3D)max) * 0.5;
            int step = 1;
            while ((long)((span.X + step - 1) / step) * ((span.Y + step - 1) / step) *
                ((span.Z + step - 1) / step) > SampleLimit * 4) step *= 2;
            while (true)
            {
                // Symmetric bins avoid pitching a symmetric hull. Resolve the
                // waterplane through thinner slices than the horizontal bins.
                int vertical = Math.Max(1, step / 2);
                var stride = new Vector3I(up.X == 0 ? step : vertical,
                    up.Y == 0 ? step : vertical, up.Z == 0 ? step : vertical);
                _buckets.Clear();
                foreach (var block in _material)
                    Add(block.Key, block.Value, centre, size, stride);
                foreach (var air in _air)
                {
                    double material;
                    _material.TryGetValue(air.Key, out material);
                    Add(air.Key, Math.Max(0, cellVolume - material) * air.Value, centre, size, stride);
                }
                if (_buckets.Count <= SampleLimit) break;
                step *= 2;
            }
            foreach (var item in _buckets.Values)
            {
                var sample = item;
                sample.Centre /= sample.Volume;
                sample.Half = ((Vector3D)(sample.Upper - sample.Lower + Vector3I.One)) * (0.5 * size);
                _samples.Add(sample);
            }
        }

        void Add(Vector3I cell, double volume, Vector3D middle, double size, Vector3I stride)
        {
            if (volume <= 0) return;
            var p = (Vector3D)cell - middle;
            var key = new Vector3I((int)Math.Round(p.X / stride.X, MidpointRounding.AwayFromZero),
                (int)Math.Round(p.Y / stride.Y, MidpointRounding.AwayFromZero),
                (int)Math.Round(p.Z / stride.Z, MidpointRounding.AwayFromZero));
            Sample sample;
            if (!_buckets.TryGetValue(key, out sample))
                sample.Lower = sample.Upper = cell;
            else
            {
                sample.Lower = Vector3I.Min(sample.Lower, cell);
                sample.Upper = Vector3I.Max(sample.Upper, cell);
            }
            sample.Centre += (Vector3D)cell * (size * volume);
            sample.Volume += volume;
            _buckets[key] = sample;
        }

        internal static bool HasWaves(WaterSample s)
        {
            return !s.Frozen && s.Owner != null && s.Owner.Sheet != null && s.Owner.Waves != null;
        }

        internal double AddLift(MatrixD world, Vector3D com, WaterSample sea, Vector3D flowVelocity,
            Vector3D angularVelocity, double mass, Func<Vector3D, WaterSample> water, double gravity, bool waveMotion,
            ref Vector3D force, ref Vector3D torque)
        {
            double displaced = 0, waterplane = 0;
            Vector3D waveForce = Vector3D.Zero, waveTorque = Vector3D.Zero;
            Vector3D buoyForceSum = Vector3D.Zero, cobAccum = Vector3D.Zero;
            double liftWeightSum = 0;
            int wetSamples = 0, totalSamples = _samples.Count;
            foreach (var sample in _samples)
            {
                var at = Vector3D.Transform(sample.Centre, world);
                var s = sea;
                s.Depth = sea.Hit ? sea.DepthOf(at) : 0;
                // Deep samples can use the same body. Query near the waterline,
                // where its shape, local waves and crossings between bodies matter.
                double span = sample.Half.Length();
                if (sea.Hit && s.Depth < -span - 4 && flowVelocity.LengthSquared() < 900) continue;
                var velocity = flowVelocity + Vector3D.Cross(angularVelocity, at - com);
                double travel = velocity.Length() * GridBuoyancy.Dt;
                int steps = Math.Min(GridBuoyancy.MaxSub, Math.Max(1, (int)Math.Ceiling(travel / Math.Max(0.1, span * 0.5))));
                bool near = !sea.Hit || s.Depth < span + 4 + travel;
                if (!near) steps = 1;
                bool sampleWet = false;
                for (int step = 0; step < steps; step++)
                {
                    var point = steps == 1 ? at : at + velocity * (GridBuoyancy.Dt * (step + 0.5) / steps);
                    if (near) s = water(point);
                    if (!s.Hit) continue;
                    double height = GridBuoyancy.ProjectDepth(sample.Half, world, s.Up);
                    double wet = ImmersedVolume(sample.Volume, s.Depth, height) / steps;
                    if (wet <= 0) continue;
                    displaced += wet;
                    sampleWet = true;
                    Vector3D lift = s.Up * (GridBuoyancy.RhoW * gravity * wet);
                    double liftMag = lift.Length();
                    buoyForceSum += lift;
                    if (liftMag > 1e-9) { cobAccum += point * liftMag; liftWeightSum += liftMag; }
                    force += lift;
                    torque += Vector3D.Cross(point - com, lift);

                    if (!waveMotion || !HasWaves(s)) continue;
                    double area = WaterplaneArea(sample.Volume, s.Depth, height) / steps;
                    if (area <= 0) continue;
                    // Water velocity at the same world point. The ship's motion
                    // across the wave appears in its successive immersion samples.
                    const double interval = 1.0 / 30.0;
                    var xy = s.Owner.Plane(point);
                    double gx, gy;
                    double earlier = s.Owner.Surface(xy.X, xy.Y, WaterBody.Time - interval, 0, out gx, out gy);
                    double rise = Math.Max(-5, Math.Min(5, (s.Wave - earlier) / interval));
                    double relative = rise - Vector3D.Dot(velocity, s.Up);
                    var motion = s.Up * (area * relative);
                    waterplane += area;
                    waveForce += motion;
                    waveTorque += Vector3D.Cross(point - com, motion);
                }
                if (sampleWet) wetSamples++;
            }
            double coefficient = RadiationPerArea(mass, gravity, waterplane);
            force += waveForce * coefficient;
            torque += waveTorque * coefficient;
            LastBuoyancyForce = buoyForceSum;
            LastCenterOfBuoyancy = liftWeightSum > 1e-6 ? cobAccum / liftWeightSum : com;
            LastPercentUnderwater = totalSamples > 0
                ? (float)Math.Max(0, Math.Min(1, (double)wetSamples / totalSamples)) : 0f;
            return displaced;
        }

        internal static double WaterplaneArea(double volume, double depth, double height)
        {
            double margin = 0.5 - Math.Abs(depth) / height;
            return (volume / height) * Math.Max(0, Math.Min(1, margin * 10));
        }

        internal static double RadiationPerArea(double mass, double gravity, double area)
        {
            if (area <= 0 || gravity <= 0) return 0;
            double stiffness = GridBuoyancy.RhoW * gravity * area;
            double damping = 2 * GridBuoyancy.Zeta * Math.Sqrt(stiffness * mass);
            return Math.Min(damping, 0.25 * mass / GridBuoyancy.Dt) / area;
        }

        internal static double ImmersedVolume(double volume, double depth, double height)
        {
            return volume * Math.Max(0, Math.Min(1, 0.5 + depth / height));
        }
    }
}
