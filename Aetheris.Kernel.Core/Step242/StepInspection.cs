using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Step242;

public sealed record StepInspectionPart(string Id, string Name, int? Root, double[] Lines, int Faces);

/// <summary>Read-only index of placed solids. Lines are endpoint chords for navigation,
/// never bounds for engineering use. A missing root identifies an unsupported leaf.</summary>
public sealed class StepInspection
{
    private readonly Step242ParsedDocument document;
    private readonly Dictionary<string, int> roots = new(StringComparer.Ordinal);
    public IReadOnlyList<StepInspectionPart> Parts { get; }
    public IReadOnlyList<Step242ImportedProductOccurrence> Occurrences { get; }

    internal StepInspection(Step242ParsedDocument document, Step242ProductStructure graph)
    {
        this.document = document;
        Occurrences = graph.Occurrences;
        var parents = Occurrences.Select(o => o.ParentStableId).ToHashSet(StringComparer.Ordinal);
        var leaves = Occurrences.Where(o => !parents.Contains(o.StableId)).Select(o => o.DefinitionStableId).ToHashSet(StringComparer.Ordinal);
        var parts = new List<StepInspectionPart>();
        foreach (var def in graph.Definitions.Where(d => leaves.Contains(d.StableId)))
        {
            if (def.RigidRootEntityId is int id)
            {
                roots.Add(def.StableId, id);
                parts.Add(Outline(def.StableId, def.Name, id));
            }
            else parts.Add(new(def.StableId, def.Name, null, [], 0));
        }
        Parts = parts;
    }

    public KernelResult<BrepBody> Materialize(string id) => Step242Importer.ImportExactBrepCore(document, roots[id]);

    /// <summary>Copy only the transitive geometry dependencies of one solid to an isolated worker.
    /// Keep original entity numbers, including repeated references and pcurve cycles.</summary>
    public StepInspectionPacket Packet(string id)
    {
        var root = roots[id];
        var text = new StringBuilder("ISO-10303-21;HEADER;FILE_SCHEMA(('AP242'));ENDSEC;DATA;");
        var pending = new Stack<int>();
        var seen = new HashSet<int>();
        string Reference(int target)
        {
            if (seen.Add(target)) pending.Push(target);
            return $"#{target}";
        }
        string Format(Step242EntityConstructor c) =>
            c.Name + "(" + string.Join(",", c.Arguments.Select(arg => Step242TextWriter.Serialize(arg, Reference))) + ")";

        Reference(root);
        while (pending.TryPop(out var next))
        {
            // Leave broken references broken. The same importer will diagnose them on demand.
            if (document.TryGetEntity(next) is not { IsSuccess: true, Value: var entity }) continue;
            text.Append('#').Append(next).Append('=');
            if (entity.Instance is Step242ComplexEntityInstance complex)
            {
                text.Append('(');
                foreach (var c in complex.Constructors) text.Append(Format(c));
                text.Append(')');
            }
            else text.Append(Format(entity.Instance.PrimaryConstructor));
            text.Append(';');
        }
        return new(id, root, text.Append("ENDSEC;END-ISO-10303-21;").ToString(), document.SourceMillimetresPerUnit,
            document.SourceDistanceAccuracyMillimetres, document.PlaneAngleToRadiansScale);
    }

    private StepInspectionPart Outline(string id, string name, int root)
    {
        // Walk topology references only. Following surfaces, pcurves or spline controls
        // would inflate the preview and put construction geometry in the viewport.
        var seen = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(root);
        var lines = new List<double>();
        var faces = 0;
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current) || document.TryGetEntity(current) is not { IsSuccess: true, Value: var e }) continue;
            switch (e.Name)
            {
                case "EDGE_CURVE":
                    if (lines.Count >= 4096 * 6 || e.Arguments.ElementAtOrDefault(1) is not Step242EntityReference a
                        || e.Arguments.ElementAtOrDefault(2) is not Step242EntityReference b || a.TargetId == b.TargetId) break;
                    if (Step242SubsetDecoder.ReadVertexPoint(document, a.TargetId) is { IsSuccess: true, Value: var p }
                        && Step242SubsetDecoder.ReadVertexPoint(document, b.TargetId) is { IsSuccess: true, Value: var q })
                        lines.AddRange([p.X, p.Y, p.Z, q.X, q.Y, q.Z]);
                    break;
                case "ADVANCED_FACE": case "FACE_SURFACE":
                    faces++;
                    Visit(e.Arguments.ElementAtOrDefault(1));
                    break;
                case "MANIFOLD_SOLID_BREP": case "BREP_WITH_VOIDS": case "CLOSED_SHELL":
                case "ORIENTED_CLOSED_SHELL": case "FACE_OUTER_BOUND": case "FACE_BOUND":
                case "ORIENTED_FACE": case "EDGE_LOOP": case "ORIENTED_EDGE":
                    foreach (var arg in e.Arguments) Visit(arg);
                    break;
            }
        }
        return new(id, name, root, lines.ToArray(), faces);

        void Visit(Step242Value? arg)
        {
            if (arg is Step242EntityReference r) pending.Push(r.TargetId);
            else if (arg is Step242ListValue list)
                foreach (var item in list.Items.OfType<Step242EntityReference>()) pending.Push(item.TargetId);
        }
    }
}

/// <summary>Transient worker input. Entity coordinates are already in mm. This is not a STEP export.</summary>
public sealed record StepInspectionPacket(string Id, int Root, string Entities, double MillimetresPerUnit,
    double? AccuracyMillimetres, double AngleScale)
{
    public KernelResult<BrepBody> Materialize()
    {
        var parsed = Step242SubsetParser.Parse(Entities, this);
        return parsed.IsSuccess ? Step242Importer.ImportExactBrepCore(parsed.Value, Root)
            : KernelResult<BrepBody>.Failure(parsed.Diagnostics);
    }
}
