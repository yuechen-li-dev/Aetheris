using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Target is the logical site within a named characteristic. Faces are build-local locators only.</summary>
public sealed record InspectionSite(string Target, int[] Faces);
public sealed record Characteristic(InspectionItem Item, string Source, InspectionSite[] Sites, string? Review);

/// <summary>The part's inspection scope, independent of stock, CAM assignment or recorded measurements.</summary>
public sealed record CharacteristicPlan(Characteristic[] Items)
{
    public string Schema => "aetheris/characteristics/1";

    internal static InspectionRequirements Requirements(FirmamentStepExportResult part, Obligation[] features)
    {
        var pmi = part.RuntimeStepPmi ?? part.GeneratedSemanticPmi;
        var scope = new InspectionRequirements(pmi.OfType<Step242SemanticPmiDatum>().ToArray(),
            pmi.OfType<Step242SemanticPmiDimension>().Where(d => !d.Reference).ToArray(), pmi.OfType<Step242SemanticPmiHole>().ToArray(),
            pmi.OfType<Step242SemanticPmiGeometricTolerance>().ToArray(), pmi.OfType<Step242SemanticPmiNote>().ToArray());
        return scope with { Characteristics = InspectionPlan.Derive(scope, part.RuntimeAdmissionDocument?.BoundPmi,
            part.RuntimeBody, features, part.DimensionalRequirements) };
    }

    public static CharacteristicPlan? From(FirmamentStepExportResult part)
    {
        var imported = part.RetainedPmi;
        if ((part.RuntimeStepPmi ?? part.GeneratedSemanticPmi).Count == 0 && imported.Count == 0) return null;
        var feature = part.RuntimeComposition?.Feature;
        var scope = Requirements(part, feature == null ? [] : ComposeRemoval.DescribeFeatures(feature).ToArray());
        var source = part.InlineStepMigration == null ? "Design" : "Overlay";
        var result = new List<Characteristic>();
        foreach (var item in scope.Characteristics)
        {
            var sites = Sites(part, item);
            var review = item.Unresolved;
            if (sites.Length != item.Quantity || sites.Select(s => s.Target).Distinct().Count() != sites.Length
                || sites.Any(s => s.Faces.Length == 0 && item.Note == null)
                || !sites.SelectMany(s => s.Faces).ToHashSet().SetEquals(item.Faces))
            {
                sites = [];
                review ??= "Confirm the individual target faces before entering results for this group.";
            }
            result.Add(new(item, source, sites, review));
        }

        // A retained AP242 association refers to source STEP entities, never the new display face ordinals.
        // Leave unsupported qualifiers and compound requirements visible for reconciliation.
        if (imported.Count > 0 && part.RuntimeBody is { } body)
        {
            var faces = body.Topology.Faces.ToLookup(f =>
                body.Bindings.TryGetFaceBinding(f.Id, out var b) ? b.SourceStepEntityId : null, f => f.Id.Value);
            foreach (var p in imported.Where(p => !p.Reference))
            {
                var name = p.AuthoredName ?? p.Name;
                var ids = p.GeometricFaceEntityIds.SelectMany(id => faces[id]).Distinct().Order().ToArray();
                var size = p.Kind is "Diameter" or "Dimension" && p.ValueUnit == "mm";
                // Accept only an unqualified single metric size with all its original faces.
                // A source diameter can span multiple faces (e.g. a pair of half cylinders).
                var simple = size && (p.Quantity ?? 1) == 1 && p.PresentationSupported && p.Depth == null
                    && ids.Length > 0 && p.GeometricFaceEntityIds.All(id => faces[id].Count() == 1)
                    && p.GeometricItemEntityIds.All(p.GeometricFaceEntityIds.Contains)
                    && p.ValueQualifiers.Count == 0 && p.Modifiers.Count == 0 && p.ToleranceParameters.Count == 0
                    && p.Value is not null && p.TolerancePlus is not null && p.ToleranceMinus is not null;
                var item = new InspectionItem(name, name, p.DimensionKind ?? p.Kind, "Review")
                {
                    FeatureId = "#" + p.EntityId, Faces = ids, Targets = [p.Target], Quantity = p.Quantity ?? 1,
                    Nominal = size ? p.Value : null, Plus = p.TolerancePlus, Minus = p.ToleranceMinus,
                    Requirement = simple ? new(name, p.DimensionKind ?? p.Kind, p.Value!.Value, p.TolerancePlus,
                        p.ToleranceMinus, "Explicit", null, null, 1) : null,
                    Note = p.Text, ZoneTolerance = size || p.ValueUnit != "mm" ? null : p.Value, ZoneForm = string.Join(" ", p.ZoneForms),
                    Modifiers = p.Modifiers, DatumReferences = p.DatumReferences
                };
                result.Add(new(item, "STEP", ids.Length > 0 && item.Quantity == 1 ? [new(p.Target, ids)] : [],
                    simple ? null : "Reconcile retained STEP PMI with the source report, units and qualifiers. Attach evidence."));
            }
        }
        return new(result.ToArray());
    }

    private static InspectionSite[] Sites(FirmamentStepExportResult part, InspectionItem item)
    {
        if (item.Quantity == 1)
            return [new(string.Join(" → ", item.Targets), item.Faces.ToArray())];
        if (part.RuntimeComposition?.Feature is not { } feature || part.RuntimeBody is not { } body) return [];
        var sites = new List<InspectionSite>();
        foreach (var target in item.Targets)
        {
            if (FirmamentV2Parser.SegmentRadiusRegex.IsMatch(target))
            {
                sites.Add(new(target[..^".Radius".Length], FirmamentBuildAndExport.SegmentFaces(target, part.RuntimeCorrespondence).Intersect(item.Faces).ToArray()));
                continue;
            }
            // Match by the authored feature and intersect with the exact PMI faces (shaft vs seat).
            var id = feature.CounterboreHoles?.FirstOrDefault(h => h.Name == target)?.StableId
                ?? feature.ShaftHoles?.FirstOrDefault(h => h.Name == target)?.StableId;
            if (id != null)
            {
                var faces = (part.RuntimeCorrespondence?.Descendants ?? [])
                    .Where(d => d.Face.HasValue && (d.SourceStableId == id || d.ParentStableId == id))
                    .Select(d => d.Face!.Value.Value).Intersect(item.Faces).Order().ToArray();
                sites.Add(new(target, faces));
                continue;
            }
            var projection = FirmamentBuildAndExport.ProjectComposeParameter(feature, body, part.RuntimeCorrespondence, target);
            if (projection == null) return [];
            if (projection.Count == 1) sites.Add(new(target, projection.Faces.ToArray()));
            else if (projection.Kind == "radius")
            {
                // Profile radius counts axes. Split patches on one cylindrical arc belong to the same site.
                var axes = projection.Faces.GroupBy(face =>
                {
                    var c = body.GetFaceSurface(new(face)).Cylinder!.Value;
                    return (X: Math.Round(c.Origin.X, 6), Y: Math.Round(c.Origin.Y, 6));
                }).OrderBy(g => g.Key).ToArray();
                foreach (var axis in axes)
                    sites.Add(new(FormattableString.Invariant($"{target} @ ({axis.Key.X}, {axis.Key.Y})"), axis.Order().ToArray()));
            }
        }
        return sites.ToArray();
    }
}
