using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.Kernel.Core.Math;
using Xunit.Abstractions;
using Spike = Aetheris.FEA.Mechanics.LinearElasticSolver.ContactSpike;

namespace Aetheris.FEA.Tests;

/// <summary>Spike 1 of the assembly-FEA proposal, the Pin idealization: a shaft in a bore with running clearance,
/// radial and axial motion continuous, rotation about the axis released.</summary>
public sealed class PinCouplingSpikeTests(ITestOutputHelper output)
{
    private const double E = 200e9, Mm = 1e-3, ShaftRadius = 5 * Mm;
    private static readonly Vector3D Axis = new(0, 0, 1);

    private sealed class ZCylinderRegion(string id, Point3D center, double radius, double z0, double z1) : IContinuumRegion, IBoundsClassificationCapability
    {
        public RegionId Id { get; } = new(id);
        public BoundingBox3D Bounds { get; } = new(new(center.X - radius, center.Y - radius, z0), new(center.X + radius, center.Y + radius, z1));

        public ContinuumPointClassification Classify(Point3D p, double tolerance = 1e-9)
        {
            var outside = double.Max(double.Max(z0 - p.Z, p.Z - z1), double.Hypot(p.X - center.X, p.Y - center.Y) - radius);
            return outside > tolerance ? ContinuumPointClassification.Outside : outside >= -tolerance ? ContinuumPointClassification.Boundary : ContinuumPointClassification.Inside;
        }

        public ContinuumBoundsClassification ClassifyBounds(BoundingBox3D b, double tolerance = 1e-9)
        {
            double Near(double lo, double hi, double c) => double.Max(0, double.Max(lo - c, c - hi));
            double Far(double lo, double hi, double c) => double.Max(double.Abs(lo - c), double.Abs(hi - c));
            if (b.Min.Z >= z1 - tolerance || b.Max.Z <= z0 + tolerance || double.Hypot(Near(b.Min.X, b.Max.X, center.X), Near(b.Min.Y, b.Max.Y, center.Y)) >= radius - tolerance) return ContinuumBoundsClassification.Outside;
            return b.Min.Z >= z0 - tolerance && b.Max.Z <= z1 + tolerance && double.Hypot(Far(b.Min.X, b.Max.X, center.X), Far(b.Min.Y, b.Max.Y, center.Y)) <= radius + tolerance
                ? ContinuumBoundsClassification.Inside : ContinuumBoundsClassification.Cut;
        }
    }

    private static Spike.Surface Rect(Point3D origin, Vector3D u, Vector3D v, Vector3D normal) => new([origin, origin + u, origin + u + v, origin + v], normal);

    // ---- A hinge lever: a 40 x 16 x 8 lug on a shaft held at both ends, a roller under it and a load at its tip.
    private static readonly Point3D HingeCenter = new(8 * Mm, 8 * Mm, 4 * Mm);

    private static Spike.Result Lever(double gap, double cell, Func<Vector3D, double[,]> projector, bool roller = true, bool grounded = true,
        Spike.GapBridge bridge = Spike.GapBridge.MidGap, bool definite = false, Vector3D? load = null, bool clampLug = false, double loadX = 36)
    {
        var bore = ShaftRadius + gap;
        var lug = new BoundingBox3D(new(0, 0, 0), new(40 * Mm, 16 * Mm, 8 * Mm));
        // The lattices share no planes: the shaft's overhangs its circle by an uneven margin.
        var shaftBox = new BoundingBox3D(new(2.6 * Mm, 2.7 * Mm, -4 * Mm), new(13.3 * Mm, 13.2 * Mm, 12 * Mm));
        int N(double length) => int.Max(2, (int)double.Round(length / cell));
        Spike.Body[] bodies =
        [
            new("Shaft", new ZCylinderRegion("Shaft", HingeCenter, ShaftRadius, -4 * Mm, 12 * Mm), new LatticeSpec(shaftBox, N(10.7 * Mm), N(10.5 * Mm), N(16 * Mm)), E, 0.3),
            new("Lug", new BlockWithCylindricalHoleRegion(new("Lug"), lug, bore, HingeCenter), new LatticeSpec(lug, N(40 * Mm), N(16 * Mm), N(8 * Mm)), E, 0.3),
        ];
        var supports = new List<Spike.Support>();
        if (grounded)
        {
            supports.Add(new("Low", 0, Rect(new(shaftBox.Min.X, shaftBox.Min.Y, -4 * Mm), new(10.7 * Mm, 0, 0), new(0, 10.5 * Mm, 0), new(0, 0, -1)), Spike.Bonded));
            supports.Add(new("High", 0, Rect(new(shaftBox.Min.X, shaftBox.Min.Y, 12 * Mm), new(10.7 * Mm, 0, 0), new(0, 10.5 * Mm, 0), new(0, 0, 1)), Spike.Bonded));
        }
        if (roller) supports.Add(new("Roller", 1, Rect(new(22 * Mm, 0, 0), new(4 * Mm, 0, 0), new(0, 0, 8 * Mm), new(0, -1, 0)), Spike.Sliding));
        if (clampLug) supports.Add(new("Clamp", 1, Rect(new(40 * Mm, 0, 0), new(0, 16 * Mm, 0), new(0, 0, 8 * Mm), new(1, 0, 0)), Spike.Bonded));
        return Spike.Solve(bodies, [new("Pin", 0, 1, null, projector, new(HingeCenter, ShaftRadius, bore, 0, 8 * Mm, Bridge: bridge))], supports,
            [new(1, Rect(new(loadX * Mm, 16 * Mm, 0), new(4 * Mm, 0, 0), new(0, 0, 8 * Mm), new(0, 1, 0)), (load ?? new(0, -100, 0)) / (32 * Mm * Mm))], checkDefiniteness: definite);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.2)]
    [InlineData(0.4)]
    public void HingeLever_PinForceMatchesStaticsAndCarriesNoMomentAboutItsAxis(double gapMm)
    {
        var r = Lever(gapMm * Mm, 2 * Mm, Spike.Pin(Axis), load: new(30, -100, 20));
        var (pin, momentAbout, area) = r.ContactForce["Pin"]; var load = new Vector3D(30, -100, 20);
        var roller = r.SupportReaction["Roller"]; var ground = r.SupportReaction["Low"] + r.SupportReaction["High"];
        var arm = r.SupportMoment["Roller"](HingeCenter).Z; var loadMoment = (new Point3D(38 * Mm, 16 * Mm, 4 * Mm) - HingeCenter).Cross(load).Z;
        output.WriteLine($"gap {gapMm} mm, dofs {r.Dofs}, {r.Method}: pin {pin}, about axis {momentAbout(HingeCenter).Z:E2} N m; roller {roller}, centre x {8 + 1000 * arm / roller.Y:F2} mm; ground {ground}; skipped {r.SkippedSurfacePieces[0]}");
        Assert.True(r.Converged);
        Assert.Equal(0, r.SkippedSurfacePieces[0]);
        Assert.InRange((pin - load - roller).Length, 0, 1e-5 * 100);         // force balance of the lug
        Assert.InRange((pin + ground).Length, 0, 1e-5 * 100);                // force balance of the shaft
        Assert.InRange(double.Abs(arm + loadMoment), 0, 1e-5 * 100 * 0.03);  // moment balance needs nothing from the pin
        Assert.InRange(double.Abs(momentAbout(HingeCenter).Z), 0, 1e-9 * 100 * 0.03);
        Assert.InRange(8 + 1000 * arm / roller.Y, 22, 26);
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData(0)]
    [InlineData(0.2)]
    [InlineData(0.4)]
    public void RigidMotions_ThePinReleasesSpinOnlyAndTheGapAddsNoFalseStiffness(double gapMm)
    {
        Func<Point3D, Vector3D> Still = _ => Vector3D.Zero;
        Func<Point3D, Vector3D> Spin(Vector3D w) => p => w.Cross(p - HingeCenter) * (Mm / (10 * Mm));   // about 1 mm of travel
        Func<Point3D, Vector3D> Move(Vector3D d) => _ => d * Mm;
        var free = Lever(gapMm * Mm, 2 * Mm, Spike.Pin(Axis), roller: false, grounded: false);
        var reference = free.Energy([Still, Move(new(1, 0, 0))]);
        double Ratio(Spike.Result r, Func<Point3D, Vector3D> a, Func<Point3D, Vector3D> b) => r.Energy([a, b]) / reference;
        var tilt = Spin(new(1, 0, 0));
        var line = $"gap {gapMm} mm, energy relative to a radial offset: lug spin {Ratio(free, Still, Spin(Axis)):E1}, axial {Ratio(free, Still, Move(Axis)):F3}, lug tilt {Ratio(free, Still, tilt):F3}, whole pair tilted {Ratio(free, tilt, tilt):E1}";
        var radial = Lever(gapMm * Mm, 2 * Mm, Spike.Pin(Axis), roller: false, grounded: false, bridge: Spike.GapBridge.Radial);
        output.WriteLine(line + $"; whole pair tilted with radial mapping {Ratio(radial, tilt, tilt):E1}");
        Assert.InRange(double.Abs(Ratio(free, Still, Spin(Axis))), 0, 1e-10);
        Assert.InRange(double.Abs(Ratio(free, tilt, tilt)), 0, 1e-10);
        Assert.True(Ratio(free, Still, Move(Axis)) > 0.1 && Ratio(free, Still, tilt) > 0.01);
        if (gapMm > 0) Assert.True(Ratio(radial, tilt, tilt) > 1e-6);
        // Sliding on the same cylinder is a cylindrical pair: the axial slide is free too.
        var slider = Lever(gapMm * Mm, 2 * Mm, Spike.Sliding, roller: false, grounded: false);
        Assert.InRange(double.Abs(Ratio(slider, Still, Move(Axis))), 0, 1e-10);
        Assert.InRange(double.Abs(Ratio(slider, Still, Spin(Axis))), 0, 1e-10);
    }

    [Fact]
    public void FreeSpin_IsAMechanismTheRollerRemoves()
    {
        bool? Definite(Func<Vector3D, double[,]> p, bool roller) => Lever(0.2 * Mm, 4 * Mm, p, roller: roller, definite: true).PositiveDefinite;
        Assert.False(Definite(Spike.Pin(Axis), false));
        Assert.True(Definite(Spike.Pin(Axis), true));
        Assert.True(Definite(Spike.Bonded, false));
    }

    /// <summary>Equal biaxial tension: u is linear, and the traction on any Z cylinder is purely radial, so a Pin
    /// with no gap must pass it through. A quarter model; symmetry faces lie on lattice planes.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void BiaxialTension_PassesThroughThePin_AndTheGapErrorIsFirstOrder()
    {
        const double Sigma = 1e6, Nu = 0.3, W = 15 * Mm, T = 6 * Mm;
        double Error(double gap, double cell)
        {
            var bore = ShaftRadius + gap; var origin = new Point3D(0, 0, 0);
            var lug = new BoundingBox3D(new(0, 0, 0), new(W, W, T)); var shaft = new BoundingBox3D(new(0, 0, 0), new(5.4 * Mm, 5.4 * Mm, T));
            int N(double length) => int.Max(2, (int)double.Round(length / cell));
            Spike.Surface X(double from, double to) => Rect(new(0, from, 0), new(0, to - from, 0), new(0, 0, T), new(-1, 0, 0));
            Spike.Surface Y(double from, double to) => Rect(new(from, 0, 0), new(to - from, 0, 0), new(0, 0, T), new(0, -1, 0));
            var r = Spike.Solve(
                [
                    new("Shaft", new ZCylinderRegion("Shaft", origin, ShaftRadius, 0, T), new LatticeSpec(shaft, N(5.4 * Mm), N(5.4 * Mm), N(T)), E, Nu),
                    new("Lug", new BlockWithCylindricalHoleRegion(new("Lug"), lug, bore, origin), new LatticeSpec(lug, N(W), N(W), N(T)), E, Nu),
                ],
                [new("Pin", 0, 1, null, Spike.Pin(Axis), new(origin, ShaftRadius, bore, 0, T, 0, double.Pi / 2))],
                [
                    new("SX", 0, X(0, ShaftRadius), Spike.Sliding), new("SY", 0, Y(0, ShaftRadius), Spike.Sliding),
                    new("LX", 1, X(bore, W), Spike.Sliding), new("LY", 1, Y(bore, W), Spike.Sliding),
                    new("LZ", 1, Rect(new(W / 2, W / 2, 0), new(W / 2, 0, 0), new(0, W / 2, 0), new(0, 0, -1)), Spike.Sliding),
                ],
                [new(1, Rect(new(W, 0, 0), new(0, W, 0), new(0, 0, T), new(1, 0, 0)), new(Sigma, 0, 0)), new(1, Rect(new(0, W, 0), new(W, 0, 0), new(0, 0, T), new(0, 1, 0)), new(0, Sigma, 0))]);
            Assert.True(r.Converged);
            var worst = 0d; var travel = Sigma * (1 - Nu) / E * W;
            for (var i = 0; i <= 12; i++) for (var j = 0; j <= 12; j++)
            {
                var p = new Point3D(W * (0.01 + 0.98 * i / 12), W * (0.01 + 0.98 * j / 12), T / 2); var radius = double.Hypot(p.X, p.Y);
                var body = radius < ShaftRadius - 0.1 * Mm ? 0 : radius > bore + 0.1 * Mm ? 1 : -1;
                if (body < 0) continue;
                var u = r.Displacement[body](p);
                worst = double.Max(worst, double.Hypot(u.X - Sigma * (1 - Nu) / E * p.X, u.Y - Sigma * (1 - Nu) / E * p.Y) / travel);
            }
            output.WriteLine($"gap {gap / Mm:F2} mm, cell {cell / Mm} mm, dofs {r.Dofs}, {r.Method}: worst in-plane displacement error {worst:E2} of edge travel");
            return worst;
        }
        var fitted = Error(0, 1 * Mm); Error(0, 0.5 * Mm);
        var gaps = new[] { 0.1, 0.2, 0.4 }.Select(g => Error(g * Mm, 1 * Mm)).ToArray();
        Error(0.4 * Mm, 0.5 * Mm);
        Assert.InRange(fitted, 0, 2e-3);
        Assert.InRange(gaps[2] / gaps[1], 1.5, 2.5);
        Assert.InRange(gaps[2], 0, 0.1);
    }

    /// <summary>The mid-gap extension reaches gap/2 past each cut cell. A sparse Cholesky factor exists only for a
    /// positive definite matrix, so a direct solve is the stability check.</summary>
    [Trait("Category", "Slow")]
    [Theory]
    [InlineData(1.0, 1.6)]
    [InlineData(1.6, 1.6)]
    [InlineData(2.4, 1.6)]
    [InlineData(2.4, 1.2)]
    public void GapUpToTwiceTheCellSize_StaysPositiveDefinite(double gap, double cell)
    {
        var r = Lever(gap * Mm, cell * Mm, Spike.Pin(Axis));
        output.WriteLine($"gap {gap} mm, cell {cell} mm (ratio {gap / cell:F2}): {r.Method}, dofs {r.Dofs}, pin {r.ContactForce["Pin"].Force.Y:F2} N");
        Assert.True(r.Converged);
        Assert.StartsWith("Sparse Cholesky", r.Method);
    }

    /// <summary>Spike 4. The lug is clamped at its far end and pinned at the other, so the pin's share of the load
    /// depends on stiffness, not statics. (On the statically determinate lever the total is exact on any mesh.)</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void ContactForceRecovery_ConvergesFasterThanLocalStress()
    {
        var rows = new List<(double Cell, double Pin, double Bearing)>();
        foreach (var cell in new[] { 4, 8d / 3, 2, 1.6, 4d / 3, 1, 0.8 })
        {
            var r = Lever(0.2 * Mm, cell * Mm, Spike.Pin(Axis), roller: false, clampLug: true, loadX: 20);
            var pin = r.ContactForce["Pin"].Force; var clamp = r.SupportReaction["Clamp"]; var ground = r.SupportReaction["Low"] + r.SupportReaction["High"];
            // Radial stress in the lug at its peak, 45 degrees up toward the clamp, 0.3 mm off the bore wall; and at the
            // mirrored point below, where a real pin with clearance would carry nothing.
            double Radial(double sign)
            {
                double c = double.Sqrt(0.5), sn = sign * c, rad = 5.5 * Mm; var q = r.Stress[1](new(8 * Mm + rad * c, 8 * Mm + rad * sn, 4 * Mm));
                return q[0] * c * c + q[1] * sn * sn + 2 * q[3] * c * sn;
            }
            double bearing = Radial(1), opposite = Radial(-1);
            var lug = (new Vector3D(0, -100, 0) + clamp - pin).Length; var shaft = (pin + ground).Length;
            output.WriteLine($"cell {cell:F2} mm, dofs {r.Dofs}: pin y {pin.Y:F4} N, bearing {bearing / 1e6:F4} MPa, opposite side {opposite / 1e6:F4} MPa; residual lug {lug:E1} N, shaft {shaft:E1} N");
            Assert.True(r.Converged);
            Assert.InRange(double.Max(lug, shaft), 0, 1e-8 * 100);   // both bodies balance on every mesh
            // The linear Pin holds both ways: the far side pulls. Forces are usable; bearing stress at the bore is not.
            if (cell <= 1) Assert.True(bearing < 0 && opposite > 0.5 * -bearing);
            rows.Add((cell, pin.Y, bearing));
        }
        var last = rows[^1];
        foreach (var row in rows.SkipLast(1))
        {
            double p = double.Abs(row.Pin / last.Pin - 1), b = double.Abs(row.Bearing / last.Bearing - 1);
            output.WriteLine($"cell {row.Cell:F2} mm against {last.Cell} mm: pin {p:P2}, bearing {b:P2}");
            Assert.InRange(p, 0, 0.015);
            Assert.True(p < b);
        }
    }
}
