using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;

namespace Aetheris.PlasticShell;

internal static class MoldStepPmi
{
    public static KernelResult<string>? Export(FirmamentStepExportResult part, BrepBody imported, MoldReport report)
    {
        if (part.RuntimeBody is not { } body || part.RuntimeStepFaceEntities is not { } entities
            || part.RuntimeStepPmi is not { } authored)
            return null;

        var nativeByEntity = entities.ToDictionary(pair => pair.Value, pair => pair.Key.Value);
        var faces = imported.Bindings.FaceBindings.Where(f => f.SourceStepEntityId is { } id && nativeByEntity.ContainsKey(id))
            .ToDictionary(f => f.FaceId.Value, f => nativeByEntity[f.SourceStepEntityId!.Value]);
        int[] Native(IEnumerable<int> ids) => ids.Where(faces.ContainsKey).Select(id => faces[id]).Distinct().Order().ToArray();
        var notes = new List<Step242SemanticPmi>(authored);
        void Add(string key, FormattableString text, IEnumerable<int> ids) =>
            notes.Add(new Step242SemanticPmiNote(key, key, FormattableString.Invariant(text)) { GeometricFaceIds = Native(ids) });

        var intent = report.Intent;
        Add($"mold:{intent.MoldName}", $"Material {intent.Policy.Name}, pull ({intent.Pull.X:R}, {intent.Pull.Y:R}, {intent.Pull.Z:R}), nominal wall {report.Measurements?.NominalWall:R} mm, parting {intent.Parting?.Source ?? "inferred"}.", []);
        foreach (var gate in report.Gates ?? [])
            Add($"gate:{gate.Name}", $"{gate.Kind} gate at ({gate.At.X:R}, {gate.At.Y:R}, {gate.At.Z:R}) mm. {(gate.Size is { } size ? FormattableString.Invariant($"Declared size {size:R} mm.") : "Gate size unspecified.")}",
                gate.FaceId is { } face ? [face] : []);
        foreach (var ejector in report.Ejectors ?? [])
            Add($"ejector-pin:{ejector.Name}", $"Ejector seat, diameter {ejector.Diameter:R} mm.", ejector.SeatFaces);
        foreach (var standoff in (report.Interior ?? []).Where(f => f.Kind == "Standoff"))
            Add($"standoff:{standoff.Name}", $"Molded standoff, height {standoff.Height:R} mm.", standoff.FaceIds);
        foreach (var network in (report.AutoRibs ?? []).Where(n => n.Selection.Count > 0 && n.Selection.All(r => r.Status == MoldAutoRib.Declared)))
        {
            var ribs = network.Selection.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            Add($"autorib:{network.Name}", $"Declared rib network {network.Selected}.",
                (report.Interior ?? []).Where(f => f.Kind == "Rib" && ribs.Contains(f.Name)).SelectMany(f => f.FaceIds));
        }
        return Step242Exporter.ExportBody(body, notes);
    }
}
