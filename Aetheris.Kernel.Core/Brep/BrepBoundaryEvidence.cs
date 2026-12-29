using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep;

/// <summary>Boundary measurements on the current geometry. The source declaration and
/// the caller's validation budget are independent of the measured residuals.</summary>
public sealed class BrepBoundaryEvidence
{
    private const double Noise = 1e-6;
    private readonly Dictionary<(CurveGeometryId Curve, VertexId Vertex, double Parameter), double> retained = new();

    private BrepBoundaryEvidence() { }

    public double? SourceDistanceAccuracyMillimetres { get; private init; }
    public double ValidationToleranceMillimetres { get; private init; }
    public double MaximumEndpointGapMillimetres { get; private set; }
    public double MaximumLiftDeviationMillimetres { get; private init; }
    public int UniformSamplesPerCoedge { get; private init; }
    public int? WorstLiftCoedge { get; private init; }
    public int UnmeasuredEdges { get; private set; }
    public int EdgesBeyondDeclaration { get; private set; }
    public double MaximumRetainedAllowanceMillimetres { get; private set; }
    public bool IsRevision { get; private init; }

    // Only preflight with explicit measured-gap permission consults this table.
    internal double Allowance(CurveGeometryId curve, VertexId vertex, double parameter) =>
        retained.GetValueOrDefault((curve, vertex, parameter));

    internal HashSet<VertexId> DisplacedVertices { get; } = [];

    internal double ExportFloor
    {
        get
        {
            var observed = double.Max(MaximumEndpointGapMillimetres, MaximumLiftDeviationMillimetres);
            return double.Max(SourceDistanceAccuracyMillimetres ?? 0, observed > Noise ? observed : 0);
        }
    }

    internal static BrepBoundaryEvidence Measure(BrepBody body, double? declared, double tolerance,
        BrepPcurveEvidence trims, BrepBody? predecessor = null)
    {
        var evidence = new BrepBoundaryEvidence
        {
            SourceDistanceAccuracyMillimetres = declared,
            ValidationToleranceMillimetres = tolerance,
            MaximumLiftDeviationMillimetres = trims.MaximumReconstructionDeviation,
            UniformSamplesPerCoedge = trims.UniformSamplesPerCoedge,
            WorstLiftCoedge = trims.WorstLiftCoedge?.Value,
            IsRevision = predecessor is not null
        };
        foreach (var edge in body.Topology.Edges)
        {
            if (!body.Bindings.TryGetEdgeBinding(edge.Id, out var binding)
                || binding.TrimInterval is not { } trim
                || !body.Geometry.TryGetCurve(binding.CurveGeometryId, out var curve) || curve is null
                || !body.TryGetVertexPoint(edge.StartVertexId, out var start)
                || !body.TryGetVertexPoint(edge.EndVertexId, out var end)
                || BrepExportPreflight.Evaluate(curve, trim.Start) is not { } a
                || BrepExportPreflight.Evaluate(curve, trim.End) is not { } b)
            {
                evidence.UnmeasuredEdges++;
                continue;
            }
            var first = binding.OrientedEdgeSense ? edge.StartVertexId : edge.EndVertexId;
            var last = binding.OrientedEdgeSense ? edge.EndVertexId : edge.StartVertexId;
            if (!binding.OrientedEdgeSense) (start, end) = (end, start);
            var low = (a - start).Length;
            var high = (b - end).Length;
            var worst = double.Max(low, high);
            if (!double.IsFinite(worst))
            {
                evidence.UnmeasuredEdges++;
                continue;
            }
            evidence.MaximumEndpointGapMillimetres = double.Max(evidence.MaximumEndpointGapMillimetres, worst);
            if (worst > double.Max(Noise, declared ?? 0)) evidence.EdgesBeyondDeclaration++;
            Record(first, trim.Start, low);
            Record(last, trim.End, high);

            // A split may rename an edge. Only the original curve, parameter and
            // stationary vertex can retain permission. A new cut end starts clean.
            void Record(VertexId vertex, double parameter, double gap)
            {
                if (gap <= Noise) return;
                evidence.DisplacedVertices.Add(vertex);
                if (gap > BrepPcurveRecovery.TolerantGapFloorMillimetres) return;
                var id = binding.CurveGeometryId;
                if (predecessor is not null &&
                    (predecessor.BoundaryEvidence is not { } prior || prior.Allowance(id, vertex, parameter) < gap
                    || !predecessor.Geometry.TryGetCurve(id, out var previous) || !ReferenceEquals(previous, curve)
                    || !predecessor.TryGetVertexPoint(vertex, out var original)
                    || !body.TryGetVertexPoint(vertex, out var current) || !current.Equals(original))) return;
                evidence.retained[(id, vertex, parameter)] = gap;
                evidence.MaximumRetainedAllowanceMillimetres = double.Max(evidence.MaximumRetainedAllowanceMillimetres, gap);
            }
        }
        return evidence;
    }
}
