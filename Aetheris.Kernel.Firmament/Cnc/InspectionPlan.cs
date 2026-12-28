using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record InspectionAxis(string? Target, string XDatum, double X, string YDatum, double Y, double Diameter);
public sealed record InspectionAssignment(string Step, string Method, string Frequency);

/// <summary>One emitted characteristic. A compound callout can own several rows. Lengths in mm.</summary>
public sealed record InspectionItem(string Name, string Record, string Kind, string SuggestedMethod)
{
    public string? Bundle { get; init; }
    public string? FeatureId { get; init; }
    public IReadOnlyList<string> Targets { get; init; } = [];
    public string? Origin { get; init; }
    public IReadOnlyList<int> Faces { get; init; } = [];
    public int Quantity { get; init; } = 1;
    public double? Nominal { get; init; }
    public double? Plus { get; init; }
    public double? Minus { get; init; }
    public bool Basic { get; init; }
    public DimensionalRequirement? Requirement { get; init; }
    public GeometricRequirement? Control { get; init; }
    public double? ZoneTolerance { get; init; }
    public string? ZoneForm { get; init; }
    public IReadOnlyList<string> Modifiers { get; init; } = [];
    public IReadOnlyList<string> DatumReferences { get; init; } = [];
    public InspectionAxis[] BasicAxes { get; init; } = [];
    public string? Note { get; init; }
    public string? Unresolved { get; init; }
    public InspectionAssignment? Assignment { get; init; }
    public bool NeedsLimitReview => Nominal.HasValue && !Basic && Plus == null && Minus == null;
}

public sealed record InspectionPlan(InspectionItem[] Items)
{
    public int Assigned => Items.Count(i => i.Assignment != null);
    public bool Complete => Items.Any(i => i.Note == null) && Items.All(i => i.Assignment != null && i.Unresolved == null);
    public int LimitReviews => Items.Count(i => i.NeedsLimitReview);
    public int NoteReviews => Items.Count(i => i.Note != null);

    internal static InspectionItem[] Derive(InspectionRequirements pmi, FirmamentV2BoundPmiBlock? block,
        BrepBody? body, Obligation[] features, IReadOnlyList<DimensionalRequirement> requirements)
    {
        var authored = block == null ? [] : block.Datums.Concat(block.Dimensions).Concat(block.Controls)
            .Where(p => p.Kind != FirmamentV2PmiKind.Reference) // information, with nothing to inspect
            .ToDictionary(p => p.Name, StringComparer.Ordinal);
        var rows = new List<InspectionItem>();
        foreach (var d in pmi.Datums)
            Add(d, new(d.Label, d.Label, "Datum", "CMM") { Targets = [d.Target] });
        foreach (var h in pmi.Holes)
        {
            var name = h.Name ?? h.FeatureId;
            Add(h, new(name, name, "Hole diameter", "BoreGauge")
            {
                Quantity = h.Quantity ?? 1, Nominal = h.Diameter, Plus = h.TolerancePlus, Minus = h.ToleranceMinus
            });
            if (h.Depth is double depth)
                Add(h, new(name + ".Depth", name, "Hole depth", "DepthGauge") { Quantity = h.Quantity ?? 1, Nominal = depth });
        }
        foreach (var d in pmi.Dimensions)
        {
            // Counterbore components inherit their source HoleCallout, including its whole target set.
            var owner = d.Name.Split('.')[0];
            var method = d.DimensionKind switch
            {
                "depth" or "counterbore depth" => "DepthGauge",
                "chamfer" or "radius" => "Optical",
                _ => "CMM"
            };
            Add(d, new(d.Name, owner, d.DimensionKind, method)
            {
                Quantity = d.Quantity ?? 1, Nominal = d.Value, Plus = d.TolerancePlus, Minus = d.ToleranceMinus,
                Basic = authored.GetValueOrDefault(owner)?.Basic == true
            });
        }
        var controls = GeometricTolerancePolicy.Describe(block).ToDictionary(c => c.Name, StringComparer.Ordinal);
        foreach (var g in pmi.Controls)
        {
            InspectionAxis[] axes = [];
            string? issue = null;
            if (g.DatumReferences.Any(label => DatumFaces(label) is not { Count: > 0 }))
                issue = "Bind each referenced datum to a unique feature.";
            else if (g.ToleranceKind == "Position")
            {
                if (body != null)
                    axes = BasicAxisGeometry.Resolve(body, g.DatumReferences, g.GeometricFaceIds, g.Quantity,
                        DatumFaces, id => new(id)).Select(a =>
                    {
                        // Drawing order is spatial. It can differ from the authored pattern order.
                        var candidates = features.Where(f => f.X is double x && f.Y is double y && f.Diameter is double d
                            && Math.Abs(x - a.X) < 1e-9 && Math.Abs(y - a.Y) < 1e-9 && Math.Abs(d - a.Diameter) < 1e-9
                            && authored.GetValueOrDefault(g.Name)?.Targets.Contains(f.Name) == true).ToArray();
                        return new InspectionAxis(candidates is [var match] ? match.Name : null,
                            a.XDatum, a.X - a.X0, a.YDatum, a.Y - a.Y0, a.Diameter);
                    }).ToArray();
                // An imported single-site control has no authored Compose operation. A unique
                // axis from the exact bound STEP walls belongs to its one declared target.
                if (axes is [{ Target: null } axis] && (g.Quantity ?? 1)==1 && body!=null &&
                    authored.GetValueOrDefault(g.Name)?.Targets is [var target] &&
                    g.GeometricFaceIds.All(id=>body.Bindings.TryGetFaceBinding(new(id),out var b) && b.SourceStepEntityId!=null))
                    axes[0] = axis with { Target = target };
                if (axes.Length == 0 || axes.Any(a => a.Target == null))
                    issue = "Check the named vertical hole targets, pattern quantity and three orthogonal planar datums for basic locations.";
            }
            Add(g, new(g.Name, g.Name, g.ToleranceKind, "CMM")
            {
                Quantity = g.Quantity ?? 1, ZoneTolerance = g.Value, ZoneForm = g.ZoneForm, Modifiers = g.Modifiers,
                Control = controls.GetValueOrDefault(g.Name),
                DatumReferences = g.DatumReferences, BasicAxes = axes, Unresolved = issue
            });
        }
        foreach (var n in pmi.Notes)
        {
            // The generated policy summary describes existing requirements.
            if (n.FeatureId == GeometricTolerancePolicy.NoteName && block?.PolicyNote == n.Text) continue;
            Add(n, new(n.FeatureId, n.FeatureId, "Note", "ManualReview") { Note = n.Text, Targets = [n.Target] });
        }
        foreach (var name in authored.Keys.Except(rows.Select(i => i.Record)))
            rows.Add(new(name, name, "Unresolved", "Review") { Unresolved = "No emitted characteristic for this PMI record." });
        // A step names the authored record. Suggest a method usable for the entire
        // record even when each component alone could use a different instrument.
        var mixed = rows.GroupBy(i => i.Record).Where(group => group.Select(i => i.SuggestedMethod).Distinct().Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        return rows.Select(row => mixed.Contains(row.Record) ? row with { SuggestedMethod = "CMM" } : row).ToArray();

        IReadOnlyList<int>? DatumFaces(string label) =>
            pmi.Datums.Where(d => d.Label == label).ToArray() is [var datum] ? datum.GeometricFaceIds : null;

        void Add(Step242SemanticPmi item, InspectionItem row)
        {
            var source = authored.GetValueOrDefault(row.Record);
            var issue = row.Unresolved;
            if (item is not Step242SemanticPmiNote && (body == null || item.GeometricFaceIds.Count == 0 ||
                item.GeometricFaceIds.Any(id => !body.TryGetFaceSurface(new(id), out _))))
                issue = "Associate this requirement with the finished part faces.";
            rows.Add(row with
            {
                Bundle = block?.Bundles.FirstOrDefault(b => b.Records.Contains(row.Record))?.Name,
                Requirement = row.Nominal.HasValue ? requirements.FirstOrDefault(d => d.Name == row.Name) : null,
                FeatureId = item.FeatureId, Origin = source?.From, Faces = item.GeometricFaceIds, Unresolved = issue,
                Targets = row.Targets.Count > 0 ? row.Targets : source?.Targets ?? []
            });
        }
    }
}
