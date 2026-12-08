using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private const int ScrewSectionCount = 32;
    private const double ScrewSectionStep = double.Tau / ScrewSectionCount;
    private sealed record ScrewBand(double Start, double End, int[] Sections, ScrewContact? Contact);

    internal static KernelResult<BoundaryComposePlan> PlanScrewTubeWithRod(string name, string coilName, BoundaryScrewTube coil,
        string rodName, BoundaryCylinder rod)
    {
        if (!rod.IsFinite || FindScrewContacts(coil, rod) is not { } contacts)
            return Fail("screw-rod-contact-unsupported", "Use a finite rod with separated closed contacts clear of both guides' end caps.");
        var bands = new List<ScrewBand>();
        var cursor = 0d;
        foreach (var contact in contacts)
        {
            const double margin = 0.055d;
            var start = contact.FirstWinding - margin;
            var end = contact.LastWinding + margin;
            var low = (int)double.Floor((contact.FirstSection - 0.03d) / ScrewSectionStep);
            var high = (int)double.Ceiling((contact.LastSection + 0.03d) / ScrewSectionStep);
            if (start <= cursor + margin || end >= coil.End - margin || high - low >= ScrewSectionCount)
                return Fail("screw-rod-chart-unsupported", "Each contact must fit strictly inside one angular chart and be separated from adjacent contacts and caps.");
            AddClearBands(start);
            bands.Add(new(start, end, [low, high, low + ScrewSectionCount], contact));
            cursor = end;
        }
        AddClearBands(coil.End);

        var rodAxis = rod.Axis.ToVector();
        var average = contacts[0].Samples.Select(p => p.Point - rod.Origin).Aggregate(Vector3D.Zero, (sum, offset) => sum + offset);
        if (!Direction3D.TryCreate(average - rodAxis * average.Dot(rodAxis), out var rodRef))
            return Fail("screw-rod-cylinder-chart-unsupported", "Could not qualify an angular chart for the rod contact.");
        var rodCross = rodAxis.Cross(rodRef.ToVector());
        var rodTrims = new BoundaryUse[]?[2];
        var loops = new Dictionary<ScrewContact, BoundaryUse[]>();
        var index = 0;
        foreach (var contact in contacts)
        {
            var signs = contact.Samples.Select(sample => (sample.Point - rod.Origin).Dot(rodRef.ToVector())).ToArray();
            var side = signs.All(s => s > 1e-3d) ? 0 : signs.All(s => s < -1e-3d) ? 1 : -1;
            if (side < 0 || rodTrims[side] is not null)
                return Fail("screw-rod-cylinder-chart-unsupported", "This route needs each rod contact on its own half-cylinder chart.");
            var radial = rodRef.ToVector() * (side == 0 ? 1d : -1d);
            var transverse = rodCross * (side == 0 ? 1d : -1d);
            var coilUses = new BoundaryUse[4];
            var rodUses = new BoundaryUse[4];
            var memo = new Dictionary<double, ScrewTracePoint>();
            try
            {
                index++;
                var points = Enumerable.Range(0, 4).Select(q => Trace(q * double.Pi / 2d)).ToArray();
                for (var q = 0; q < 4; q++)
                {
                    var from = q * double.Pi / 2d;
                    var to = (q + 1) * double.Pi / 2d;
                    var domain = new ParameterInterval(from, to);
                    var a = points[q];
                    var b = points[(q + 1) % 4];
                    const int spans = 48;
                    var space = FitBoundaryTrim(domain, a.Point, b.Point, spans, t => { var p = Trace(t); return (p.Point, p.Tangent); });
                    var edge = new BoundaryEdge($"Junction{index}.{q + 1}", CurveGeometry.FromBSpline(space), domain, a.Point, b.Point);
                    var onCoil = FitBoundaryTrim(domain, CoilUv(a).Point, CoilUv(b).Point, spans, t => CoilUv(Trace(t)));
                    var onRod = FitBoundaryTrim(domain, RodUv(a).Point, RodUv(b).Point, spans, t => RodUv(Trace(t)));
                    coilUses[3 - q] = edge.Backward with { Pcurve = PcurveGeometry.Polynomial(domain, onCoil) };
                    rodUses[q] = edge.Forward with { Pcurve = PcurveGeometry.Polynomial(domain, onRod) };
                }
            }
            catch (InvalidOperationException exception)
            {
                return Fail("screw-rod-trace-invalid", exception.Message);
            }
            loops.Add(contact, coilUses);
            rodTrims[side] = rodUses;

            ScrewTracePoint Trace(double phase)
            {
                if (!memo.TryGetValue(phase, out var point))
                    memo.Add(phase, point = contact.At(phase == double.Tau ? 0d : phase)
                        ?? throw new InvalidOperationException("The contact could not be continued as a transverse closed trim."));
                return point;
            }
            static (Point3D Point, Vector3D Tangent) CoilUv(ScrewTracePoint p) =>
                (new(p.Winding, p.Section, 0d), new(p.DWinding, p.DSection, 0d));
            (Point3D Point, Vector3D Tangent) RodUv(ScrewTracePoint p)
            {
                var offset = p.Point - rod.Origin;
                var x = offset.Dot(radial);
                var y = offset.Dot(transverse);
                var du = (x * p.Tangent.Dot(transverse) - y * p.Tangent.Dot(radial)) / (x * x + y * y);
                return (new(double.Atan2(y, x), offset.Dot(rodAxis), 0d), new(du, p.Tangent.Dot(rodAxis), 0d));
            }
        }

        var faces = new List<BoundaryComposeFace>();
        var stations = bands.Select(band => band.Start).Append(bands[^1].End).ToArray();
        var rings = new SortedDictionary<int, BoundaryEdge>[stations.Length];
        for (var i = 0; i < rings.Length; i++)
        {
            var cuts = (i > 0 ? bands[i - 1].Sections : []).Concat(i < bands.Count ? bands[i].Sections : [])
                .Select(Wrap).Distinct().Order().ToArray();
            rings[i] = new();
            for (var j = 0; j < cuts.Length; j++)
            {
                var minorStart = cuts[j];
                var minorEnd = j + 1 < cuts.Length ? cuts[j + 1] : cuts[0] + ScrewSectionCount;
                var curve = SectionCurve(minorStart, minorEnd, stations[i]);
                rings[i].Add(minorStart, SplineEdge(curve) with
                {
                    Start = Corner(stations[i], minorStart), End = Corner(stations[i], minorEnd)
                });
            }
        }
        for (var i = 0; i < bands.Count; i++)
        {
            var band = bands[i];
            var count = (int)double.Ceiling((band.End - band.Start) / (double.Pi / 14d));
            var theta = Enumerable.Range(0, count + 1).Select(j => j == count ? band.End : band.Start + (band.End - band.Start) * j / count).ToArray();
            var seams = band.Sections.Take(band.Sections.Length - 1).ToDictionary(cut => Wrap(cut), cut =>
            {
                var (sin, cos) = double.SinCos(Wrap(cut) * ScrewSectionStep);
                return SplineEdge(FitQuinticBoundary(theta, t => coil.Turn(t, coil.Radius + coil.SectionRadius * cos, coil.SectionRadius * sin))) with
                {
                    Start = Corner(band.Start, cut), End = Corner(band.End, cut)
                };
            });
            for (var j = 0; j + 1 < band.Sections.Length; j++)
            {
                var lo = band.Sections[j];
                var hi = band.Sections[j + 1];
                var section = SectionCurve(lo, hi, 0d, local: true);
                var columns = section.ControlPoints.Select(control => FitQuinticBoundary(theta, t => coil.Turn(t, control.X, control.Z))).ToArray();
                var net = Enumerable.Range(0, columns[0].ControlPoints.Count)
                    .Select(k => columns.Select(col => col.ControlPoints[k]).ToArray()).ToArray();
                var surface = new BSplineSurfaceWithKnots(5, 5, net, "UNSPECIFIED", false, false, false,
                    columns[0].KnotMultiplicities, section.KnotMultiplicities, theta, section.KnotValues, "UNSPECIFIED");
                var wall = new List<BoundaryUse> { AtSection(seams[Wrap(lo)], lo, false) };
                wall.AddRange(AtStation(i + 1, lo, hi));
                wall.Add(AtSection(seams[Wrap(hi)], hi, true));
                wall.AddRange(Reverse(AtStation(i, lo, hi)));
                faces.Add(new($"CoilWall{i + 1}.{j + 1}", coilName + ".Wall", SurfaceGeometry.FromBSplineSurfaceWithKnots(surface),
                    [], wall, SecondTrim: j == 0 && band.Contact is { } contact ? loops[contact] : null, SecondTrimIsHole: true));
            }
        }

        Point3D Corner(double station, int cut) => coil.Evaluate(station, Wrap(cut) * ScrewSectionStep).Point;
        AddCoilCap(0, true);
        AddCoilCap(stations.Length - 1, false);
        AddRod();
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        void AddClearBands(double end)
        {
            var count = (int)double.Ceiling((end - cursor) / (double.Pi / 5d));
            for (var i = 0; i < count; i++)
                bands.Add(new(cursor + (end - cursor) * i / count, i + 1 == count ? end : cursor + (end - cursor) * (i + 1) / count,
                    [0, 8, 16, 24, ScrewSectionCount], null));
        }

        BSpline3Curve SectionCurve(int from, int to, double theta, bool local = false)
        {
            var knots = Enumerable.Range(from, to - from + 1).Select(k => k * ScrewSectionStep).ToArray();
            var radial = local ? new Vector3D(1, 0, 0) : coil.Radial(theta);
            var vertical = local ? new Vector3D(0, 0, 1) : coil.Axis.ToVector();
            var center = local ? new Point3D(coil.Radius, 0, 0) : coil.Turn(theta, coil.Radius, 0d).Point;
            return FitQuinticBoundary(knots, phi =>
            {
                var (s, c) = double.SinCos(Wrap((int)double.Round(phi / ScrewSectionStep)) * ScrewSectionStep);
                var offset = (radial * c + vertical * s) * coil.SectionRadius;
                return (center + offset, (vertical * c - radial * s) * coil.SectionRadius, -offset);
            });
        }

        IEnumerable<BoundaryUse> AtStation(int i, int from, int to)
        {
            var cuts = Enumerable.Range(from, to - from).Where(v => rings[i].ContainsKey(Wrap(v))).Append(to).ToArray();
            for (var j = 0; j + 1 < cuts.Length; j++)
            {
                var edge = rings[i][Wrap(cuts[j])];
                yield return edge.Forward with { Pcurve = PcurveGeometry.Line(edge.Interval,
                    new(stations[i], cuts[j] * ScrewSectionStep), new(stations[i], cuts[j + 1] * ScrewSectionStep)) };
            }
        }

        BoundaryUse AtSection(BoundaryEdge edge, int section, bool reverse) => new(edge, reverse,
            PcurveGeometry.Line(edge.Interval, new(edge.Interval.Start, section * ScrewSectionStep), new(edge.Interval.End, section * ScrewSectionStep)));

        void AddCoilCap(int i, bool start)
        {
            var theta = stations[i];
            var rim = rings[i].Values.Select(edge => edge.Forward);
            var normal = Direction3D.Create(coil.Azimuth(theta) * (start ? -1d : 1d));
            var support = new PlaneSurface(coil.Turn(theta, coil.Radius, 0d).Point, normal, Direction3D.Create(coil.Radial(theta)));
            var label = start ? "Start" : "End";
            faces.Add(new("Coil" + label, coilName + "." + label, SurfaceGeometry.FromPlane(support), [], (start ? rim : Reverse(rim)).ToArray()));
        }

        void AddRod()
        {
            var a = rod.Origin + rodAxis * rod.From;
            var b = rod.Origin + rodAxis * rod.To;
            var positive = rodCross * rod.Radius;
            var plus = LineEdge(a + positive, b + positive);
            var minus = LineEdge(a - positive, b - positive);
            var start = new BoundaryUse[2];
            var end = new BoundaryUse[2];
            for (var side = 0; side < 2; side++)
            {
                var radial = side == 0 ? rodRef : Direction3D.Create(-rodRef.ToVector());
                var left = side == 0 ? minus : plus;
                var right = side == 0 ? plus : minus;
                var sa = Rim(a, radial, left.Start, right.Start);
                var sb = Rim(b, radial, left.End, right.End);
                var surface = SurfaceGeometry.FromCylinder(new CylinderSurface(rod.Origin, rod.Axis, rod.Radius, radial));
                faces.Add(new($"RodWall{side + 1}", rodName + ".Wall", surface, [],
                    [sa.Forward, right.Forward, sb.Backward, left.Backward], SecondTrim: rodTrims[side], SecondTrimIsHole: true));
                start[1 - side] = sa.Backward;
                end[side] = sb.Forward;
            }
            faces.Add(new("RodStart", rodName + ".Start", SurfaceGeometry.FromPlane(new PlaneSurface(a, Direction3D.Create(-rodAxis), rodRef)), [], start));
            faces.Add(new("RodEnd", rodName + ".End", SurfaceGeometry.FromPlane(new PlaneSurface(b, rod.Axis, rodRef)), [], end));
            BoundaryEdge Rim(Point3D center, Direction3D radial, Point3D from, Point3D to) => new(null,
                CurveGeometry.FromCircle(new Circle3Curve(center, rod.Axis, rod.Radius, radial)), new(-double.Pi / 2d, double.Pi / 2d), from, to);
        }

        static int Wrap(int cut) => (cut % ScrewSectionCount + ScrewSectionCount) % ScrewSectionCount;
        static BoundaryEdge SplineEdge(BSpline3Curve curve) => new(null, CurveGeometry.FromBSpline(curve),
            new(curve.DomainStart, curve.DomainEnd), curve.ControlPoints[0], curve.ControlPoints[^1]);
        static IEnumerable<BoundaryUse> Reverse(IEnumerable<BoundaryUse> uses) => uses.Reverse().Select(use => use with { Reversed = !use.Reversed });
    }
}
