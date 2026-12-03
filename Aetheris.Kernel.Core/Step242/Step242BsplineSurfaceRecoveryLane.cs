using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Step242;

/// <summary>
/// Recovers the analytic surface a vendor exporter encoded as a B-spline.
/// <para>
/// Aetheris keeps an analytic B-rep, so a spline face that is really a cylinder, cone, sphere, torus or plane must be
/// imported as that primitive; otherwise every later stage (trim evaluation, display, export, preflight) pays for a
/// representation the part never needed. Exporters often encode curved primitives with circular sections in one
/// parametric direction. Planes and spheres can also be identified independently of the section directions.
/// </para>
/// <para>
/// What separates an encoded primitive from a free-form blend that merely resembles one is exactness, not closeness.
/// Measured across the corpus, encoded primitives reproduce their sections to about 1e-14 of the part size while
/// genuine blends manage only about 1e-5 - eight orders of magnitude apart - so the section gate is set far below any
/// modelling tolerance. A candidate derived from the section family is then verified against the spline it would
/// replace, at the accuracy the source file itself declares, before it is accepted.
/// </para>
/// </summary>
internal static class Step242BsplineSurfaceRecoveryLane
{
    private const string AnalyticPlaneCandidate = "analytic_plane";
    private const string AnalyticCylinderCandidate = "analytic_cylinder";
    private const string AnalyticConeCandidate = "analytic_cone";
    private const string AnalyticSphereCandidate = "analytic_sphere";
    private const string AnalyticTorusCandidate = "analytic_torus";
    private const string AnalyticEllipsoidCandidate = "analytic_ellipsoid_octant";
    private const string RejectCandidate = "reject";

    /// <summary>Samples taken along one candidate circular section.</summary>
    private const int SectionSampleCount = 9;

    /// <summary>Sections taken across the sweep direction.</summary>
    private const int SectionCount = 7;

    /// <summary>Grid resolution used to verify a recovered surface against the spline it replaces.</summary>
    private const int VerificationSamples = 13;
    private const int MaximumVerificationSamples = 16_384;

    /// <summary>Relative exactness a section must reach to count as an encoded circle rather than a blend.</summary>
    private const double SectionExactnessRelativeTolerance = 1e-9d;

    /// <summary>Even a loose STEP uncertainty must not turn a blend into a primitive.</summary>
    private const double SurfaceExactnessRelativeTolerance = 1e-7d;

    private const double MinimumTolerance = 1e-12d;

    private const string NoSectionsReason = "spline sweeps no exact circular section.";

    /// <summary>A radius slope below this is a constant-radius sweep, which belongs to the cylinder candidate.</summary>
    private const double ConeMinimumRadiusSlope = 1e-9d;

    /// <summary>Fixed power iterations used to fit the sweep axis; the centres are near-collinear, so this converges at once.</summary>
    private const int AxisFitIterations = 32;

    internal readonly record struct RecoveryDecision(
        string CandidateName,
        SurfaceGeometry? RecoveredSurface,
        string Reason);

    /// <summary>
    /// Decides whether <paramref name="surface"/> is an encoded analytic primitive.
    /// <paramref name="declaredAccuracyMillimetres"/> is the source file's own distance accuracy when it states one.
    /// </summary>
    public static RecoveryDecision Decide(BSplineSurfaceWithKnots surface, double? declaredAccuracyMillimetres = null)
    {
        var context = RecoveryContext.Create(surface, declaredAccuracyMillimetres);
        var engine = new JudgmentEngine<RecoveryContext>();
        var judgment = engine.Evaluate(context, BuildCandidates());

        if (judgment.Selection is { } selection)
        {
            var probe = context.Select(selection.Candidate.Name);
            return new RecoveryDecision(selection.Candidate.Name, probe.Surface, probe.Reason);
        }

        // Every candidate carries why it was not admissible; that list is the whole account of the decision, so it is
        // reported verbatim rather than collapsed into "unsupported".
        var reasons = judgment.Rejections
            .Select(rejection => $"{rejection.CandidateName}: {rejection.Reason}")
            .ToArray();
        return new RecoveryDecision(
            RejectCandidate,
            null,
            reasons.Length == 0 ? "No analytic recovery candidate was admissible." : string.Join(" ", reasons));
    }

    private static IReadOnlyList<JudgmentCandidate<RecoveryContext>> BuildCandidates()
    {
        // Scores descend with representational complexity so the simplest primitive that verifies wins.
        return
        [
            Candidate(AnalyticPlaneCandidate, context => context.Plane, 104d, 0),
            Candidate(AnalyticCylinderCandidate, context => context.Cylinder, 103d, 1),
            Candidate(AnalyticConeCandidate, context => context.Cone, 102d, 2),
            Candidate(AnalyticSphereCandidate, context => context.Sphere, 101d, 3),
            Candidate(AnalyticTorusCandidate, context => context.Torus, 100d, 4),
            Candidate(AnalyticEllipsoidCandidate, context => context.Ellipsoid, 99d, 5)
        ];
    }

    private static JudgmentCandidate<RecoveryContext> Candidate(
        string name,
        Func<RecoveryContext, SurfaceProbe> select,
        double score,
        int priority)
        => new(
            Name: name,
            IsAdmissible: context => select(context).IsAdmissible,
            Score: _ => score,
            RejectionReason: context => select(context).Reason,
            TieBreakerPriority: priority);

    private readonly record struct SurfaceProbe(SurfaceGeometry? Surface, double Deviation, string Reason)
    {
        public bool IsAdmissible => Surface is not null;

        public static SurfaceProbe Rejected(string reason) => new(null, double.NaN, reason);
    }

    private readonly record struct CircularSection(Point3D Center, double Radius, Direction3D Normal, Point3D Start);

    private readonly record struct RecoveryContext(
        SurfaceProbe Plane,
        SurfaceProbe Cylinder,
        SurfaceProbe Cone,
        SurfaceProbe Sphere,
        SurfaceProbe Torus,
        SurfaceProbe Ellipsoid)
    {
        public SurfaceProbe Select(string candidateName) => candidateName switch
        {
            AnalyticPlaneCandidate => Plane,
            AnalyticCylinderCandidate => Cylinder,
            AnalyticConeCandidate => Cone,
            AnalyticSphereCandidate => Sphere,
            AnalyticTorusCandidate => Torus,
            AnalyticEllipsoidCandidate => Ellipsoid,
            _ => SurfaceProbe.Rejected($"Unknown candidate '{candidateName}'.")
        };

        public static RecoveryContext Create(BSplineSurfaceWithKnots surface, double? declaredAccuracyMillimetres)
        {
            var diagonal = ControlNetDiagonal(surface);
            var exactness = double.Max(diagonal * SectionExactnessRelativeTolerance, MinimumTolerance);
            var model = ResolveModelTolerance(diagonal, declaredAccuracyMillimetres);
            var plane = surface.IsRational
                ? ProbePlane(surface, double.Min(model, exactness))
                : SurfaceProbe.Rejected("planar recovery is limited to rational source surfaces.");
            if (plane.IsAdmissible)
            {
                var skipped = SurfaceProbe.Rejected("the rational control hull is planar.");
                return new RecoveryContext(plane, skipped, skipped, skipped, skipped, skipped);
            }
            // Either parametric direction can carry the swept circle, and on a sphere or torus both do. Which one is
            // useful depends on the primitive - a torus is only recognisable from its minor sections - so every
            // family that passes the exactness gate is probed and the first primitive that verifies wins.
            var cylinder = SurfaceProbe.Rejected(NoSectionsReason);
            var cone = cylinder;
            var sphere = cylinder;
            var torus = cylinder;
            var probed = false;

            foreach (var alongU in new[] { true, false })
            {
                if (!TryExtractCircularSections(surface, alongU, exactness, out var sections, out var sectionReason))
                {
                    if (!probed)
                    {
                        var rejected = SurfaceProbe.Rejected(sectionReason);
                        cylinder = Preferred(cylinder, rejected);
                        cone = Preferred(cone, rejected);
                        sphere = Preferred(sphere, rejected);
                        torus = Preferred(torus, rejected);
                    }

                    continue;
                }

                probed = true;
                cylinder = Preferred(cylinder, ProbeCylinder(surface, sections, model));
                cone = Preferred(cone, ProbeCone(surface, sections, model));
                sphere = Preferred(sphere, ProbeSphere(surface, sections, model));
                torus = Preferred(torus, ProbeTorus(surface, sections, model));
            }

            if (surface.IsRational && !sphere.IsAdmissible)
                sphere = ProbeSphereFromPoints(surface, model);

            var ellipsoid = EllipsoidSurface.TryRecover(surface, out var recovered)
                ? new SurfaceProbe(SurfaceGeometry.FromEllipsoid(recovered), 0, "exact canonical rational ellipsoid octant control net and weights")
                : SurfaceProbe.Rejected("not an exact canonical ellipsoid octant");
            return new RecoveryContext(plane, cylinder, cone, sphere, torus, ellipsoid);
        }
    }

    /// <summary>Keeps an admissible probe, and otherwise the most recent account of why none was.</summary>
    private static SurfaceProbe Preferred(SurfaceProbe current, SurfaceProbe candidate)
        => current.IsAdmissible ? current : candidate;

    private static double ResolveModelTolerance(double diagonal, double? declaredAccuracyMillimetres)
    {
        var ceiling = double.Max(diagonal * SurfaceExactnessRelativeTolerance, MinimumTolerance);
        if (declaredAccuracyMillimetres is { } declared && double.IsFinite(declared) && declared > 0d)
        {
            return double.Min(declared, ceiling);
        }

        return ceiling;
    }

    private static double ControlNetDiagonal(BSplineSurfaceWithKnots surface)
    {
        var points = surface.ControlPoints.SelectMany(row => row).ToArray();
        if (points.Length == 0)
        {
            return 0d;
        }

        return new Vector3D(
            points.Max(point => point.X) - points.Min(point => point.X),
            points.Max(point => point.Y) - points.Min(point => point.Y),
            points.Max(point => point.Z) - points.Min(point => point.Z)).Length;
    }

    private static bool TryExtractCircularSections(
        BSplineSurfaceWithKnots surface,
        bool alongU,
        double exactness,
        out IReadOnlyList<CircularSection> sections,
        out string reason)
    {
        var found = new List<CircularSection>(SectionCount);
        sections = found;
        var label = alongU ? "u" : "v";
        var sweepStart = alongU ? surface.DomainStartU : surface.DomainStartV;
        var sweepEnd = alongU ? surface.DomainEndU : surface.DomainEndV;
        var acrossStart = alongU ? surface.DomainStartV : surface.DomainStartU;
        var acrossEnd = alongU ? surface.DomainEndV : surface.DomainEndU;
        var worst = 0d;

        for (var sectionIndex = 0; sectionIndex < SectionCount; sectionIndex++)
        {
            var across = Lerp(acrossStart, acrossEnd, sectionIndex / (double)(SectionCount - 1));
            var samples = new Point3D[SectionSampleCount];
            for (var sampleIndex = 0; sampleIndex < SectionSampleCount; sampleIndex++)
            {
                var sweep = Lerp(sweepStart, sweepEnd, sampleIndex / (double)(SectionSampleCount - 1));
                samples[sampleIndex] = alongU ? surface.Evaluate(sweep, across) : surface.Evaluate(across, sweep);
            }

            // The endpoint sections of a cone or sphere can collapse to a pole.
            if ((sectionIndex == 0 || sectionIndex == SectionCount - 1)
                && samples.All(point => (point - samples[0]).Length <= exactness))
                continue;

            if (!TryFitSectionCircle(samples, out var center, out var radius, out var normal))
            {
                reason = $"a {label} section is straight or degenerate, so the spline sweeps no circle.";
                return false;
            }

            var axis = normal.ToVector();
            foreach (var sample in samples)
            {
                var radial = RadialDistance(sample, center, axis, out var axial);
                var deviation = double.Sqrt(((radial - radius) * (radial - radius)) + (axial * axial));
                worst = double.Max(worst, deviation);
                if (deviation > exactness)
                {
                    reason = $"a {label} section departs from an exact circle by {deviation:G4} mm, above the {exactness:G4} mm exactness gate, so the spline is free-form rather than an encoded primitive.";
                    return false;
                }
            }

            if (found.Count > 0 && axis.Dot(found[0].Normal.ToVector()) < 0d)
            {
                normal = Direction3D.Create(axis * -1d);
            }

            found.Add(new CircularSection(center, radius, normal, samples[0]));
        }

        reason = found.Count < 3
            ? $"fewer than three regular {label} circles remain after excluding collapsed poles."
            : $"{label} sections are exact circles to {worst:G4} mm.";
        return found.Count >= 3;
    }

    private static SurfaceProbe ProbePlane(BSplineSurfaceWithKnots surface, double tolerance)
    {
        var u = Lerp(surface.DomainStartU, surface.DomainEndU, 0.5);
        var v = Lerp(surface.DomainStartV, surface.DomainEndV, 0.5);
        var du = surface.Evaluate(Lerp(surface.DomainStartU, surface.DomainEndU, 0.51), v)
            - surface.Evaluate(Lerp(surface.DomainStartU, surface.DomainEndU, 0.49), v);
        var dv = surface.Evaluate(u, Lerp(surface.DomainStartV, surface.DomainEndV, 0.51))
            - surface.Evaluate(u, Lerp(surface.DomainStartV, surface.DomainEndV, 0.49));
        if (!Direction3D.TryCreate(du, out var reference)
            || !Direction3D.TryCreate(du.Cross(dv), out var normal))
            return SurfaceProbe.Rejected("the planar chart has no regular interior frame.");

        var origin = surface.Evaluate(u, v);
        // Positive rational weights preserve the control hull, so this bounds the
        // whole surface, including knot spans too narrow for a uniform sample grid.
        var deviation = surface.ControlPoints.SelectMany(row => row)
            .Max(point => double.Abs((point - origin).Dot(normal.ToVector())));
        if (!(deviation <= tolerance))
            return SurfaceProbe.Rejected($"the control net is not coplanar within {tolerance:G4} mm.");
        return new SurfaceProbe(SurfaceGeometry.FromPlane(new PlaneSurface(origin, normal, reference)),
            deviation, $"plane; the control hull is within {deviation:G4} mm of the plane.");
    }

    private static SurfaceProbe ProbeCylinder(BSplineSurfaceWithKnots surface, IReadOnlyList<CircularSection> sections, double tolerance)
    {
        var radius = sections.Average(section => section.Radius);
        var spread = sections.Max(section => double.Abs(section.Radius - radius));
        if (spread > tolerance)
        {
            return SurfaceProbe.Rejected($"section radii vary by {spread:G4} mm, above the {tolerance:G4} mm model tolerance, so the sweep is not a cylinder.");
        }

        if (!TryFitSweepAxis(sections, out var axis, out var origin))
        {
            return SurfaceProbe.Rejected("section centres coincide, so the sweep has no cylinder axis.");
        }

        if (!TryPerpendicularReference(sections[0].Start - origin, axis, out var reference))
        {
            return SurfaceProbe.Rejected("first section has no usable reference direction.");
        }

        try
        {
            var geometry = SurfaceGeometry.FromCylinder(new CylinderSurface(origin, axis, radius, reference));
            return Verified(surface, geometry, tolerance, $"cylinder of radius {radius:G6} mm");
        }
        catch (ArgumentException exception)
        {
            return SurfaceProbe.Rejected($"cylinder frame is degenerate ({exception.Message}).");
        }
    }

    private static SurfaceProbe ProbeCone(BSplineSurfaceWithKnots surface, IReadOnlyList<CircularSection> sections, double tolerance)
    {
        if (!TryFitSweepAxis(sections, out var axis, out var origin))
        {
            return SurfaceProbe.Rejected("section centres coincide, so the sweep has no cone axis.");
        }

        var axials = AxialCoordinates(sections, axis, origin);
        var radii = sections.Select(section => section.Radius).ToArray();
        var (slope, radiusAtOrigin) = FitLine(axials, radii);
        if (double.Abs(slope) <= ConeMinimumRadiusSlope)
        {
            return SurfaceProbe.Rejected("sweep radius is constant, so the sweep is a cylinder rather than a cone.");
        }

        for (var index = 0; index < sections.Count; index++)
        {
            var expected = radiusAtOrigin + (slope * axials[index]);
            if (double.Abs(radii[index] - expected) > tolerance)
            {
                return SurfaceProbe.Rejected($"section radii are not linear along the axis (off by {double.Abs(radii[index] - expected):G4} mm, above {tolerance:G4} mm), so the sweep is not a cone.");
            }
        }

        // The cone axis runs from the apex towards the widening end; flipping it negates the axial coordinate, so the
        // radius at the origin is unchanged and only the sign of the slope moves.
        if (slope < 0d)
        {
            axis = Direction3D.Create(axis.ToVector() * -1d);
            slope = -slope;
        }

        if (radiusAtOrigin <= 0d)
        {
            return SurfaceProbe.Rejected("fitted radius at the axis origin is not positive, so no cone placement is defined.");
        }

        var semiAngle = double.Atan(slope);
        if (!TryPerpendicularReference(sections[0].Start - origin, axis, out var reference))
        {
            return SurfaceProbe.Rejected("first section has no usable reference direction.");
        }

        try
        {
            var geometry = SurfaceGeometry.FromCone(new ConeSurface(origin, axis, radiusAtOrigin, semiAngle, reference));
            return Verified(surface, geometry, tolerance, $"cone of semi-angle {semiAngle:G6} rad");
        }
        catch (ArgumentException exception)
        {
            return SurfaceProbe.Rejected($"cone frame is degenerate ({exception.Message}).");
        }
    }

    private static SurfaceProbe ProbeSphere(BSplineSurfaceWithKnots surface, IReadOnlyList<CircularSection> sections, double tolerance)
    {
        // Meridian sections of a sphere are concentric great circles: they share the sphere's own centre and radius,
        // and fix no axis of their own, so they are read directly rather than through a sweep.
        var centreSpread = sections.Max(section => (section.Center - sections[0].Center).Length);
        if (centreSpread <= tolerance)
        {
            var meridianRadius = sections.Average(section => section.Radius);
            var meridianSpread = sections.Max(section => double.Abs(section.Radius - meridianRadius));
            if (meridianSpread > tolerance)
            {
                return SurfaceProbe.Rejected($"concentric section radii vary by {meridianSpread:G4} mm, above the {tolerance:G4} mm model tolerance, so the sweep is not a sphere.");
            }

            return VerifySphere(surface, sections[0].Center, sections[0].Normal,
                sections[0].Start, meridianRadius, tolerance);
        }

        if (!TryFitSweepAxis(sections, out var axis, out var origin))
        {
            return SurfaceProbe.Rejected("section centres coincide, so the sweep has no sphere axis.");
        }

        // Latitude sections of a sphere satisfy (h - hCentre)^2 + r^2 = R^2, which is linear in h once expanded:
        // h^2 + r^2 = 2*hCentre*h + (R^2 - hCentre^2). Fitting that line gives the centre height and the radius.
        var axials = AxialCoordinates(sections, axis, origin);
        var squares = sections.Select((section, index) => (axials[index] * axials[index]) + (section.Radius * section.Radius)).ToArray();
        var (slope, intercept) = FitLine(axials, squares);
        var centreHeight = slope * 0.5d;
        var radiusSquared = intercept + (centreHeight * centreHeight);
        if (!(radiusSquared > 0d) || !double.IsFinite(radiusSquared))
        {
            return SurfaceProbe.Rejected("section radii do not resolve a finite sphere radius.");
        }

        var radius = double.Sqrt(radiusSquared);
        var center = origin + (axis.ToVector() * centreHeight);
        return VerifySphere(surface, center, axis, sections[0].Start, radius, tolerance);
    }

    private static SurfaceProbe ProbeTorus(BSplineSurfaceWithKnots surface, IReadOnlyList<CircularSection> sections, double tolerance)
    {
        if (sections.Count < 3)
        {
            return SurfaceProbe.Rejected("fewer than three sections, so no spine circle can be derived.");
        }

        var minorRadius = sections.Average(section => section.Radius);
        var spread = sections.Max(section => double.Abs(section.Radius - minorRadius));
        if (spread > tolerance)
        {
            return SurfaceProbe.Rejected($"minor radii vary by {spread:G4} mm, above the {tolerance:G4} mm model tolerance, so the sweep is not a torus.");
        }

        // The section centres of a torus ride its spine circle, whose plane normal is the torus axis.
        if (!TryFitSectionCircle(sections.Select(section => section.Center).ToArray(), out var center, out var majorRadius, out var axis))
        {
            return SurfaceProbe.Rejected("section centres are collinear, so they trace no spine circle.");
        }

        var axisVector = axis.ToVector();
        var angularTolerance = tolerance / double.Max(majorRadius, tolerance);
        foreach (var section in sections)
        {
            if (double.Abs(axisVector.Dot(section.Normal.ToVector())) > angularTolerance)
            {
                return SurfaceProbe.Rejected("section planes do not contain the spine axis, so the sweep is not a torus.");
            }

            var offAxis = double.Abs((center - section.Center).Dot(section.Normal.ToVector()));
            if (offAxis > tolerance)
            {
                return SurfaceProbe.Rejected($"spine centre lies {offAxis:G4} mm off a section plane, above the {tolerance:G4} mm model tolerance.");
            }
        }

        if (!Direction3D.TryCreate(sections[0].Center - center, out var reference))
        {
            return SurfaceProbe.Rejected("torus has no usable reference direction.");
        }

        try
        {
            var geometry = SurfaceGeometry.FromTorus(new TorusSurface(center, axis, majorRadius, minorRadius, reference));
            return Verified(surface, geometry, tolerance, $"torus of radii {majorRadius:G6}/{minorRadius:G6} mm");
        }
        catch (ArgumentException exception)
        {
            return SurfaceProbe.Rejected($"torus frame is degenerate ({exception.Message}).");
        }
    }

    private static SurfaceProbe ProbeSphereFromPoints(BSplineSurfaceWithKnots surface, double tolerance)
    {
        // A rational sphere need not be parameterized by coaxial latitudes or
        // concentric meridians. Use a well-spread tetrahedron from its chart.
        var points = new List<Point3D>(25);
        for (var i = 0; i < 5; i++)
        for (var j = 0; j < 5; j++)
            points.Add(surface.Evaluate(Lerp(surface.DomainStartU, surface.DomainEndU, i / 4d),
                Lerp(surface.DomainStartV, surface.DomainEndV, j / 4d)));
        var origin = points[0];
        var offsets = points.Select(point => point - origin).ToArray();
        var a = offsets.MaxBy(offset => offset.LengthSquared);
        var b = offsets.MaxBy(offset => a.Cross(offset).LengthSquared);
        var cross = a.Cross(b);
        var c = offsets.MaxBy(offset => double.Abs(cross.Dot(offset)));
        var determinant = cross.Dot(c);
        if (!(double.Abs(determinant) > 1e-8d * cross.Length * a.Length)
            || !Direction3D.TryCreate(cross, out var axis))
            return SurfaceProbe.Rejected("the samples cannot define a stable sphere.");

        var offset = (b.Cross(c) * a.LengthSquared + c.Cross(a) * b.LengthSquared + cross * c.LengthSquared)
            * (0.5d / determinant);
        var radius = offset.Length;
        if (!double.IsFinite(radius))
            return SurfaceProbe.Rejected("the sampled sphere has no finite radius.");
        return VerifySphere(surface, origin + offset, axis, origin, radius, tolerance, " fitted from the source chart");
    }

    private static SurfaceProbe VerifySphere(BSplineSurfaceWithKnots surface, Point3D center, Direction3D axis,
        Point3D referencePoint, double radius, double tolerance, string description = "")
    {
        var startU = surface.DomainStartU;
        var endU = surface.DomainEndU;
        var startV = surface.DomainStartV;
        var endV = surface.DomainEndV;
        var middleU = Lerp(startU, endU, 0.5);
        var middleV = Lerp(startV, endV, 0.5);
        var checkU = Lerp(startU, endU, 0.25);
        var checkV = Lerp(startV, endV, 0.25);
        var sides = new[]
        {
            (surface.Evaluate(startU, middleV), surface.Evaluate(startU, checkV)),
            (surface.Evaluate(endU, middleV), surface.Evaluate(endU, checkV)),
            (surface.Evaluate(middleU, startV), surface.Evaluate(checkU, startV)),
            (surface.Evaluate(middleU, endV), surface.Evaluate(checkU, endV))
        };
        foreach (var (point, other) in sides)
        {
            var radial = point - center;
            if ((point - other).Length > MinimumTolerance + radius * SectionExactnessRelativeTolerance
                || double.Abs(radial.Length - radius) > tolerance
                || !Direction3D.TryCreate(radial, out var pole)) continue;
            // Keep a collapsed source boundary at an analytic pole when the
            // source represents that boundary with a vertex loop.
            axis = pole;
            referencePoint = surface.Evaluate(middleU, middleV);
            break;
        }
        if (!(radius > 0d) || !TryPerpendicularReference(referencePoint - center, axis, out var reference))
            return SurfaceProbe.Rejected("sphere has no usable radius or reference direction.");
        return Verified(surface, SurfaceGeometry.FromSphere(new SphereSurface(center, axis, radius, reference)),
            tolerance, $"sphere of radius {radius:G6} mm{description}");
    }

    private static SurfaceProbe Verified(BSplineSurfaceWithKnots surface, SurfaceGeometry geometry, double tolerance, string description)
    {
        // After clearing the rational denominator, the quadric or torus
        // equation is polynomial on each knot span. Scale the sampling grid
        // with that degree so a narrow or high-degree span is covered too.
        var implicitDegree = geometry.Torus is not null ? 4 : 2;
        var breaksU = VerificationBreaks(surface.DomainStartU, surface.DomainEndU, surface.KnotValuesU);
        var breaksV = VerificationBreaks(surface.DomainStartV, surface.DomainEndV, surface.KnotValuesV);
        var stepsU = (long)implicitDegree * surface.DegreeU + 1;
        var stepsV = (long)implicitDegree * surface.DegreeV + 1;
        var countU = (breaksU.Length - 1) * stepsU + VerificationSamples + 1;
        var countV = (breaksV.Length - 1) * stepsV + VerificationSamples + 1;
        if (countU > MaximumVerificationSamples || countV > MaximumVerificationSamples || countU * countV > MaximumVerificationSamples)
            return SurfaceProbe.Rejected($"{description} exceeds the bounded verification grid ({countU} × {countV} samples).");

        var us = VerificationParameters(breaksU, (int)stepsU);
        var vs = VerificationParameters(breaksV, (int)stepsV);
        var deviation = 0d;
        foreach (var u in us)
        foreach (var v in vs)
        {
            var distance = DistanceTo(geometry, surface.Evaluate(u, v), tolerance);
            if (!double.IsFinite(distance))
                return SurfaceProbe.Rejected($"{description} has a non-finite or out-of-domain sampled distance.");
            deviation = double.Max(deviation, distance);
        }
        if (deviation > tolerance)
            return SurfaceProbe.Rejected($"{description} reproduces the spline only to {deviation:G4} mm, above the {tolerance:G4} mm model tolerance.");
        return new SurfaceProbe(geometry, deviation, $"{description}; reproduces the spline to {deviation:G4} mm within the {tolerance:G4} mm recovery limit.");
    }

    private static double[] VerificationBreaks(double start, double end, IReadOnlyList<double> knots)
        => [start, .. knots.Where(knot => knot > start && knot < end).Distinct(), end];

    private static double[] VerificationParameters(IReadOnlyList<double> breaks, int steps)
    {
        var parameters = new SortedSet<double>(Enumerable.Range(0, VerificationSamples)
            .Select(i => Lerp(breaks[0], breaks[^1], i / (double)(VerificationSamples - 1))));
        for (var span = 1; span < breaks.Count; span++)
        for (var i = 1; i <= steps; i++)
            parameters.Add(Lerp(breaks[span - 1], breaks[span], i / (double)steps));
        return parameters.ToArray();
    }

    private static double DistanceTo(SurfaceGeometry geometry, Point3D point, double tolerance)
    {
        switch (geometry.Kind)
        {
            case SurfaceGeometryKind.Plane when geometry.Plane is { } plane:
                return double.Abs((point - plane.Origin).Dot(plane.Normal.ToVector()));
            case SurfaceGeometryKind.Cylinder when geometry.Cylinder is { } cylinder:
                return double.Abs(RadialDistance(point, cylinder.Origin, cylinder.Axis.ToVector(), out _) - cylinder.Radius);
            case SurfaceGeometryKind.Cone when geometry.Cone is { } cone:
            {
                var radial = RadialDistance(point, cone.Apex, cone.Axis.ToVector(), out var axial);
                // Points behind the apex belong to the mirrored nappe, which is not the recovered face.
                return axial < -tolerance
                    ? double.PositiveInfinity
                    : axial < 0d ? double.Hypot(radial, axial)
                    : double.Abs((radial * double.Cos(cone.SemiAngleRadians)) - (axial * double.Sin(cone.SemiAngleRadians)));
            }
            case SurfaceGeometryKind.Sphere when geometry.Sphere is { } sphere:
                return double.Abs((point - sphere.Center).Length - sphere.Radius);
            case SurfaceGeometryKind.Torus when geometry.Torus is { } torus:
            {
                var radial = RadialDistance(point, torus.Center, torus.Axis.ToVector(), out var axial);
                var fromSpine = radial - torus.MajorRadius;
                return double.Abs(double.Sqrt((fromSpine * fromSpine) + (axial * axial)) - torus.MinorRadius);
            }
            default:
                return double.PositiveInfinity;
        }
    }

    private static double RadialDistance(Point3D point, Point3D origin, Vector3D axis, out double axial)
    {
        var delta = point - origin;
        axial = delta.Dot(axis);
        return (delta - (axis * axial)).Length;
    }

    private static bool TryFitSectionCircle(IReadOnlyList<Point3D> points,
        out Point3D center, out double radius, out Direction3D normal)
    {
        var first = points[0];
        var farthest = points.MaxBy(point => (point - first).LengthSquared);
        var span = farthest - first;
        if ((points[^1] - first).LengthSquared > span.LengthSquared * 1e-18d
            && TryCircleThroughPoints(first, points[points.Count / 2], points[^1], out center, out radius, out normal))
            return true;

        // A closed circle repeats the first point. Use the best spread in
        // the sampled section instead of attempting to fit the seam twice.
        var third = points.MaxBy(point => span.Cross(point - first).LengthSquared);
        return TryCircleThroughPoints(first, farthest, third, out center, out radius, out normal);
    }

    private static bool TryCircleThroughPoints(
        Point3D first,
        Point3D second,
        Point3D third,
        out Point3D center,
        out double radius,
        out Direction3D normal)
    {
        center = first;
        radius = 0d;
        var firstSpan = second - first;
        var secondSpan = third - first;
        var cross = firstSpan.Cross(secondSpan);
        var crossLengthSquared = cross.LengthSquared;
        if (!(crossLengthSquared > 1e-20d * firstSpan.LengthSquared * secondSpan.LengthSquared)
            || !double.IsFinite(crossLengthSquared) || !Direction3D.TryCreate(cross, out normal))
        {
            normal = default;
            return false;
        }

        var offset = ((secondSpan * firstSpan.LengthSquared) - (firstSpan * secondSpan.LengthSquared)).Cross(cross)
            * (1d / (2d * crossLengthSquared));
        center = first + offset;
        radius = offset.Length;
        return double.IsFinite(radius) && radius > 0d;
    }

    /// <summary>
    /// Fits the sweep axis through the section centres by least squares. Taking only the first and last centre makes
    /// the axis hostage to two samples' approximation error, which on a vendor cylinder was enough to push a true
    /// primitive past the file's own declared accuracy.
    /// </summary>
    private static bool TryFitSweepAxis(IReadOnlyList<CircularSection> sections, out Direction3D axis, out Point3D origin)
    {
        axis = default;
        origin = new Point3D(
            sections.Average(section => section.Center.X),
            sections.Average(section => section.Center.Y),
            sections.Average(section => section.Center.Z));

        double xx = 0d, xy = 0d, xz = 0d, yy = 0d, yz = 0d, zz = 0d;
        foreach (var section in sections)
        {
            var delta = section.Center - origin;
            xx += delta.X * delta.X;
            xy += delta.X * delta.Y;
            xz += delta.X * delta.Z;
            yy += delta.Y * delta.Y;
            yz += delta.Y * delta.Z;
            zz += delta.Z * delta.Z;
        }

        var seed = sections[^1].Center - sections[0].Center;
        if (!Direction3D.TryCreate(seed, out var seeded))
        {
            return false;
        }

        var vector = seeded.ToVector();
        for (var iteration = 0; iteration < AxisFitIterations; iteration++)
        {
            var next = new Vector3D(
                (xx * vector.X) + (xy * vector.Y) + (xz * vector.Z),
                (xy * vector.X) + (yy * vector.Y) + (yz * vector.Z),
                (xz * vector.X) + (yz * vector.Y) + (zz * vector.Z));
            if (!(next.LengthSquared > 0d) || !double.IsFinite(next.LengthSquared))
            {
                break;
            }

            vector = next * (1d / next.Length);
        }

        if (vector.Dot(seed) < 0d)
        {
            vector *= -1d;
        }

        return Direction3D.TryCreate(vector, out axis);
    }

    private static double[] AxialCoordinates(IReadOnlyList<CircularSection> sections, Direction3D axis, Point3D origin)
    {
        var axisVector = axis.ToVector();
        return sections.Select(section => (section.Center - origin).Dot(axisVector)).ToArray();
    }

    private static (double Slope, double Intercept) FitLine(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        var meanX = xs.Average();
        var meanY = ys.Average();
        var sxx = 0d;
        var sxy = 0d;
        for (var index = 0; index < xs.Count; index++)
        {
            var dx = xs[index] - meanX;
            sxx += dx * dx;
            sxy += dx * (ys[index] - meanY);
        }

        if (!(sxx > 0d))
        {
            return (0d, meanY);
        }

        var slope = sxy / sxx;
        return (slope, meanY - (slope * meanX));
    }

    private static bool TryPerpendicularReference(Vector3D candidate, Direction3D axis, out Direction3D reference)
    {
        var axisVector = axis.ToVector();
        return Direction3D.TryCreate(candidate - (axisVector * candidate.Dot(axisVector)), out reference);
    }

    private static double Lerp(double start, double end, double fraction) => start + ((end - start) * fraction);
}
