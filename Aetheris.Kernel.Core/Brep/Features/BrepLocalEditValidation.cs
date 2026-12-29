using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static class BrepLocalEditValidation
{
    /// <summary>Gives a native predecessor the oriented loops and pcurves that
    /// direct editing requires, with the original geometry and entity IDs.</summary>
    internal static BrepBody PrepareNativeBoundary(BrepBody source)
    {
        var original = source.Topology;
        var uses = original.Loops.Where(loop => loop.Kind == LoopKind.Edge).ToDictionary(loop => loop.Id,
            loop => (IReadOnlyList<(Coedge Coedge, bool IsReversed)>)Step242Exporter.ResolveConnectedLoopUses(source, original, loop)
                .Select(use => (use.Coedge, use.IsReversed)).ToArray());
        var reversed = StepLoopOrientation.ReversedLoops(source, uses);
        if (StepLoopOrientation.FacesAgainstTheirLoops(source, uses, reversed).Count != 0)
            throw new ArgumentException("A native predecessor has face normals against its oriented loops.");
        var topology = new TopologyModel();
        var bindings = source.Bindings.Clone();
        var points = new Dictionary<VertexId, Point3D>();
        foreach (var vertex in original.Vertices)
        {
            if (!source.TryGetVertexPoint(vertex.Id, out var point)) throw new ArgumentException("Missing native vertex position.");
            topology.AddVertex(vertex);
            points.Add(vertex.Id, point);
        }
        foreach (var edge in original.Edges) topology.AddEdge(edge);
        foreach (var loop in original.Loops)
        {
            if (uses.TryGetValue(loop.Id, out var traversal))
            {
                if (reversed.Contains(loop.Id)) traversal = traversal.Reverse().Select(use => (use.Coedge, !use.IsReversed)).ToArray();
                topology.AddLoop(loop with { CoedgeIds = traversal.Select(use => use.Coedge.Id).ToArray() });
                for (var i = 0; i < traversal.Count; i++)
                {
                    var (use, sense) = traversal[i];
                    topology.AddCoedge(use with { IsReversed = sense,
                        NextCoedgeId = traversal[(i + 1) % traversal.Count].Coedge.Id,
                        PrevCoedgeId = traversal[(i + traversal.Count - 1) % traversal.Count].Coedge.Id });
                }
            }
            else
                topology.AddLoop(loop);
        }
        foreach (var face in original.Faces)
        {
            topology.AddFace(face);
            var roles = StepFaceBoundaryExportPolicy.Decide(source, face)
                ?? throw new ArgumentException("Could not establish the native face boundary roles.");
            foreach (var (loop, role) in roles.Boundaries)
                if (!bindings.TryGetFaceBoundaryRoleBinding(loop, out _))
                    bindings.AddFaceBoundaryRoleBinding(new(face.Id, loop, role));
        }
        foreach (var shell in original.Shells) topology.AddShell(shell);
        foreach (var body in original.Bodies) topology.AddBody(body);
        var pcurves = BrepPcurveRecovery.Populate(topology, source.Geometry, bindings);
        if (!pcurves.IsSuccess)
            throw new ArgumentException(string.Join("; ", pcurves.Diagnostics.Select(diagnostic => diagnostic.Message)));
        return new BrepBody(topology, source.Geometry, bindings, points, source.ShellRepresentation);
    }

    internal static void RequireQualified(BrepBody body, double tolerance, BrepBody? predecessor = null)
    {
        if (!double.IsFinite(tolerance) || tolerance <= 0 || tolerance > .1)
            throw new ArgumentException("Import tolerance must be positive, finite and at most 0.1 mm.");
        if (!TopologyGraphValidator.Validate(body.Topology).IsSuccess || body.Topology.Bodies.Count() != 1 || body.Topology.Shells.Count() != 1
            || body.Topology.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2 || g.First().IsReversed == g.Last().IsReversed))
            throw new ArgumentException("A single closed oriented manifold body is required.");
        var pcurves = BrepPcurveValidator.Validate(body, tolerance, requireEveryCoedge: true, samples: 257);
        var boundary = BrepExportPreflight.Validate(body, tolerance);
        if (!pcurves.IsValid || pcurves.MaximumReconstructionDeviation > tolerance || !boundary.IsValid)
        {
            var error = boundary.Diagnostics.FirstOrDefault(d => d.Severity == BrepExportPreflightSeverity.Error);
            var reason = error is null ? pcurves.Diagnostics.FirstOrDefault()
                ?? FormattableString.Invariant($"Maximum trim lift deviation {pcurves.MaximumReconstructionDeviation:G6} mm on coedge {pcurves.WorstLiftCoedge?.Value} ({pcurves.UniformSamplesPerCoedge} samples).")
                : error.Context + ": " + error.Message + (error.MeasuredDeviation is { } measured
                    ? FormattableString.Invariant($" Deviation {measured:G6} mm.") : "");
            throw new ArgumentException(FormattableString.Invariant($"The imported or revised body is not qualified at the requested tolerance of {tolerance:G6} mm. {reason}"));
        }

        // Never use measurements of a candidate to admit that same candidate.
        if (predecessor?.BoundaryEvidence is { } prior)
            body.BoundaryEvidence = BrepBoundaryEvidence.Measure(body, prior.SourceDistanceAccuracyMillimetres, tolerance, pcurves, predecessor);
    }
}
