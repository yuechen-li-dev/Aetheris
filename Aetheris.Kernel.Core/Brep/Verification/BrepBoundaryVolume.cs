using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Verification;

/// <summary>One face's share of a solid's mass properties, from its boundary: its share of the volume
/// (<c>⅓ ∬ x·n dA</c>, with the face's normal), its area, its share of the volume's first moment
/// (<c>¼ ∬ x (x·n) dA</c>), the (u, v) area its loops bound (signed by the direction they run in), and an estimate
/// of the quadrature's error in the volume share.</summary>
public readonly record struct BrepFaceBoundaryTerm(FaceId Face, double Share, double Area, Vector3D Moment, double ParameterArea, double ErrorEstimate)
{
    /// <summary>The face's region was read from the direction its loops run (a closed surface, a pole closure).</summary>
    public bool ReadsLoopDirection { get; init; }

    /// <summary>On an open surface, the face's loops run clockwise about its normal: the region is still the one they
    /// bound, but the body's loops do not follow the convention that closed surfaces are read by.</summary>
    public bool AgainstLoops { get; init; }
}

/// <summary>A solid's volume, surface area and centroid from its exact boundary, and an estimate of the error.</summary>
public readonly record struct BrepBoundaryMassProperties(double Volume, double Area, Point3D Centroid, double ErrorEstimate);

/// <summary>
/// Mass properties of a solid from its exact boundary, by the divergence theorem: <c>V = ⅓ ∮ x·n dA</c> and
/// <c>∫ x dV = ¼ ∮ x (x·n) dA</c>. On a face, <c>n dA = (S_u × S_v) du dv</c>, and by Green's theorem the integral over
/// the trimmed region is a line integral round the face's loops, <c>−∮ H du</c> with <c>H(u, v) = ∫ f dv</c>, taken
/// through the loops' pcurves. No mesh and no inside/outside query is involved: the error is the quadrature's, a
/// small multiple of machine precision on analytic surfaces and on polynomial B-splines, which are integrated by
/// rules exact on each knot span; and the trims', where a pcurve only follows its edge to a tolerance.
/// </summary>
/// <remarks>
/// Planar openings are subtracted regardless of their winding. Elsewhere a face's loops run with its region on
/// their left about its normal. Periodic parameters are unwrapped along each
/// loop; a loop through a pole jumps along the pole's line, and that jump is part of it. A loop that winds once round
/// a periodic direction is closed by a pole on the region's side (a sphere's, a cone's apex) or by another winding
/// loop; loops running clockwise about the region on a closed surface (a sphere, a torus) bound the rest of it.
/// Anything else is unavailable, never guessed.
/// </remarks>
public static class BrepBoundaryVolume
{
    private const double TwoPi = 2d * double.Pi;

    /// <summary>Why a body whose open faces' loops run against their normals cannot have a closed surface's face read.</summary>
    public const string LoopConventionReason =
        "the body's loops do not all run round their faces' normals, so which side of a loop on a closed surface is the face cannot be read";

    /// <summary>Whether faces on this surface have a boundary-integral evaluator.</summary>
    public static bool CanIntegrate(SurfaceGeometry surface) => FaceSurface.Create(surface) is not null;

    /// <summary>The volume, area and centroid of the faces as a closed boundary, or the reason they are unavailable.</summary>
    public static bool TryEvaluate(BrepBody body, IEnumerable<FaceId> faces, out BrepBoundaryMassProperties properties, out string? reason)
    {
        properties = default;
        double volume = 0d, area = 0d, error = 0d;
        var moment = new Vector3D(0d, 0d, 0d);
        bool reads = false, against = false;
        foreach (var faceId in faces)
        {
            if (!TryFaceTerm(body, faceId, out var term, out reason)) return false;
            volume += term.Share; area += term.Area; moment += term.Moment; error += term.ErrorEstimate;
            reads |= term.ReadsLoopDirection; against |= term.AgainstLoops;
        }
        if (reads && against) { reason = LoopConventionReason; return false; }
        reason = null;
        var centroid = volume != 0d ? new Point3D(moment.X / volume, moment.Y / volume, moment.Z / volume) : default;
        properties = new(volume, area, centroid, error);
        return true;
    }

    /// <summary>A solid's signed volume from its faces' terms.</summary>
    public static bool TryVolume(BrepBody body, IEnumerable<FaceId> faces, out double volume, out double error, out string? reason)
    {
        var ok = TryEvaluate(body, faces, out var properties, out reason);
        volume = properties.Volume; error = properties.ErrorEstimate;
        return ok;
    }

    /// <summary>The boundary term of one face as its binding orients it.</summary>
    public static bool TryFaceTerm(BrepBody body, FaceId faceId, out BrepFaceBoundaryTerm term, out string? reason)
    {
        if (!body.Bindings.TryGetFaceBinding(faceId, out var binding)) { term = default; reason = "no face binding"; return false; }
        return TryFaceTerm(body, faceId, binding.Orientation.IsAlignedWithSurface, out term, out reason);
    }

    /// <summary>
    /// The boundary term of one face taken as running with (or against) its surface. On an open surface the region is
    /// the one its loops bound, whichever way they run; on a closed surface, and where a pole closes a winding loop,
    /// it is the side the loops keep to their left about the face's normal, and the term says it was read so.
    /// </summary>
    public static bool TryFaceTerm(BrepBody body, FaceId faceId, bool alignedWithSurface, out BrepFaceBoundaryTerm term, out string? reason)
        => TryFaceTerm(body, faceId, alignedWithSurface, FullPrecision, out term, out reason);

    internal const double FullPrecision = 1e-10d;

    /// <summary>The same, with panels refined until they agree to <paramref name="precision"/>: a caller that needs
    /// only a sign asks for less. The error estimate reports what was reached.</summary>
    internal static bool TryFaceTerm(BrepBody body, FaceId faceId, bool alignedWithSurface, double precision,
        out BrepFaceBoundaryTerm term, out string? reason)
        => TryFaceTerm(body, faceId, alignedWithSurface, precision, out term, out reason, out _, orientationSign: false);

    internal static bool TryFaceTerm(BrepBody body, FaceId faceId, bool alignedWithSurface, double precision,
        out BrepFaceBoundaryTerm term, out string? reason, out bool reachedQuadrature, bool orientationSign)
    {
        // Setup and loop closure failures cannot change with the integration tolerance.
        reachedQuadrature = false;
        term = default;
        reason = null;
        if (!body.TryGetFaceSurfaceGeometry(faceId, out var surface) || surface is null) { reason = "no surface"; return false; }
        if (FaceSurface.Create(surface) is not { } field) { reason = $"{surface.Kind} has no boundary-integral evaluator"; return false; }
        var sense = alignedWithSurface ? 1d : -1d;
        var face = body.Topology.GetFace(faceId);
        var loops = new List<List<Piece>>();
        foreach (var loopId in face.LoopIds)
        {
            var loop = body.Topology.GetLoop(loopId);
            if (loop.Kind == LoopKind.Vertex) continue;
            var pieces = new List<Piece>();
            foreach (var coedgeId in loop.CoedgeIds)
            {
                var coedge = body.Topology.GetCoedge(coedgeId);
                if (!body.Bindings.TryGetEdgeBinding(coedge.EdgeId, out var edge) || edge.TrimInterval is not { } interval)
                { reason = $"coedge {coedgeId.Value} has no bounded edge"; return false; }
                if (!body.Bindings.TryGetPcurveBinding(coedgeId, out var pcurve) || pcurve.FaceId != faceId)
                { reason = $"coedge {coedgeId.Value} has no pcurve on face {faceId.Value}"; return false; }
                // The coedge runs against its curve when its use of the edge and the edge's own sense disagree.
                var vertices = body.Topology.GetEdge(coedge.EdgeId);
                pieces.Add(new Piece(pcurve.Pcurve, interval, pcurve.SameSense, coedge.IsReversed ^ !edge.OrientedEdgeSense)
                {
                    StartVertex = coedge.IsReversed ? vertices.EndVertexId : vertices.StartVertexId,
                    EndVertex = coedge.IsReversed ? vertices.StartVertexId : vertices.EndVertexId,
                    Qualification = pcurve.Qualification,
                });
            }
            if (pieces.Count > 0) loops.Add(pieces);
        }

        if (loops.Count == 0)
        {
            // A closed surface with no edges (a whole sphere): its whole parameter domain.
            if (field.WholeDomain is not { } domain) { reason = "face has no boundary to integrate"; return false; }
            var whole = field.Rectangle(domain);
            term = Term(faceId, whole, sense, (domain.U1 - domain.U0) * (domain.V1 - domain.V0), 1e-12 * double.Abs(whole.V));
            return true;
        }

        // Unwrap each loop: every piece continues from where the last one ended, moved by whole periods. Where a
        // loop passes through a pole its trace jumps along the pole's line; that jump is a straight piece of it.
        var windings = new List<(double U, double V)>();
        for (var l = 0; l < loops.Count; l++)
        {
            var unwrapped = new List<Piece>();
            Piece? previous = null;
            SurfaceParameterPoint? previousEnd = null;
            foreach (var piece in loops[l])
            {
                var start = piece.At(piece.From);
                if (previousEnd is { } end)
                {
                    if (field.PeriodU > 0) piece.ShiftU = Nearest(end.U - start.U, field.PeriodU);
                    if (field.PeriodV > 0) piece.ShiftV = Nearest(end.V - start.V, field.PeriodV);
                    var shifted = piece.Uv(piece.From);
                    if (!Joins(end, shifted))
                    {
                        if (!TryJoin(body, surface, field, previous!, piece, end, shifted, unwrapped))
                        { reason = $"loop does not join in (u, v) between pieces ({end.U:G6},{end.V:G6}) → ({shifted.U:G6},{shifted.V:G6})"; return false; }
                    }
                }
                unwrapped.Add(piece);
                previous = piece;
                previousEnd = piece.Uv(piece.To);
            }
            var first = unwrapped[0].Uv(unwrapped[0].From);
            var last = previousEnd!.Value;
            var wu = field.PeriodU > 0 ? Nearest(last.U - first.U, field.PeriodU) : 0d;
            var wv = field.PeriodV > 0 ? Nearest(last.V - first.V, field.PeriodV) : 0d;
            var closing = new SurfaceParameterPoint(first.U + wu, first.V + wv);
            if (!Joins(last, closing) && !TryJoin(body, surface, field, previous!, unwrapped[0], last, closing, unwrapped))
            { reason = "loop does not close in (u, v)"; return false; }
            if (wu != 0 && wv != 0) { reason = "loop winds round both directions"; return false; }
            windings.Add((wu, wv));
            loops[l] = unwrapped;
        }

        // For periodic surfaces use u (∮ G dv) when a loop winds round v, otherwise v (−∮ H du), where a winding round
        // u is closed by du = 0 on the seam.
        var alongU = windings.Any(w => w.V != 0d);
        // Both Green primitives are valid on a nonperiodic spline patch. On a thread
        // the V direction can cross hundreds of knot spans at every trim sample.
        // Put that dimension outside for the cheap sign pass. Keep the standard
        // primitive for the independent precision retry and published mass properties.
        if (orientationSign && precision > FullPrecision && surface.BSplineSurfaceWithKnots is { UClosed: false, VClosed: false }
            && field.KnotsU is { } u && field.KnotsV is { } v && v.Count - 1 > 4 * (u.Count - 1))
            alongU = true;
        if (alongU && windings.Any(w => w.U != 0d)) { reason = "loops wind round both directions"; return false; }
        var open = alongU ? windings.Sum(w => w.V) : windings.Sum(w => w.U);
        double reference;
        if (open != 0d)
        {
            // One winding left open: closed by the pole on the region's side, where the inner integral starts, so the
            // closing run along the pole adds nothing. Left of a loop winding up u is the high pole; a face against
            // its surface keeps the other side.
            if (alongU || field.Poles is not { } poles) { reason = "a winding loop leaves the region open and no pole closes it"; return false; }
            reference = (open > 0d) == alignedWithSurface ? poles.High : poles.Low;
        }
        else
        {
            var p = loops[0][0].Uv(loops[0][0].From);
            reference = alongU ? p.U : p.V;
        }

        reachedQuadrature = true;
        // The face's scale: what a share of ∮ x·n dA can be, against which a near-empty panel is converged.
        var scale = 1d;
        foreach (var piece in loops.SelectMany(l => l))
            foreach (var t in new[] { piece.From, piece.To, 0.5d * (piece.From + piece.To) })
            {
                var uv = piece.Uv(t);
                var (point, su, sv) = field.Jet(uv.U, uv.V);
                scale = double.Max(scale, point.Length * su.Cross(sv).Length);
            }
        var floor = 0.1d * precision * scale;
        var integral = Sample.Zero;
        var error = 0d;
        // On a plane the largest loop encloses the face, as in STEP orientation recovery. An opening
        // can run the same way as that outline. Keep the outline's winding for AgainstLoops, but subtract
        // each opening's area, flux and moments. Periodic bands still need their loops taken together.
        var planar = surface.Kind == SurfaceGeometryKind.Plane && loops.Count > 1 ? new Sample[loops.Count] : null;
        for (var i = 0; i < loops.Count; i++)
        {
            foreach (var piece in loops[i])
            {
                var (value, e) = Line(field, piece, alongU, reference, floor, precision);
                if (planar is null) integral += value;
                else planar[i] += value;
                error += e;
            }
        }
        if (planar is not null)
        {
            var outer = 0;
            for (var i = 1; i < planar.Length; i++)
                if (double.Abs(planar[i].P) > double.Abs(planar[outer].P)) outer = i;
            integral = planar[outer];
            for (var i = 0; i < planar.Length; i++)
            {
                if (i == outer) continue;
                integral += double.Sign(planar[i].P) == double.Sign(planar[outer].P) ? planar[i] * -1d : planar[i];
            }
            if (integral.P * planar[outer].P <= 0d)
            { reason = "planar openings leave no positive face area"; return false; }
        }

        // On a closed surface, in (u, v) the loops run counter-clockwise round the region when the face runs with its
        // surface; the other way round, they bound the rest of it.
        if (field.ClosedDomain is { } closed)
        {
            if (sense * integral.P > 0d)
                term = Term(faceId, integral, sense, integral.P, error, sameRegion: true) with { ReadsLoopDirection = true };
            else
            {
                var rest = field.Rectangle(closed);
                var whole = integral + rest * sense;
                term = Term(faceId, whole, sense, whole.P, error + 1e-12 * double.Abs(rest.V), sameRegion: true) with { ReadsLoopDirection = true };
            }
            return true;
        }
        // On an open surface the loops bound one region whichever way they run: in the surface's orientation it is the
        // loops' integral turned by the direction they run.
        term = Term(faceId, integral * double.Sign(integral.P), sense, integral.P, error)
            with { ReadsLoopDirection = open != 0d, AgainstLoops = sense * integral.P < 0d };
        return true;
    }

    /// <summary>A face's term from the integral over its region in (u, v) (with its normal running as the surface's when
    /// <paramref name="sameRegion"/> is false, or already turned by the loops' direction when true).</summary>
    private static BrepFaceBoundaryTerm Term(FaceId face, Sample region, double sense, double parameterArea, double error, bool sameRegion = false)
    {
        // The loops' integral already carries the face's sense (they run round the region about its normal); a
        // region integral in the surface's own orientation needs the face's sense applied.
        var signed = sameRegion ? region : region * sense;
        // Area has no direction: the region's (u, v) orientation is the loops', so its sign follows theirs.
        var area = double.Abs(region.A);
        return new(face, signed.V / 3d, area, new Vector3D(signed.X, signed.Y, signed.Z) * 0.25d, parameterArea, error / 3d);
    }

    private static double Nearest(double value, double period) => double.Round(value / period) * period;

    private static bool Joins(SurfaceParameterPoint a, SurfaceParameterPoint b)
        => double.Abs(a.U - b.U) <= 1e-6 * double.Max(1d, double.Abs(a.U)) && double.Abs(a.V - b.V) <= 1e-6 * double.Max(1d, double.Abs(a.V));

    private static bool TryJoin(BrepBody body, SurfaceGeometry surface, FaceSurface field, Piece from, Piece to,
        SurfaceParameterPoint a, SurfaceParameterPoint b, List<Piece> loop)
    {
        if (field.SamePolePoint(a, b))
        {
            loop.Add(Piece.Straight(a, b));
            return true;
        }

        if (from.EndVertex != to.StartVertex || !body.TryGetVertexPoint(from.EndVertex, out var vertex))
            return false;

        if (surface.BSplineSurfaceWithKnots is { } spline && TryCollapsedBoundary(spline, vertex, a, b, out var boundary))
        {
            var aOnBoundary = boundary.U ? a with { U = boundary.Value } : a with { V = boundary.Value };
            var bOnBoundary = boundary.U ? b with { U = boundary.Value } : b with { V = boundary.Value };
            if (a != aOnBoundary) loop.Add(Piece.Straight(a, aOnBoundary));
            loop.Add(Piece.Straight(aOnBoundary, bOnBoundary));
            if (b != bOnBoundary) loop.Add(Piece.Straight(bOnBoundary, b));
            return true;
        }

        if (from.Qualification is not { } first || to.Qualification is not { } second) return false;

        // This connector is only for nanometre-scale rounding at a common vertex. For these
        // supports the lifted length of the straight UV segment is known in model units.
        var du = a.U - b.U;
        var dv = a.V - b.V;
        var length = surface.Kind switch
        {
            SurfaceGeometryKind.Plane => double.Hypot(du, dv),
            SurfaceGeometryKind.Cylinder when surface.Cylinder is { } cylinder => double.Hypot(cylinder.Radius * du, dv),
            _ => double.PositiveInfinity,
        };
        const double roundingMillimetres = 1e-5;
        var limit = double.Min(roundingMillimetres,
            double.Min(first.QualificationToleranceMillimetres, second.QualificationToleranceMillimetres));
        if (length > limit || BrepPcurveValidator.Evaluate(surface, a) is not { } pa || BrepPcurveValidator.Evaluate(surface, b) is not { } pb
            || (pa - vertex).Length > limit || (pb - vertex).Length > limit)
            return false;

        loop.Add(Piece.Straight(a, b));
        return true;
    }

    private static bool TryCollapsedBoundary(BSplineSurfaceWithKnots spline, Point3D vertex, SurfaceParameterPoint a,
        SurfaceParameterPoint b, out (bool U, double Value) boundary)
    {
        // On a clamped boundary, equal control points collapse the whole isocurve to
        // one vertex, also for positive rational weights. UV endpoints may differ by
        // a full domain span even though the face has no 3D edge there.
        const double vertexRoundoff = 1e-9;
        bool Meets(Point3D p) => (p - vertex).Length <= vertexRoundoff;

        static bool At(double x, double y, double end, double span) =>
            double.Abs(x - end) <= 1e-8 * span && double.Abs(y - end) <= 1e-8 * span;
        var uSpan = spline.DomainEndU - spline.DomainStartU;
        var vSpan = spline.DomainEndV - spline.DomainStartV;
        if (At(a.U, b.U, spline.DomainStartU, uSpan) && spline.KnotMultiplicitiesU[0] > spline.DegreeU
            && spline.ControlPoints[0].All(Meets))
            boundary = (true, spline.DomainStartU);
        else if (At(a.U, b.U, spline.DomainEndU, uSpan) && spline.KnotMultiplicitiesU[^1] > spline.DegreeU
            && spline.ControlPoints[^1].All(Meets))
            boundary = (true, spline.DomainEndU);
        else if (At(a.V, b.V, spline.DomainStartV, vSpan) && spline.KnotMultiplicitiesV[0] > spline.DegreeV
            && spline.ControlPoints.All(row => Meets(row[0])))
            boundary = (false, spline.DomainStartV);
        else if (At(a.V, b.V, spline.DomainEndV, vSpan) && spline.KnotMultiplicitiesV[^1] > spline.DegreeV
            && spline.ControlPoints.All(row => Meets(row[^1])))
            boundary = (false, spline.DomainEndV);
        else
        {
            boundary = default;
            return false;
        }

        return (spline.Evaluate(a.U, a.V) - vertex).Length <= 1e-6
            && (spline.Evaluate(b.U, b.V) - vertex).Length <= 1e-6;
    }

    /// <summary>The integrands carried together: volume <c>x·n</c>, area <c>|n|</c>, first moment <c>x (x·n)</c>, and the
    /// (u, v) area that orients the region.</summary>
    private readonly record struct Sample(double V, double A, double X, double Y, double Z, double P)
    {
        public static readonly Sample Zero = new(0, 0, 0, 0, 0, 0);
        public static Sample operator +(Sample a, Sample b) => new(a.V + b.V, a.A + b.A, a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.P + b.P);
        public static Sample operator -(Sample a, Sample b) => new(a.V - b.V, a.A - b.A, a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.P - b.P);
        public static Sample operator *(Sample a, double k) => new(a.V * k, a.A * k, a.X * k, a.Y * k, a.Z * k, a.P * k);
    }

    private sealed class Piece(PcurveGeometry pcurve, ParameterInterval interval, bool sameSense, bool reversed)
    {
        /// <summary>A straight run in (u, v), parameterised over [0, 1].</summary>
        public static Piece Straight(SurfaceParameterPoint from, SurfaceParameterPoint to)
            => new(PcurveGeometry.Line(new(0d, 1d), from, to), new(0d, 1d), true, false);

        public VertexId StartVertex { get; init; }
        public VertexId EndVertex { get; init; }
        public PcurveQualification? Qualification { get; init; }

        public double ShiftU;
        public double ShiftV;
        public double From => reversed ? interval.End : interval.Start;
        public double To => reversed ? interval.Start : interval.End;
        public SurfaceParameterPoint At(double t) => pcurve.Evaluate(sameSense ? t : interval.End - (t - interval.Start));
        public SurfaceParameterPoint Uv(double t) { var p = At(t); return new(p.U + ShiftU, p.V + ShiftV); }
        public bool IsLine => pcurve.Kind == PcurveGeometryKind.Line && pcurve.Points.Count == 2;

        /// <summary>A polyline trace's vertices, in the piece's own parameter from <see cref="From"/> to
        /// <see cref="To"/>: (u, v) runs straight between them.</summary>
        public IReadOnlyList<double>? Vertices()
        {
            if (pcurve.Kind != PcurveGeometryKind.Polyline || pcurve.PolynomialCurve is not null || pcurve.Points.Count < 3) return null;
            var n = pcurve.Points.Count;
            var domain = pcurve.Domain;
            var result = new double[n];
            for (var k = 0; k < n; k++)
            {
                var q = domain.Start + (domain.End - domain.Start) * k / (n - 1d);
                result[k] = sameSense ? q : interval.End - (q - interval.Start);
            }
            if (double.Abs(result[0] - From) > double.Abs(result[^1] - From)) Array.Reverse(result);
            return result;
        }

        public (double DU, double DV) Rate(double t)
        {
            var span = interval.End - interval.Start;
            var sign = sameSense ? 1d : -1d;
            if (IsLine)
                return (sign * (pcurve.Points[1].U - pcurve.Points[0].U) / span, sign * (pcurve.Points[1].V - pcurve.Points[0].V) / span);
            if (pcurve.Kind is PcurveGeometryKind.Ellipse or PcurveGeometryKind.Circle && pcurve.PolynomialCurve is null)
            {
                // Its angle is the parameter itself: (c + a cos θ + b sin θ)' = −a sin θ + b cos θ.
                var angle = sameSense ? t : interval.End - (t - interval.Start);
                var (c, s) = (double.Cos(angle), double.Sin(angle));
                if (pcurve.Kind == PcurveGeometryKind.Circle)
                    return (sign * -pcurve.Points[1].U * s, sign * pcurve.Points[1].V * c);
                return (sign * (-pcurve.Points[1].U * s + pcurve.Points[2].U * c), sign * (-pcurve.Points[1].V * s + pcurve.Points[2].V * c));
            }
            var h = 1e-6d * double.Abs(span);
            var lo = double.Max(double.Min(interval.Start, interval.End), t - h);
            var hi = double.Min(double.Max(interval.Start, interval.End), t + h);
            var a = At(lo); var b = At(hi);
            return ((b.U - a.U) / (hi - lo), (b.V - a.V) / (hi - lo));
        }
    }

    /// <summary>One piece's share of the loop integrals: Gauss rules exact on a polynomial spline's knot spans, three
    /// points on each straight segment of a polyline trace, adaptive Gauss–Kronrod otherwise.</summary>
    private static (Sample Value, double Error) Line(FaceSurface field, Piece piece, bool alongU, double reference, double floor, double precision)
    {
        Sample Integrand(double t)
        {
            var uv = piece.Uv(t);
            var (du, dv) = piece.Rate(t);
            // ∮ G dv, G along u from the reference; or −∮ H du, H along v.
            if (alongU)
            {
                var g = field.Inner(uv.U, reference, uv.V, alongU: true);
                return (g with { P = uv.U - reference }) * dv;
            }
            var h = field.Inner(uv.V, reference, uv.U, alongU: false);
            return (h with { P = uv.V - reference }) * -du;
        }

        var total = Sample.Zero;
        if (piece.Vertices() is { } vertices)
        {
            for (var k = 1; k < vertices.Count; k++) total += Quadrature.Gauss3(Integrand, vertices[k - 1], vertices[k]);
            return (total, floor);
        }

        // Panels: a straight trace on a spline is cut where it crosses the spline's knots, where the integrand's form
        // changes; any other trace starts from four panels and is refined.
        var cuts = new List<double> { piece.From, piece.To };
        if (piece.IsLine)
        {
            var p = piece.Uv(piece.From); var q = piece.Uv(piece.To);
            void Cross(IReadOnlyList<double>? knots, double a0, double a1)
            {
                if (knots is null || a0 == a1) return;
                foreach (var k in knots)
                    if (k > double.Min(a0, a1) && k < double.Max(a0, a1)) cuts.Add(piece.From + (piece.To - piece.From) * (k - a0) / (a1 - a0));
            }
            Cross(field.KnotsU, p.U, q.U); Cross(field.KnotsV, p.V, q.V);
        }
        else for (var k = 1; k < 4; k++) cuts.Add(piece.From + (piece.To - piece.From) * k / 4d);
        var ordered = (piece.To >= piece.From ? cuts.Order() : cuts.OrderDescending()).ToArray();

        if (piece.IsLine && field.PolynomialDegrees is { } degrees && cuts.Count > 2)
        {
            // Straight across a polynomial spline's knot span the volume integrand is a polynomial: Gauss with enough
            // points is exact there and needs no refinement.
            var p = piece.Uv(piece.From); var q = piece.Uv(piece.To);
            var degree = (p.U != q.U ? degrees.U : 0) + (p.V != q.V ? degrees.V : 0);
            // Exact for the volume and moments; area's integrand is a square root, a few points more keep it close.
            var n = int.Min(16, 2 * degree + 3);
            for (var k = 0; k + 1 < ordered.Length; k++)
                if (ordered[k + 1] != ordered[k]) total += Quadrature.Legendre(Integrand, ordered[k], ordered[k + 1], n);
            return (total, floor);
        }

        var error = 0d;
        var stack = new Stack<(double A, double B, int Depth)>();
        for (var k = ordered.Length - 2; k >= 0; k--)
            if (ordered[k + 1] != ordered[k]) stack.Push((ordered[k], ordered[k + 1], 0));
        while (stack.Count > 0)
        {
            var (a, b, depth) = stack.Pop();
            var (kronrod, gauss) = Quadrature.Kronrod(Integrand, a, b);
            var difference = double.Max(double.Abs(kronrod.V - gauss.V), double.Abs(kronrod.A - gauss.A));
            var size = double.Max(double.Abs(kronrod.V), double.Abs(kronrod.A));
            // Converged when the Gauss and Kronrod estimates agree to the asked precision of the panel, or, for a panel whose share
            // is near nothing, of the face's own scale.
            if (depth < 10 && difference > double.Max(precision * size, floor * double.Abs(b - a) / double.Abs(piece.To - piece.From)))
            {
                var m = 0.5d * (a + b);
                stack.Push((m, b, depth + 1)); stack.Push((a, m, depth + 1));
                continue;
            }
            total += kronrod; error += double.Abs(kronrod.V - gauss.V);
        }
        return (total, error);
    }

    /// <summary>A surface as the boundary integral reads it: points and both first derivatives, its periods, its
    /// poles, and how to split an inner integral into panels the quadrature is exact or nearly so on.</summary>
    private sealed class FaceSurface
    {
        private readonly Func<double, double, (Vector3D S, Vector3D Su, Vector3D Sv)> _jet;
        private readonly Func<double, double, bool, IEnumerable<double>> _breaks;
        private readonly Func<bool, int> _nodes;

        private FaceSurface(Func<double, double, (Vector3D, Vector3D, Vector3D)> jet, double periodU, double periodV,
            (double Low, double High)? poles, (double U0, double U1, double V0, double V1)? wholeDomain,
            Func<double, double, bool, IEnumerable<double>> breaks, Func<bool, int> nodes,
            (double U0, double U1, double V0, double V1)? closedDomain = null,
            IReadOnlyList<double>? knotsU = null, IReadOnlyList<double>? knotsV = null)
        {
            _jet = jet; PeriodU = periodU; PeriodV = periodV; Poles = poles; WholeDomain = wholeDomain; _breaks = breaks;
            _nodes = nodes; ClosedDomain = closedDomain ?? wholeDomain; KnotsU = knotsU; KnotsV = knotsV;
        }

        public double PeriodU { get; }
        public double PeriodV { get; }
        public (double Low, double High)? Poles { get; }

        /// <summary>The domain of a surface whose one face covers all of it (a whole sphere).</summary>
        public (double U0, double U1, double V0, double V1)? WholeDomain { get; }

        /// <summary>The whole of a surface that closes on itself (a sphere, a torus), over which a region's complement
        /// is taken.</summary>
        public (double U0, double U1, double V0, double V1)? ClosedDomain { get; }

        /// <summary>A spline's distinct knots, where its form changes along each parameter.</summary>
        public IReadOnlyList<double>? KnotsU { get; }
        public IReadOnlyList<double>? KnotsV { get; }

        /// <summary>A polynomial (not rational) spline's degrees, where Gauss rules can be exact.</summary>
        public (int U, int V)? PolynomialDegrees { get; init; }

        public static FaceSurface? Create(SurfaceGeometry surface)
        {
            const double HalfPi = double.Pi / 2d;
            switch (surface.Kind)
            {
                case SurfaceGeometryKind.Plane when surface.Plane is { } plane:
                {
                    var o = V(plane.Evaluate(0, 0)); var du = V(plane.Evaluate(1, 0)) - o; var dv = V(plane.Evaluate(0, 1)) - o;
                    return Exact((u, v) => (o + du * u + dv * v, du, dv), 0d, 0d, null, null, angularU: false, angularV: false);
                }
                case SurfaceGeometryKind.Cylinder when surface.Cylinder is { } c:
                {
                    var o = V(c.Origin); var a = c.Axis.ToVector(); var x = c.XAxis.ToVector() * c.Radius; var y = c.YAxis.ToVector() * c.Radius;
                    return Exact((u, v) => { var (cu, su) = (double.Cos(u), double.Sin(u)); return (o + a * v + x * cu + y * su, y * cu - x * su, a); },
                        TwoPi, 0d, null, null, angularU: true, angularV: false);
                }
                case SurfaceGeometryKind.Cone when surface.Cone is { } cone:
                {
                    var o = V(cone.Apex); var a = cone.Axis.ToVector(); var t = double.Tan(cone.SemiAngleRadians);
                    var x = cone.SampledXAxisOrFrame().ToVector(); var y = a.Cross(x);
                    return Exact((u, v) =>
                    {
                        var (cu, su) = (double.Cos(u), double.Sin(u)); var radial = x * cu + y * su;
                        return (o + a * v + radial * (v * t), (y * cu - x * su) * (v * t), a + radial * t);
                    }, TwoPi, 0d, (0d, 0d), null, angularU: true, angularV: false);
                }
                case SurfaceGeometryKind.Sphere when surface.Sphere is { } sphere:
                {
                    var o = V(sphere.Center); var a = sphere.Axis.ToVector() * sphere.Radius;
                    var x = sphere.XAxis.ToVector() * sphere.Radius; var y = sphere.YAxis.ToVector() * sphere.Radius;
                    return Exact((u, v) =>
                    {
                        var (cu, su, cv, sv) = (double.Cos(u), double.Sin(u), double.Cos(v), double.Sin(v)); var d = x * cu + y * su;
                        return (o + d * cv + a * sv, (y * cu - x * su) * cv, a * cv - d * sv);
                    }, TwoPi, 0d, (-HalfPi, HalfPi), (0d, TwoPi, -HalfPi, HalfPi), angularU: true, angularV: true);
                }
                case SurfaceGeometryKind.Ellipsoid when surface.Ellipsoid is { } e:
                {
                    var o = V(e.Center); var x = e.XAxis.ToVector() * e.RadiusX; var y = e.YAxis.ToVector() * e.RadiusY; var a = e.Axis.ToVector() * e.RadiusZ;
                    return Exact((u, v) =>
                    {
                        var (cu, su, cv, sv) = (double.Cos(u), double.Sin(u), double.Cos(v), double.Sin(v)); var d = x * cu + y * su;
                        return (o + d * cv + a * sv, (y * cu - x * su) * cv, a * cv - d * sv);
                    }, TwoPi, 0d, (-HalfPi, HalfPi), (0d, TwoPi, -HalfPi, HalfPi), angularU: true, angularV: true);
                }
                case SurfaceGeometryKind.Torus when surface.Torus is { } torus:
                {
                    var o = V(torus.Center); var a = torus.Axis.ToVector(); var x = torus.XAxis.ToVector(); var y = torus.YAxis.ToVector();
                    var big = torus.MajorRadius; var small = torus.MinorRadius;
                    return Exact((u, v) =>
                    {
                        var (cu, su, cv, sv) = (double.Cos(u), double.Sin(u), double.Cos(v), double.Sin(v)); var d = x * cu + y * su;
                        var reach = big + small * cv;
                        return (o + d * reach + a * (small * sv), (y * cu - x * su) * reach, a * (small * cv) - d * (small * sv));
                    }, TwoPi, TwoPi, null, null, angularU: true, angularV: true, closed: (0d, TwoPi, 0d, TwoPi));
                }
                case SurfaceGeometryKind.LinearExtrusion:
                    return Differenced(surface);
                case SurfaceGeometryKind.SurfaceOfRevolution when surface.SurfaceOfRevolution is { } revolution:
                    return Revolved(revolution);
                case SurfaceGeometryKind.BSplineSurfaceWithKnots when surface.BSplineSurfaceWithKnots is { } spline:
                    return Spline(spline);
                default:
                    return null;
            }
        }

        private static FaceSurface? Revolved(SurfaceOfRevolutionSurface revolution)
        {
            var directrix = revolution.Directrix;
            Func<double, Vector3D>? derivative = directrix.Kind switch
            {
                CurveGeometryKind.Line3 => _ => directrix.Line3!.Value.Direction.ToVector(),
                CurveGeometryKind.Circle3 => t =>
                {
                    var c = directrix.Circle3!.Value;
                    return (c.YAxis.ToVector() * double.Cos(t) - c.XAxis.ToVector() * double.Sin(t)) * c.Radius;
                },
                CurveGeometryKind.Ellipse3 => t =>
                {
                    var e = directrix.Ellipse3!.Value;
                    return e.YAxis.ToVector() * (e.MinorRadius * double.Cos(t)) - e.XAxis.ToVector() * (e.MajorRadius * double.Sin(t));
                },
                CurveGeometryKind.Hyperbola3 => directrix.Hyperbola3!.Value.FirstDerivative,
                CurveGeometryKind.BSpline3 => directrix.BSpline3!.Value.EvaluateTangent,
                _ => null,
            };
            if (derivative is null) return null;

            var axis = revolution.AxisDirection.ToVector();
            var origin = V(revolution.AxisOrigin);
            var knots = directrix.BSpline3?.KnotValues;
            (Vector3D, Vector3D, Vector3D) Jet(double u, double v)
            {
                var profilePoint = BrepPcurveValidator.Evaluate(directrix, v)!.Value;
                var offset = revolution.Rotate(profilePoint - revolution.AxisOrigin, u);
                return (origin + offset, axis.Cross(offset), revolution.Rotate(derivative(v), u));
            }

            IEnumerable<double> Breaks(double from, double to, bool alongU)
            {
                if (!alongU && knots is not null)
                    return knots.Where(k => k > double.Min(from, to) && k < double.Max(from, to));
                return AngularBreaks(from, to, alongU || directrix.Kind != CurveGeometryKind.Line3);
            }

            return new FaceSurface(Jet, TwoPi, 0d, null, null, Breaks, alongU => alongU ? 8 : 16, knotsV: knots);
        }

        private static Vector3D V(Point3D p) => new(p.X, p.Y, p.Z);

        // An eighth of a turn per panel on an angle (8 points); a ruling's integrand is a low-degree polynomial in
        // it (2 points, one panel).
        private static FaceSurface Exact(Func<double, double, (Vector3D, Vector3D, Vector3D)> jet, double periodU, double periodV,
            (double, double)? poles, (double, double, double, double)? whole, bool angularU, bool angularV, (double, double, double, double)? closed = null)
            => new(jet, periodU, periodV, poles, whole, (from, to, alongU) => AngularBreaks(from, to, alongU ? angularU : angularV),
                alongU => (alongU ? angularU : angularV) ? 8 : 3, closed);

        private static IEnumerable<double> AngularBreaks(double from, double to, bool angular)
        {
            var count = angular ? (int)double.Ceiling(double.Abs(to - from) / (double.Pi / 8d)) : 1;
            for (var k = 1; k < count; k++) yield return from + (to - from) * k / count;
        }

        /// <summary>A linear extrusion: smooth in its directrix's parameter except at the directrix's own knots,
        /// straight along the extrusion; derivatives by a fourth-order central difference.</summary>
        private static FaceSurface? Differenced(SurfaceGeometry surface)
        {
            if (BrepPcurveValidator.Evaluate(surface, new(0d, 0d)) is null) return null;
            Vector3D P(double u, double v) { var p = BrepPcurveValidator.Evaluate(surface, new(u, v))!.Value; return new(p.X, p.Y, p.Z); }
            (Vector3D, Vector3D, Vector3D) Jet(double u, double v)
            {
                const double h = 1e-4d;
                var hu = h * double.Max(1d, double.Abs(u));
                var su = (P(u - 2 * hu, v) - P(u + 2 * hu, v) + (P(u + hu, v) - P(u - hu, v)) * 8d) * (1d / (12d * hu));
                return (P(u, v), su, P(u, v + 1d) - P(u, v));
            }
            return new FaceSurface(Jet, 0d, 0d, null, null, (_, _, _) => [], _ => 3);
        }

        private static FaceSurface Spline(BSplineSurfaceWithKnots spline)
        {
            var field = new SplineField(spline);
            // x (x·n) is of degree under 4p in each parameter on a knot span: Gauss with 2p + 1 points is exact; area's
            // integrand is a square root, and four points more keep it close.
            int Nodes(bool alongU) => int.Min(16, 2 * (alongU ? spline.DegreeU : spline.DegreeV) + 5);
            return new FaceSurface(field.Jet, 0d, 0d, null, null, field.Breaks, Nodes, null, field.UniqueU, field.UniqueV)
            {
                PolynomialDegrees = spline.Weights is null ? (spline.DegreeU, spline.DegreeV) : null,
                InnerOverride = (to, from, fixedValue, alongU) => field.Inner(to, from, fixedValue, alongU, Nodes(alongU)),
            };
        }

        /// <summary>
        /// A B-spline surface held in flat arrays (homogeneous control points, full and distinct knots). An inner
        /// integral holds one parameter fixed: the fixed parameter's basis is the same at every point of it, so the
        /// net is first collapsed to the iso-curve there and its derivative across, and each point is then a curve's
        /// evaluation, not the surface's.
        /// </summary>
        private sealed class SplineField
        {
            private readonly double[] _ku, _kv;
            private readonly int _pu, _pv, _nu, _nv;
            private readonly double[] _x, _y, _z, _w;
            private readonly double _u0, _u1, _v0, _v1;

            public SplineField(BSplineSurfaceWithKnots spline)
            {
                _ku = spline.FullKnotsU.ToArray(); _kv = spline.FullKnotsV.ToArray();
                _pu = spline.DegreeU; _pv = spline.DegreeV;
                _nu = spline.ControlPoints.Count; _nv = spline.ControlPoints[0].Count;
                _x = new double[_nu * _nv]; _y = new double[_nu * _nv]; _z = new double[_nu * _nv]; _w = new double[_nu * _nv];
                for (var i = 0; i < _nu; i++)
                    for (var j = 0; j < _nv; j++)
                    {
                        var p = spline.ControlPoints[i][j];
                        var c = spline.Weights is null ? 1d : spline.Weights[i][j];
                        var k = i * _nv + j;
                        _x[k] = p.X * c; _y[k] = p.Y * c; _z[k] = p.Z * c; _w[k] = c;
                    }
                _u0 = spline.DomainStartU; _u1 = spline.DomainEndU; _v0 = spline.DomainStartV; _v1 = spline.DomainEndV;
                UniqueU = _ku.Distinct().ToArray(); UniqueV = _kv.Distinct().ToArray();
            }

            public double[] UniqueU { get; }
            public double[] UniqueV { get; }

            public (Vector3D, Vector3D, Vector3D) Jet(double u, double v)
            {
                u = double.Clamp(u, _u0, _u1); v = double.Clamp(v, _v0, _v1);
                var iu = Span(_ku, _pu, u); var iv = Span(_kv, _pv, v);
                Span<double> nu = stackalloc double[_pu + 1]; Span<double> du = stackalloc double[_pu + 1];
                Span<double> nv = stackalloc double[_pv + 1]; Span<double> dv = stackalloc double[_pv + 1];
                Basis(_ku, _pu, iu, u, nu, du); Basis(_kv, _pv, iv, v, nv, dv);
                Span<double> h = stackalloc double[12];
                h.Clear();
                for (var i = 0; i <= _pu; i++)
                {
                    var row = (iu - _pu + i) * _nv + iv - _pv;
                    for (var j = 0; j <= _pv; j++)
                    {
                        var k = row + j;
                        Accumulate(h, 0, nu[i] * nv[j], k);
                        Accumulate(h, 4, du[i] * nv[j], k);
                        Accumulate(h, 8, nu[i] * dv[j], k);
                    }
                }
                return Quotient(h);
            }

            private void Accumulate(Span<double> h, int at, double c, int k)
            {
                h[at] += c * _x[k]; h[at + 1] += c * _y[k]; h[at + 2] += c * _z[k]; h[at + 3] += c * _w[k];
            }

            /// <summary>Point and both derivatives from homogeneous sums: A, A_u, A_v in slots 0, 4 and 8, each with its
            /// weight in the fourth place.</summary>
            private static (Vector3D, Vector3D, Vector3D) Quotient(ReadOnlySpan<double> h)
            {
                var inverse = 1d / h[3];
                var s = new Vector3D(h[0] * inverse, h[1] * inverse, h[2] * inverse);
                var su = new Vector3D((h[4] - s.X * h[7]) * inverse, (h[5] - s.Y * h[7]) * inverse, (h[6] - s.Z * h[7]) * inverse);
                var sv = new Vector3D((h[8] - s.X * h[11]) * inverse, (h[9] - s.Y * h[11]) * inverse, (h[10] - s.Z * h[11]) * inverse);
                return (s, su, sv);
            }

            public IEnumerable<double> Breaks(double from, double to, bool alongU) => Interior(alongU ? UniqueU : UniqueV, from, to);

            /// <summary>The distinct knots strictly between two parameters, in the order from the first to the second.</summary>
            private static IEnumerable<double> Interior(double[] knots, double from, double to)
            {
                var lo = double.Min(from, to); var hi = double.Max(from, to);
                var first = Array.BinarySearch(knots, lo); first = first < 0 ? ~first : first + 1;
                var last = Array.BinarySearch(knots, hi); last = last < 0 ? ~last - 1 : last - 1;
                if (from <= to) for (var k = first; k <= last; k++) yield return knots[k];
                else for (var k = last; k >= first; k--) yield return knots[k];
            }

            // Adjacent trim samples integrate from the same reference across
            // many identical knot intervals. Cache the quadrature basis only,
            // never an evaluated point or a derivative of the moving iso-curve.
            private readonly record struct Panel(int Span, double[] Values, double[] Derivatives);
            private Dictionary<(bool AlongU, double From, double To, int Nodes), Panel[]>? _panels;

            /// <summary>The integrands along one parameter, the other fixed: the iso-curve and the derivative across it
            /// are collapsed from the net once, then Gauss–Legendre runs on each knot span along it.</summary>
            public Sample Inner(double to, double from, double fixedValue, bool alongU, int nodes)
            {
                if (to == from) return Sample.Zero;
                var (fixedKnots, fixedDegree, varyKnots, varyDegree, varyCount) = alongU
                    ? (_kv, _pv, _ku, _pu, _nu) : (_ku, _pu, _kv, _pv, _nv);
                var fixedAt = alongU ? double.Clamp(fixedValue, _v0, _v1) : double.Clamp(fixedValue, _u0, _u1);
                var span = Span(fixedKnots, fixedDegree, fixedAt);
                Span<double> nf = stackalloc double[fixedDegree + 1]; Span<double> df = stackalloc double[fixedDegree + 1];
                Basis(fixedKnots, fixedDegree, span, fixedAt, nf, df);
                // Only the controls along the varying parameter whose spans the integral crosses.
                var (low, high) = alongU ? (_u0, _u1) : (_v0, _v1);
                var firstSpan = Span(varyKnots, varyDegree, double.Clamp(double.Min(from, to), low, high));
                var lastSpan = Span(varyKnots, varyDegree, double.Clamp(double.Max(from, to), low, high));
                var firstControl = firstSpan - varyDegree;
                var count = lastSpan - firstControl + 1;
                // Iso-curve C and derivative across it D, homogeneous: eight numbers per control.
                Span<double> curve = count <= 64 ? stackalloc double[count * 8] : new double[count * 8];
                curve.Clear();
                for (var m = 0; m < count; m++)
                    for (var f = 0; f <= fixedDegree; f++)
                    {
                        var fixedIndex = span - fixedDegree + f;
                        var vary = firstControl + m;
                        var k = alongU ? vary * _nv + fixedIndex : fixedIndex * _nv + vary;
                        var at = m * 8;
                        curve[at] += nf[f] * _x[k]; curve[at + 1] += nf[f] * _y[k]; curve[at + 2] += nf[f] * _z[k]; curve[at + 3] += nf[f] * _w[k];
                        curve[at + 4] += df[f] * _x[k]; curve[at + 5] += df[f] * _y[k]; curve[at + 6] += df[f] * _z[k]; curve[at + 7] += df[f] * _w[k];
                    }
                var (gaussNodes, gaussWeights) = Quadrature.Gauss(nodes);
                Span<double> nb = stackalloc double[varyDegree + 1]; Span<double> db = stackalloc double[varyDegree + 1];
                Span<double> h = stackalloc double[12];
                var sum = Sample.Zero;
                var a = from;
                foreach (var b in Interior(alongU ? UniqueU : UniqueV, from, to).Append(to))
                {
                    var half = 0.5d * (b - a); var mid = 0.5d * (a + b);
                    // Only cache intervals ending at an interior knot. The
                    // final partial interval can be different for every sample.
                    Panel[]? panel = null;
                    if (b != to)
                    {
                        _panels ??= [];
                        var key = (alongU, a, b, nodes);
                        if (!_panels.TryGetValue(key, out panel) && _panels.Count < 256)
                            _panels[key] = panel = new Panel[gaussNodes.Length];
                    }
                    for (var g = 0; g < gaussNodes.Length; g++)
                    {
                        int vs;
                        if (panel is not null && panel[g].Values is not null)
                        {
                            vs = panel[g].Span;
                            panel[g].Values.CopyTo(nb);
                            panel[g].Derivatives.CopyTo(db);
                        }
                        else
                        {
                            var t = double.Clamp(mid + half * gaussNodes[g], low, high);
                            vs = Span(varyKnots, varyDegree, t);
                            Basis(varyKnots, varyDegree, vs, t, nb, db);
                            if (panel is not null) panel[g] = new(vs, nb.ToArray(), db.ToArray());
                        }
                        h.Clear();
                        for (var j = 0; j <= varyDegree; j++)
                        {
                            var at = (vs - varyDegree + j - firstControl) * 8;
                            for (var c = 0; c < 4; c++)
                            {
                                var along = db[j] * curve[at + c];
                                var across = nb[j] * curve[at + 4 + c];
                                h[c] += nb[j] * curve[at + c];
                                // Slot 4 holds the derivative in u, slot 8 the derivative in v.
                                if (alongU) { h[4 + c] += along; h[8 + c] += across; }
                                else { h[4 + c] += across; h[8 + c] += along; }
                            }
                        }
                        var (point, su, sv) = Quotient(h);
                        sum += FormOf(point, su, sv) * (gaussWeights[g] * half);
                    }
                    a = b;
                }
                return sum;
            }
        }

        private static int Span(double[] knots, int degree, double t)
        {
            var n = knots.Length - degree - 2;
            if (t >= knots[n + 1]) return n;
            int lo = degree, hi = n + 1;
            while (hi - lo > 1) { var mid = (lo + hi) / 2; if (t < knots[mid]) hi = mid; else lo = mid; }
            return lo;
        }

        /// <summary>The nonzero basis functions at t and their first derivatives: N'_{i,p} = p (N_{i,p−1}/(u_{i+p}−u_i)
        /// − N_{i+1,p−1}/(u_{i+p+1}−u_{i+1})), from the degree p−1 functions.</summary>
        private static void Basis(double[] knots, int p, int span, double t, Span<double> n, Span<double> d)
        {
            Span<double> left = stackalloc double[p + 1]; Span<double> right = stackalloc double[p + 1];
            Span<double> m = stackalloc double[p];
            n[0] = 1d;
            for (var j = 1; j <= p; j++)
            {
                if (j == p) n[..p].CopyTo(m);
                left[j] = t - knots[span + 1 - j]; right[j] = knots[span + j] - t;
                var saved = 0d;
                for (var r = 0; r < j; r++)
                {
                    var temp = n[r] / (right[r + 1] + left[j - r]);
                    n[r] = saved + right[r + 1] * temp;
                    saved = left[j - r] * temp;
                }
                n[j] = saved;
            }
            // m holds N_{span−p+1+r, p−1}, r = 0 … p−1.
            for (var r = 0; r <= p; r++)
            {
                var value = 0d;
                var lowerSpan = knots[span + r] - knots[span - p + r];
                var upperSpan = knots[span + r + 1] - knots[span - p + r + 1];
                if (r > 0 && lowerSpan > 0d) value += m[r - 1] / lowerSpan;
                if (r < p && upperSpan > 0d) value -= m[r] / upperSpan;
                d[r] = p * value;
            }
        }

        /// <summary>The integrands along one parameter from <paramref name="from"/> to <paramref name="to"/>, the other
        /// held at <paramref name="fixedValue"/>; Gauss–Legendre on panels split where the surface's form changes.</summary>
        /// <summary>A surface's own inner integral (a spline's, along its iso-curves), in place of the generic one.</summary>
        public Func<double, double, double, bool, Sample>? InnerOverride { get; init; }

        public Sample Inner(double to, double from, double fixedValue, bool alongU)
        {
            if (InnerOverride is { } inner) return inner(to, from, fixedValue, alongU);
            if (to == from) return Sample.Zero;
            var sum = Sample.Zero;
            var a = from;
            foreach (var b in _breaks(from, to, alongU).Append(to))
            {
                sum += Quadrature.Legendre(s => Form(alongU ? s : fixedValue, alongU ? fixedValue : s), a, b, _nodes(alongU));
                a = b;
            }
            return sum;
        }

        /// <summary>∬ over a whole parameter rectangle, in the surface's own orientation.</summary>
        public Sample Rectangle((double U0, double U1, double V0, double V1) domain)
        {
            var value = Sample.Zero;
            var a = domain.U0;
            foreach (var b in _breaks(domain.U0, domain.U1, true).Append(domain.U1))
            {
                value += Quadrature.Legendre(u => Inner(domain.V1, domain.V0, u, alongU: false), a, b, 16);
                a = b;
            }
            return value with { P = (domain.U1 - domain.U0) * (domain.V1 - domain.V0) };
        }

        public (Vector3D S, Vector3D Su, Vector3D Sv) Jet(double u, double v) => _jet(u, v);

        /// <summary>Whether two parameter points are one point of a pole (a line of the parameters the surface
        /// collapses to one point).</summary>
        public bool SamePolePoint(SurfaceParameterPoint a, SurfaceParameterPoint b)
        {
            if (Poles is not { } poles) return false;
            bool AtPole(double v) => double.Abs(v - poles.Low) <= 1e-7 || double.Abs(v - poles.High) <= 1e-7;
            return AtPole(a.V) && AtPole(b.V) && double.Abs(a.V - b.V) <= 1e-7;
        }

        private Sample Form(double u, double v)
        {
            var (s, su, sv) = _jet(u, v);
            return FormOf(s, su, sv);
        }

        private static Sample FormOf(Vector3D s, Vector3D su, Vector3D sv)
        {
            var n = su.Cross(sv);
            var f = s.Dot(n);
            return new(f, n.Length, s.X * f, s.Y * f, s.Z * f, 0d);
        }
    }

    private static class Quadrature
    {
        private static readonly (double[] Nodes, double[] Weights)[] Legendres = Enumerable.Range(0, 17).Select(Rule).ToArray();

        // Gauss–Kronrod 7–15 on [−1, 1].
        private static readonly double[] KronrodNodes =
        [
            0.991455371120812639206854697526329, 0.949107912342758524526189684047851, 0.864864423359769072789712788640926,
            0.741531185599394439863864773280788, 0.586087235467691130294144845693013, 0.405845151377397166906606412076961,
            0.207784955007898467600689403773245, 0d,
        ];
        private static readonly double[] KronrodWeights =
        [
            0.022935322010529224963732008058970, 0.063092092629978553290700663189204, 0.104790010322250183839876322541518,
            0.140653259715525918745189590510238, 0.169004726639267902826583426598550, 0.190350578064785409913256402421014,
            0.204432940075298892414161999234649, 0.209482141084727828012999174891714,
        ];
        private static readonly double[] GaussWeights =
        [
            0.129484966168869693270611432679082, 0.279705391489276667901467771423780, 0.381830050505118944950369775488975,
            0.417959183673469387755102040816327,
        ];

        /// <summary>n-point Gauss–Legendre, by Newton's method on Pn.</summary>
        private static (double[] Nodes, double[] Weights) Rule(int n)
        {
            var nodes = new double[n]; var weights = new double[n];
            for (var i = 0; i < n; i++)
            {
                var x = double.Cos(double.Pi * (i + 0.75d) / (n + 0.5d));
                double dp = 1;
                for (var it = 0; it < 100; it++)
                {
                    double p0 = 1, p1 = x;
                    for (var k = 2; k <= n; k++) { var pk = ((2 * k - 1) * x * p1 - (k - 1) * p0) / k; p0 = p1; p1 = pk; }
                    dp = n * (x * p1 - p0) / (x * x - 1);
                    var dx = p1 / dp; x -= dx;
                    if (double.Abs(dx) < 1e-16) break;
                }
                nodes[i] = x; weights[i] = 2d / ((1 - x * x) * dp * dp);
            }
            return (nodes, weights);
        }

        public static (double[] Nodes, double[] Weights) Gauss(int n) => Legendres[int.Clamp(n, 1, 16)];

        public static Sample Legendre(Func<double, Sample> f, double a, double b, int n)
        {
            var (nodes, weights) = Legendres[int.Clamp(n, 1, 16)];
            var half = 0.5d * (b - a); var mid = 0.5d * (a + b);
            var sum = Sample.Zero;
            for (var i = 0; i < nodes.Length; i++) sum += f(mid + half * nodes[i]) * weights[i];
            return sum * half;
        }

        public static Sample Gauss3(Func<double, Sample> f, double a, double b)
        {
            var half = 0.5d * (b - a); var mid = 0.5d * (a + b);
            const double x = 0.774596669241483377035853079956480; // √(3/5)
            return ((f(mid - half * x) + f(mid + half * x)) * (5d / 9d) + f(mid) * (8d / 9d)) * half;
        }

        /// <summary>Kronrod and Gauss estimates of ∫ f.</summary>
        public static (Sample Kronrod, Sample Gauss) Kronrod(Func<double, Sample> f, double a, double b)
        {
            var half = 0.5d * (b - a); var mid = 0.5d * (a + b);
            var c = f(mid);
            var k = c * KronrodWeights[7];
            var g = c * GaussWeights[3];
            for (var i = 0; i < 7; i++)
            {
                var pair = f(mid - half * KronrodNodes[i]) + f(mid + half * KronrodNodes[i]);
                k += pair * KronrodWeights[i];
                if (i % 2 == 1) g += pair * GaussWeights[i / 2];
            }
            return (k * half, g * half);
        }
    }
}
