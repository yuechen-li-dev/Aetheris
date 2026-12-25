using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>How the inside of a flat face is meshed (<see cref="FlatFaceCells"/>).</summary>
public enum FlatFaceMeshing
{
    /// <summary>Long triangles from outline to outline: the fewest.</summary>
    Outline,
    /// <summary>Coarse graded cells, for looking at.</summary>
    Display,
    /// <summary>Fine graded cells, mostly quads, for STL, OBJ and USD.</summary>
    MeshFile,
}

public sealed record DisplayTessellationOptions(
    double AngularToleranceRadians,
    double ChordTolerance,
    int MinimumSegments,
    int MaximumSegments)
{
    /// <summary>A mesh for people to look at: cylinders and cones as quad bands on their edges' own samples, and faces
    /// made to meet along shared edges (<see cref="DisplayEdgeConformer"/>). Off for analyses that read each face's
    /// mesh as samples of its surface and are calibrated against the per-face meshing.</summary>
    public bool Presentation { get; init; }

    /// <summary>What fills a flat face. The viewport and mesh files want different things of it, so each states its own;
    /// an analysis that only reads points off the mesh leaves it at the outline. Needs <see cref="Presentation"/>.</summary>
    public FlatFaceMeshing FlatFaces { get; init; }

    /// <summary>A mesh read only for the volume it encloses (an orientation's sign): a face whose trim is its whole
    /// parameter rectangle is sampled by its surface's turning, not by the samples its edges were cut with, since no
    /// neighbour has to meet it.</summary>
    public bool VolumeOnly { get; init; }

    /// <summary>The segment minimum and maximum hold per quarter turn of an arc, not per curve: an arc is sampled as
    /// densely whether one face carries it or four quarter faces do. Volume checks use this so a seamed cylinder is
    /// measured as closely as the same wall in quarters.</summary>
    public bool SegmentsPerQuarterTurn { get; init; }

    // An edge shared by the cap and wall has one sample budget. Bound its sagitta to
    // roughly 1/8 px on a 2000 px fitted view. Do not refine unrelated spline grids,
    // analysis meshes or caller-specified tolerances along with the circular outlines.
    internal double? FittedCircleError { get; init; }

    internal static int FittedArcSegments(double radius, double sweep, double error)
    {
        // Stable for very shallow arcs. Cap the turning angle on small bores too.
        var step = double.Min(double.Pi / 32, 4 * double.Asin(double.Sqrt(double.Min(1, error / (2 * radius)))));
        return (int)double.Ceiling(double.Min(1024, double.Abs(sweep) / step) - 1e-10);
    }

    internal (int Minimum, int Maximum) SegmentBounds(double angleSpan)
    {
        if (!SegmentsPerQuarterTurn) return (MinimumSegments, MaximumSegments);
        var quarters = System.Math.Max(1, (int)double.Ceiling(System.Math.Abs(angleSpan) / (double.Pi / 2d) - 1e-9));
        return (MinimumSegments * quarters, MaximumSegments * quarters);
    }

    public static DisplayTessellationOptions Default { get; } = new(
        AngularToleranceRadians: double.Pi / 12d,
        ChordTolerance: 0.05d,
        MinimumSegments: 12,
        MaximumSegments: 256);

    /// <summary>Automatic static viewport quality for a fitted model, independent of STEP and mesh-export budgets.</summary>
    public static DisplayTessellationOptions ForViewport(BrepBody body)
    {
        var points = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? (Math.Point3D?)p : null)
            .Where(p => p.HasValue).Select(p => p!.Value)
            .Concat(body.Geometry.Surfaces.SelectMany(s => s.Value.BSplineSurfaceWithKnots?.ControlPoints
                .SelectMany(row => row) ?? []))
            .Concat(body.Geometry.Curves.SelectMany(c => c.Value.BSpline3?.ControlPoints ?? []))
            .ToArray();
        if (points.Length < 2) return Default with { Presentation = true, FlatFaces = FlatFaceMeshing.Display };
        var diagonal = new Math.Vector3D(points.Max(p => p.X) - points.Min(p => p.X),
            points.Max(p => p.Y) - points.Min(p => p.Y), points.Max(p => p.Z) - points.Min(p => p.Z)).Length;
        if (!(diagonal > 0d) || !double.IsFinite(diagonal)) return Default with { Presentation = true, FlatFaces = FlatFaceMeshing.Display };
        // Detail follows size: the chord tolerance is a fraction of the part, so a large bore gets many columns and a
        // small hole few, while the angular limit keeps any arc from looking polygonal under smooth shading.
        // Planar caps and cylindrical/conical bands consume the same edge samples.
        // Keep the existing body-wide budget when a doubly curved or spline chart
        // can impose its own boundary lattice. Refining one side can break closure.
        var sharedBands = body.Geometry.Surfaces.All(s =>
            s.Value.Plane is not null || s.Value.Cylinder is not null || s.Value.Cone is not null);
        return Default with
        {
            Presentation = true, FlatFaces = FlatFaceMeshing.Display, AngularToleranceRadians = double.Pi / 16d,
            ChordTolerance = double.Clamp(diagonal / 600d, .005d, .25d),
            FittedCircleError = sharedBands ? diagonal / 16000d : null, MinimumSegments = 8, MaximumSegments = 1024
        };
    }

    /// <summary>For a mesh file: curves as closely sampled as the viewport's, flat faces in cells made to be used.</summary>
    public static DisplayTessellationOptions ForMeshFile(BrepBody body) => ForViewport(body) with { FlatFaces = FlatFaceMeshing.MeshFile };

    /// <summary>One presentation mesh per authored assembly definition, shared by
    /// the interactive viewer and its GLB export. Short arcs pay only for their sweep.</summary>
    public static DisplayTessellationOptions ForAssembly(BrepBody body)
    {
        var fit = ForViewport(body);
        return fit with
        {
            ChordTolerance = double.Clamp(fit.ChordTolerance / 10, .005, .01),
            AngularToleranceRadians = double.Pi / 36,
            MinimumSegments = 2
        };
    }

    public static KernelResult<DisplayTessellationOptions> Create(
        double angularToleranceRadians,
        double chordTolerance,
        int minimumSegments = 8,
        int maximumSegments = 256)
    {
        var diagnostics = Validate(angularToleranceRadians, chordTolerance, minimumSegments, maximumSegments);
        if (diagnostics.Count > 0)
        {
            return KernelResult<DisplayTessellationOptions>.Failure(diagnostics);
        }

        return KernelResult<DisplayTessellationOptions>.Success(new DisplayTessellationOptions(
            angularToleranceRadians,
            chordTolerance,
            minimumSegments,
            maximumSegments));
    }

    public IReadOnlyList<KernelDiagnostic> Validate()
        => Validate(AngularToleranceRadians, ChordTolerance, MinimumSegments, MaximumSegments);

    private static List<KernelDiagnostic> Validate(
        double angularToleranceRadians,
        double chordTolerance,
        int minimumSegments,
        int maximumSegments)
    {
        var diagnostics = new List<KernelDiagnostic>();

        if (!double.IsFinite(angularToleranceRadians) || angularToleranceRadians <= 0d)
        {
            diagnostics.Add(CreateInvalidOptionDiagnostic("AngularToleranceRadians must be finite and greater than zero."));
        }

        if (!double.IsFinite(chordTolerance) || chordTolerance <= 0d)
        {
            diagnostics.Add(CreateInvalidOptionDiagnostic("ChordTolerance must be finite and greater than zero."));
        }

        if (minimumSegments <= 0)
        {
            diagnostics.Add(CreateInvalidOptionDiagnostic("MinimumSegments must be greater than zero."));
        }

        if (maximumSegments <= 0)
        {
            diagnostics.Add(CreateInvalidOptionDiagnostic("MaximumSegments must be greater than zero."));
        }

        if (minimumSegments > 0 && maximumSegments > 0 && minimumSegments > maximumSegments)
        {
            diagnostics.Add(CreateInvalidOptionDiagnostic("MinimumSegments must be less than or equal to MaximumSegments."));
        }

        return diagnostics;
    }

    private static KernelDiagnostic CreateInvalidOptionDiagnostic(string message)
        => new(KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error, message);
}
