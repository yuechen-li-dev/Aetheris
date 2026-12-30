using System.Runtime.InteropServices.JavaScript;
using System.Text;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Web.Runtime;

public static partial class Program
{
    private static readonly Dictionary<string, StepInspection> Inspections = new(StringComparer.Ordinal);

    private static object? InspectStep(WebRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Source) || Encoding.UTF8.GetByteCount(request.Source) > LocalWorkspaceLimit)
            throw new WebRuntimeException("step-import-size", "Choose a nonempty STEP file up to 64 MiB.");
        var indexed = Step242AssemblyImporter.OpenInspection(request.Source);
        if (!indexed.IsSuccess)
        {
            if (indexed.Diagnostics.Any(d => d.Source == Step242AssemblyImporter.SinglePart)) return null;
            throw new WebRuntimeException("step-index", string.Join(" ", indexed.Diagnostics.Select(d => d.Message)));
        }

        var index = indexed.Value;
        var placements = new Dictionary<string, Transform3D>(StringComparer.Ordinal);
        var occurrences = new List<AssemblyDisplayMeshOccurrence>();
        // The importer emits parents before children. Fail if a placement is missing.
        foreach (var o in index.Occurrences)
        {
            var transform = Transform3D.FromRowMajor(o.LocalTransform);
            if (o.ParentStableId != null) transform *= placements[o.ParentStableId];
            placements.Add(o.StableId, transform);
            occurrences.Add(new(o.StableId, o.Name, o.ParentStableId, o.DefinitionStableId, transform.ToRowMajor(), o.StableId));
        }
        var sessionId = $"inspection-{++_nextSession}";
        Inspections.Add(sessionId, index);
        return new { sessionId, index.Parts, occurrences, bom = AssemblyBillOfMaterials.FromInspection(index), warnings = indexed.Diagnostics.Select(d => d.Message).ToArray() };
    }

    private static StepInspection Inspection(WebRequest request)
    {
        if (!Inspections.TryGetValue(request.SessionId ?? "", out var index) || request.Part is not { } id
            || !index.Parts.Any(p => p.Id == id && p.Root != null))
            throw new WebRuntimeException("step-part", "The selected STEP solid is unavailable.");
        return index;
    }

    private static object InspectStepPart(WebRequest request)
    {
        if (request.Part is not { } id || request.Packet is { } packet &&
            (packet.Id != id || string.IsNullOrEmpty(packet.Entities) || packet.Entities.Length > LocalWorkspaceLimit ||
             !double.IsFinite(packet.MillimetresPerUnit) || packet.MillimetresPerUnit <= 0 ||
             !double.IsFinite(packet.AngleScale) || packet.AngleScale <= 0 || packet.AccuracyMillimetres is < 0))
            throw new WebRuntimeException("step-part", "Invalid STEP worker input.");
        var result = request.Packet?.Materialize() ?? Inspection(request).Materialize(id);
        if (!result.IsSuccess)
            throw new WebRuntimeException("step-part", string.Join(" ", result.Diagnostics.Take(3).Select(d => d.Message)));
        if (request.Operation == "openStepFaces")
        {
            if (_faceJob is not null) throw new WebRuntimeException("step-busy", "A STEP face job is already active.");
            _faceJob = new StepFacePreview(id, result.Value);
            return new { token = _faceJob.Token };
        }
        var definition = AssemblyDisplayMeshExporter.PreparePartialStepPreview(id, result.Value, TimeSpan.FromSeconds(15));
        return new { mesh = new AssemblyDisplayMeshDocument("aetheris/assembly-display-mesh/1", id, "mm", [definition], []) };
    }

    // At most one retained source per inspection lane. A helper never owns
    // the display document or commits a partially assembled component.
    private static StepFacePreview? _faceJob;

    private static StepFacePreview FaceJob(string? token) =>
        _faceJob is { } job && job.Token == token ? job :
            throw new WebRuntimeException("step-job", "Stale STEP face job.");

    [JSExport]
    public static byte[] StepFaceExchange(string action, string token, int index, byte[] data)
    {
        if (action == "peer") return StepFacePreview.RunPeer(data, index);
        var job = FaceJob(token);
        switch (action)
        {
            case "split": return job.Start(index);
            case "local": job.ComputeLocal(); break;
            case "accept": job.Accept(index, data); break;
            default: throw new ArgumentException("Unknown STEP face operation.");
        }
        return [];
    }

    private static object FinishStepFaces(WebRequest request)
    {
        var job = FaceJob(request.SessionId);
        _faceJob = null;
        var definition = request.Operation == "finishStepFaces" ? job.Finish() : job.Serial();
        return new { mesh = new AssemblyDisplayMeshDocument("aetheris/assembly-display-mesh/1", definition.Id, "mm", [definition], []) };
    }
}
