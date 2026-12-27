using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Topology;

/// <summary>
/// Validate checks reference integrity and local loop links. Vertex fan connectivity is queried separately.
/// </summary>
public static class TopologyGraphValidator
{
    /// <summary>Count vertices with disconnected incident fans in a linked topology.
    /// Explicitly pinched solids can be interchanged but cannot yield a closed manifold mesh.</summary>
    internal static int CountPinchedVertices(TopologyModel topology)
    {
        // Link oriented edge ends, keeping both ends distinct even for a
        // closed edge. A manifold vertex has one connected cycle of corners.
        var links = new Dictionary<VertexId, Dictionary<(EdgeId Edge, bool End), List<(EdgeId, bool)>>>();
        foreach (var use in topology.Coedges)
        {
            var edge = topology.GetEdge(use.EdgeId);
            var vertex = use.IsReversed ? edge.EndVertexId : edge.StartVertexId;
            var prior = topology.GetCoedge(use.PrevCoedgeId);
            var from = (prior.EdgeId, !prior.IsReversed);
            var to = (use.EdgeId, use.IsReversed);
            if (!links.TryGetValue(vertex, out var fan)) links.Add(vertex, fan = []);
            if (!fan.TryGetValue(from, out var atFrom)) fan.Add(from, atFrom = []);
            if (!fan.TryGetValue(to, out var atTo)) fan.Add(to, atTo = []);
            atFrom.Add(to);
            atTo.Add(from);
        }
        var pinches = 0;
        foreach (var fan in links.Values)
        {
            var seen = new HashSet<(EdgeId, bool)>();
            var pending = new Stack<(EdgeId, bool)>();
            pending.Push(fan.Keys.First());
            while (pending.TryPop(out var end))
                if (seen.Add(end)) foreach (var next in fan[end]) pending.Push(next);
            if (seen.Count != fan.Count) pinches++;
        }
        return pinches;
    }

    public static KernelResult<bool> Validate(TopologyModel model)
    {
        var diagnostics = new List<KernelDiagnostic>();

        foreach (var body in model.Bodies)
        {
            ValidateChildren(body.ShellIds, id => model.TryGetShell(id, out _), $"Body {body.Id.Value}", diagnostics);
        }

        foreach (var shell in model.Shells)
        {
            ValidateChildren(shell.FaceIds, id => model.TryGetFace(id, out _), $"Shell {shell.Id.Value}", diagnostics);
        }

        foreach (var face in model.Faces)
        {
            ValidateChildren(face.LoopIds, id => model.TryGetLoop(id, out _), $"Face {face.Id.Value}", diagnostics);
        }

        foreach (var loop in model.Loops)
        {
            if (loop.Kind == LoopKind.Vertex)
            {
                if (loop.CoedgeIds.Count != 0)
                    diagnostics.Add(Error($"Vertex loop {loop.Id.Value} must not reference coedges."));
                if (loop.VertexLoopVertexId is not VertexId vertexId || !model.TryGetVertex(vertexId, out _))
                    diagnostics.Add(Error($"Vertex loop {loop.Id.Value} references a missing vertex."));
                continue;
            }

            if (loop.CoedgeIds.Count == 0)
            {
                diagnostics.Add(Error($"Loop {loop.Id.Value} does not reference any coedges."));
            }

            ValidateChildren(loop.CoedgeIds, id => model.TryGetCoedge(id, out _), $"Loop {loop.Id.Value}", diagnostics);

            foreach (var coedgeId in loop.CoedgeIds)
            {
                if (!model.TryGetCoedge(coedgeId, out var coedge) || coedge is null)
                {
                    continue;
                }

                if (coedge.LoopId != loop.Id)
                {
                    diagnostics.Add(Error($"Coedge {coedge.Id.Value} belongs to loop {coedge.LoopId.Value}, but is listed on loop {loop.Id.Value}."));
                }
            }

            for (var index = 0; index < loop.CoedgeIds.Count; index++)
            {
                if (!model.TryGetCoedge(loop.CoedgeIds[index], out var coedge) || coedge is null
                    || !model.TryGetEdge(coedge.EdgeId, out var edge) || edge is null
                    || !model.TryGetCoedge(loop.CoedgeIds[(index + 1) % loop.CoedgeIds.Count], out var next) || next is null
                    || !model.TryGetEdge(next.EdgeId, out var nextEdge) || nextEdge is null)
                {
                    continue;
                }

                // A topology-only model cannot determine whether distinct
                // vertices are coincident (for example at a periodic seam).
                // BrepExportPreflight and M8 perform the binding-aware check.
            }
        }

        foreach (var edge in model.Edges)
        {
            if (!model.TryGetVertex(edge.StartVertexId, out _))
            {
                diagnostics.Add(Error($"Edge {edge.Id.Value} has missing start vertex {edge.StartVertexId.Value}."));
            }

            if (!model.TryGetVertex(edge.EndVertexId, out _))
            {
                diagnostics.Add(Error($"Edge {edge.Id.Value} has missing end vertex {edge.EndVertexId.Value}."));
            }
        }

        foreach (var coedge in model.Coedges)
        {
            if (!model.TryGetEdge(coedge.EdgeId, out _))
            {
                diagnostics.Add(Error($"Coedge {coedge.Id.Value} references missing edge {coedge.EdgeId.Value}."));
            }

            if (!model.TryGetLoop(coedge.LoopId, out _))
            {
                diagnostics.Add(Error($"Coedge {coedge.Id.Value} references missing loop {coedge.LoopId.Value}."));
            }

            if (!model.TryGetCoedge(coedge.NextCoedgeId, out var next) || next is null)
            {
                diagnostics.Add(Error($"Coedge {coedge.Id.Value} references missing next coedge {coedge.NextCoedgeId.Value}."));
            }
            else if (next.LoopId != coedge.LoopId)
            {
                diagnostics.Add(Error($"Coedge {coedge.Id.Value} next coedge {next.Id.Value} belongs to loop {next.LoopId.Value}, expected {coedge.LoopId.Value}."));
            }

            if (!model.TryGetCoedge(coedge.PrevCoedgeId, out var prev) || prev is null)
            {
                diagnostics.Add(Error($"Coedge {coedge.Id.Value} references missing prev coedge {coedge.PrevCoedgeId.Value}."));
            }
            else if (prev.LoopId != coedge.LoopId)
            {
                diagnostics.Add(Error($"Coedge {coedge.Id.Value} prev coedge {prev.Id.Value} belongs to loop {prev.LoopId.Value}, expected {coedge.LoopId.Value}."));
            }
        }

        return diagnostics.Any(d => d.Severity == KernelDiagnosticSeverity.Error)
            ? KernelResult<bool>.Failure(diagnostics)
            : KernelResult<bool>.Success(true, diagnostics);
    }

    private static void ValidateChildren<TId>(
        IReadOnlyList<TId> childIds,
        Func<TId, bool> exists,
        string parent,
        ICollection<KernelDiagnostic> diagnostics)
        where TId : struct
    {
        var seen = new HashSet<TId>();

        foreach (var childId in childIds)
        {
            if (!seen.Add(childId))
            {
                diagnostics.Add(Warning($"{parent} contains duplicate child reference {childId}."));
            }

            if (!exists(childId))
            {
                diagnostics.Add(Error($"{parent} references missing child ID {childId}."));
            }
        }
    }

    private static KernelDiagnostic Error(string message) =>
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, "Topology.GraphValidator");

    private static KernelDiagnostic Warning(string message) =>
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Warning, message, "Topology.GraphValidator");
}
