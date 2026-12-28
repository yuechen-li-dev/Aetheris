using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;
using static Aetheris.Kernel.Firmament.Materializer.PrismaticSectionStackCompiler;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Centered on world X/Y. Z limits are explicit, in model coordinates. All lengths in mm.</summary>
public sealed record Blank(double Width, double Depth, double Bottom, double Top)
{
    public double Volume => Width * Depth * (Top - Bottom);
}

public sealed record Boundary(string Operation, string Kind, string? FeatureId);
public sealed record Removal(string Kind, Boundary[] Boundaries, [property: JsonIgnore] PrismaticSectionRegion Region)
{
    public double Area => PrismaticSectionStackCompiler.Area(Region);
    // Slabs carry the cylindrical core. Integrate any isolated conical enlargement separately.
    public double ConicalVolume { get; init; }
    public string Path => ComposeRemoval.PathData(Region);
}

public sealed record Band(double From, double To, Removal[] Regions,
    [property: JsonIgnore] IReadOnlyList<PrismaticSectionRegion> Shadow)
{
    public string ShadowPath => string.Join(" ", Shadow.Select(ComposeRemoval.PathData));
    public double ShadowArea => Shadow.Sum(Area);
    public double Volume => Regions.Sum(r => r.Area * (To - From) + r.ConicalVolume);
}

public sealed record Obligation(string Name, string Kind, string[] Operations, double From, double To,
    double? X = null, double? Y = null, double? Diameter = null, double? SeatDiameter = null, double? SeatDepth = null)
{
    public string? Profile { get; init; }
    public double? SinkAngle { get; init; }
}
public sealed record Deferred(string Name, string Kind, string? Target, double? Extent, string? Support = null);
public sealed record InspectionRequirements(Step242SemanticPmiDatum[] Datums, Step242SemanticPmiDimension[] Dimensions,
    Step242SemanticPmiHole[] Holes, Step242SemanticPmiGeometricTolerance[] Controls, Step242SemanticPmiNote[] Notes)
{
    [JsonIgnore] internal InspectionItem[] Characteristics { get; init; } = [];
}
public sealed record RemovalReport(string Model, Blank Blank, Band[] Bands, double ComposeVolume,
    double StepVolume, double? StepErrorBound, string StepMethod, Obligation[] Features, Deferred[] OutsideStack)
{
    public double RemovalVolume => Bands.Sum(b => b.Volume);
    public double ResidualVolume => ComposeVolume - StepVolume;
    public double ShadowVolume => Bands.Sum(b => b.ShadowArea * (b.To - b.From));
    public IReadOnlyList<Assembly.ToleranceStackupResultIr> ToleranceStackups { get; init; } = [];
    public InspectionRequirements? Inspection { get; init; }
    public StepPlateEvidence? RecoveredPlate { get; init; }
    [JsonIgnore] internal Aetheris.Kernel.Core.Brep.BrepBody? FinalBody { get; init; }
}

/// <summary>Measure obligations in the normalized stack. No cutter, setup or scheduling assumptions.</summary>
public static class ComposeRemoval
{
    public static RemovalReport Inspect(string source, string directory, Blank blank,
        IReadOnlyDictionary<string, string>? resources = null)
        => InspectCore(source, directory, _ => blank, resources);

    internal static RemovalReport InspectCore(string source, string directory,
        Func<PrismaticSectionStackConstruction, Blank> stockFor, IReadOnlyDictionary<string,string>? resources)
    {
        var build = FirmamentBuildAndExport.CompileSource(source, directory, resources);
        if (!build.IsSuccess) throw new InvalidDataException(string.Join(" | ", build.Diagnostics.Select(d => d.Message)));
        StepPlateEvidence? recovered = null;
        var bound = build.Value.RuntimeComposition;
        if (bound == null && build.Value.ExportedBodyCategory == "inline-step")
            bound = StepPlateRecovery.Read(build.Value,out recovered);
        if (bound == null)
            throw new InvalidDataException("CNC needs a bound section stack. Use a Mechanical Compose, a Box with supported Modify holes or a pinned STEP plate.");
        var stack = Normalize(bound, out var diagnostics);
        if (stack is null || diagnostics.Count > 0) throw new InvalidDataException(string.Join(" | ", diagnostics));
        var blank = stockFor(stack);
        if (!(blank.Width > 0 && blank.Depth > 0 && blank.Top > blank.Bottom && double.IsFinite(blank.Volume)))
            throw new InvalidDataException("Specify finite positive blank dimensions and top above bottom.");
        var feature = stack.Feature;
        if (feature.Frame != "XY" || feature.Axis != "+Z" || feature.Placement is not
            { AnchorX: 0, AnchorY: 0, AnchorZ: 0, Axis: "+Z", ReferenceDirection: "+X", ProfileConstructionPlane: null })
            throw new InvalidDataException("Expected untransformed world XY sections along +Z.");
        if (stack.Slabs.Any(s => s.UpperRegionSet != null) || stack.VariableOuterIntervals?.Count > 0 ||
            feature.Roof != null)
            throw new InvalidDataException("Varying sections require a continuous removal model.");
        if (stack.Slabs.Any(s => s.From < blank.Bottom || s.To > blank.Top))
            throw new InvalidDataException("Blank does not enclose the Compose stack in Z.");

        var profile = new HoleSectionProfiles("cam-removal", "Blank")
            .Profile("blank", "Stock", HoleSectionProfiles.Rectangle(blank.Width / 2, blank.Depth / 2));
        IReadOnlyList<PrismaticSectionRegion> stock = [new(profile, [], [])];
        var operations = feature.Operations.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var levels = stack.Slabs.SelectMany(s => new[] { s.From, s.To }).Append(blank.Top).Append(blank.Bottom)
            .Distinct().OrderDescending().ToArray();
        var bands = new List<Band>();
        var visible = stock;
        foreach (var (to, from) in levels.Zip(levels.Skip(1)))
        {
            var slab = stack.Slabs.SingleOrDefault(s => s.From <= from && s.To >= to);
            var product = slab?.MaterialRegions ?? [];
            var remove = Checked(ProfileArrangementBuilder.Difference("XY", stock, product, $"stock-minus-part@{from:R}"));
            var area = remove.Sum(Area) + product.Sum(Area);
            if (!Close(area, blank.Width * blank.Depth))
                throw new InvalidDataException($"Blank does not enclose the section or its area fails to balance at Z={from:R}.");

            // A vertical ray must pass every higher band. This only bounds access for a point cutter.
            var shadow = Checked(ProfileArrangementBuilder.Difference("XY", remove, visible, $"shadow@{from:R}"));
            visible = shadow.Count == 0 ? remove :
                Checked(ProfileArrangementBuilder.Intersection("XY", [visible, remove], $"open@{from:R}"));
            if (!Close(visible.Sum(Area) + shadow.Sum(Area), remove.Sum(Area)))
                throw new InvalidDataException($"Visibility areas fail to balance at Z={from:R}.");
            var regions = remove.Select(r => Describe(r, operations)).ToArray();
            foreach (var sink in feature.CountersinkHoles ?? [])
            {
                double lo = Math.Max(from,sink.ConeFrom), hi = Math.Min(to,sink.To);
                if (hi <= lo) continue;
                int index = Array.FindIndex(regions, r => r.Kind == "Hole" &&
                    r.Boundaries is [var boundary] && boundary.FeatureId == sink.StableId);
                double core = Math.PI * sink.Diameter * sink.Diameter / 4;
                if (index < 0 || !Close(regions[index].Area,core))
                    throw new InvalidDataException($"Keep the countersink on {sink.Name} isolated through its full depth.");
                double a = sink.RadiusAt(lo), b = sink.RadiusAt(hi);
                regions[index] = regions[index] with
                {
                    ConicalVolume = (hi-lo) * (Math.PI * (a*a+a*b+b*b)/3 - core)
                };
            }
            bands.Add(new(from, to, regions, shadow));
        }
        if (!Close(bands.Sum(b => b.Volume) + stack.AnalyticVolume, blank.Volume))
            throw new InvalidDataException("Removal and retained section volumes do not balance.");

        // Final operations (e.g. rim finishes) can occur after normalization. Check the delivered solid.
        var step = Step242Importer.ImportBody(build.Value.StepText);
        if (!step.IsSuccess || !BrepMassProperties.TryEvaluateExactVolume(step.Value, out var mass))
            throw new InvalidDataException("Cannot verify volume from the reimported STEP boundary.");
        if (recovered != null)
        {
            if (!BrepMassProperties.TryEvaluateExactVolume(build.Value.RuntimeBody!,out var original) ||
                !Close(original.AbsoluteVolume,mass.AbsoluteVolume) || !Close(original.AbsoluteVolume,stack.AnalyticVolume))
                throw new InvalidDataException("The imported volume, recovered sections and re-exported STEP must agree. Check the plate for unrecognized cuts.");
            mass = original;
        }
        var features = DescribeFeatures(feature).ToArray();
        var names = features.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var outside = build.Value.MaterializedFeatures.Where(r => r.Host != feature.Name || !names.Contains(r.Name))
            .Select(r =>
            {
                var info = build.Value.EngineeringFeatures?.FirstOrDefault(f => f.Host == r.Host && f.Name == r.Name);
                return new Deferred(r.Name, info?.PolicySource ?? r.Kind, info?.Profile, info?.Extent, info?.Support);
            }).ToArray();
        return new(build.Value.RuntimeAdmissionDocument?.ModelName ?? build.Value.DocumentName ?? feature.Name, blank, bands.ToArray(), stack.AnalyticVolume,
            mass.AbsoluteVolume, mass.ErrorBound, mass.EvaluationMethod, features, outside)
        {
            RecoveredPlate = recovered,
            FinalBody = recovered == null ? step.Value : build.Value.RuntimeBody,
            ToleranceStackups = build.Value.ToleranceStackups,
            Inspection = CharacteristicPlan.Requirements(build.Value, features)
        };
    }

    // Keep both cutting depths of a counterbore together even where its wider disk hides the shaft.
    internal static IEnumerable<Obligation> DescribeFeatures(PrismaticProfileCompositionFeature feature)
    {
        foreach (var group in feature.Operations.GroupBy(o => (o.SemanticFeatureId, Fallback: o.SemanticFeatureId == null ? o.Name : null)))
        {
            var op = group.First();
            var names = group.Select(o => o.Name).ToArray();
            if (feature.CountersinkHoles?.FirstOrDefault(h => h.StableId == op.SemanticFeatureId) is { } sink)
                yield return new(sink.Name, "Countersink", names, sink.From, sink.To, sink.CenterX, sink.CenterY,
                    sink.Diameter, sink.CountersinkDiameter, sink.ConeDepth) { SinkAngle = sink.AngleDegrees };
            else if (feature.CounterboreHoles?.FirstOrDefault(h => h.StableId == op.SemanticFeatureId) is { } seat)
                yield return new(seat.Name, "Counterbore", names, seat.From, seat.To, seat.CenterX, seat.CenterY,
                    seat.Diameter, seat.CounterboreDiameter, seat.CounterboreDepth);
            else if (feature.ShaftHoles?.FirstOrDefault(h => h.StableId == op.SemanticFeatureId) is { } shaft)
                yield return new(shaft.Name, "Shaft", names, shaft.From, shaft.To, shaft.CenterX, shaft.CenterY, shaft.Diameter);
            else
                yield return new(op.Name, op.SemanticFeatureKind ?? op.Intent.ToString(), names,
                    group.Min(o => o.From), group.Max(o => o.To)) { Profile = op.ProfileReference };
        }
    }

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-8 + 1e-10 * Math.Abs(b);

    private static IReadOnlyList<PrismaticSectionRegion> Checked(ProfileArrangementResult result)
    {
        if (result.Arrangement.Diagnostics.Count != 0)
            throw new InvalidDataException(string.Join(" | ", result.Arrangement.Diagnostics));
        return result.MaterialRegions;
    }

    private static Removal Describe(PrismaticSectionRegion region, Dictionary<string, PrismaticProfileOperation> operations)
    {
        var owners = region.Holes.Prepend(region.Outer).SelectMany(p => p.Loops.Single().Segments)
            .Select(s => s.Provenance.ComposeOrigin?.Operation).OfType<string>().Distinct().Order(StringComparer.Ordinal)
            .Select(name => operations[name]).ToArray();
        var boundaries = owners.Select(o => new Boundary(o.Name, o.SemanticFeatureKind ?? o.Intent.ToString(), o.SemanticFeatureId)).ToArray();
        var kind = owners.Length == 0 ? "Layer" :
            owners.All(o => o.Intent != PrismaticProfileIntent.Remove) ? "Exterior" :
            owners.All(o => o.SemanticFeatureKind == "Pocket") ? "Pocket" :
            owners.All(o => o.SemanticFeatureKind?.StartsWith("Hole<", StringComparison.Ordinal) == true) ? "Hole" : "Other";
        return new(kind, boundaries, region);
    }

    // SVG paths in model XY, with Y flipped only by the viewer. Split full circles at the antipode.
    internal static string PathData(PrismaticSectionRegion region)
    {
        var path = new StringBuilder();
        static string Point((double X, double Y) p) => FormattableString.Invariant($"{p.X:R} {p.Y:R}");
        foreach (var profile in region.Holes.Prepend(region.Outer))
        {
            bool first = true;
            foreach (var segment in profile.Loops.Single().Segments)
            {
                switch (segment.Geometry)
                {
                    case LineArcLineSegment2D line:
                        if (first) path.Append('M').Append(Point(line.Start));
                        path.Append('L').Append(Point(line.End));
                        break;
                    case LineArcCircularArc2D arc:
                        Arc(arc.Center, arc.Radius, arc.StartAngleRadians, arc.SweepAngleRadians);
                        break;
                    case LineArcFullCircle2D circle:
                        Arc(circle.Center, circle.Radius, 0, Math.Tau);
                        break;
                    default:
                        throw new InvalidDataException($"Unsupported boundary {segment.Geometry.GetType().Name}. Expected lines and circular arcs.");
                }
                first = false;
            }
            path.Append('Z');

            void Arc((double X, double Y) c, double r, double start, double sweep)
            {
                string At(double a) => Point((c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)));
                if (first) path.Append('M').Append(At(start));
                int count = Math.Abs(sweep) > Math.PI ? 2 : 1;
                for (int i = 1; i <= count; i++)
                    path.Append(CultureInfo.InvariantCulture, $"A{r:R} {r:R} 0 0 {(sweep > 0 ? 1 : 0)} {At(start + sweep * i / count)}");
            }
        }
        return path.ToString();
    }
}
