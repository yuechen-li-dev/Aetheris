using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>Transports a constant polygonal section along one planar circular arc.</summary>
public static class ProfileArcSweep
{
    private const double Tolerance = 1e-7;

    public sealed record BoundSweep(ResolvedConceptPath2D Path, ResolvedRevolve Revolution, double PathLength,
        double? WallThickness)
    {
        public string Name => Revolution.Name;
        public string Profile => Revolution.Profile.Name;
    }

    /// <summary>Returns null for the existing circular diameter form.</summary>
    public static KernelResult<BoundSweep>? TryParse(string source)
    {
        source = FirmamentSourceSpelling.Normalize(source);
        var syntax = FirmamentSyntaxParser.Parse(source);
        var declarations = FirmamentV2Parser.MechanicalDeclarations(syntax.Document.Statements).ToArray();
        var sweeps = declarations.Where(d => d.Type.Name.Text == "Sweep").ToArray();
        if (!sweeps.Any(d => d.Type.Arguments.Count > 0 || d.Body?.Statements.OfType<FieldSyntax>()
                .Any(field => FirmamentSyntaxFields.SameField(field.Name.Text, "Profile")) == true))
            return null;

        if (!syntax.IsSuccess) return Fail(syntax.Diagnostics.Select(d => d.Code + ": " + d.Message));
        if (sweeps is not [var sweep] || sweep.Name is null || sweep.Body is null || sweep.Modifiers.Count > 0)
            return Fail("declaration-invalid", "Use one named Sweep with a body.");

        var diagnostics = new List<string>();
        FirmamentV2Parser.BindMaterialDomainScope(syntax.Document, "Sweep", diagnostics);
        if (diagnostics.Count > 0) return Fail(diagnostics);
        if (declarations.Any(d => d.Type.Name.Text == "Pmi"))
            return Fail("pmi-unsupported", "Sweep does not yet export semantic PMI.");

        var hollow = sweep.Type.Arguments.Count > 0;
        if (hollow && (sweep.Type.Arguments is not [var policy] || policy.Name is not null
            || policy.Default is not null || FirmamentSyntaxValues.Reference(policy.Value) != "Hollow"))
            return Fail("policy-unsupported", "The supported Sweep policy is Hollow.");

        var values = new FirmamentCompileTimeValues(source);
        var fields = new FirmamentSyntaxFields(sweep, diagnostics, bind: values.NominalExpression);
        var pathName = fields.Word("Path");
        var profileName = fields.Word("Profile");
        var thicknessValue = fields.Take("WallThickness");
        var thickness = 0d;
        fields.Complete();
        if (diagnostics.Count > 0) return Fail(diagnostics);
        if (pathName is null || profileName is null)
            return Fail("profile-input-required", "A profile sweep requires Path and Profile.");
        if (hollow && (!FirmamentSyntaxValues.TryMeasure(thicknessValue, "mm", out thickness) || !(thickness > Tolerance)))
            return Fail("wall-thickness-invalid", "Sweep<Hollow> needs a WallThickness above the geometric tolerance.");
        if (!hollow && thicknessValue is not null)
            return Fail("wall-thickness-needs-hollow", "Use Sweep<Hollow> for WallThickness.");

        var pathDeclaration = FirmamentSyntaxTraversal.Declarations(syntax.Document)
            .FirstOrDefault(d => d.Type.Name.Text == "Path" && d.Name?.Text == pathName);
        var plane = pathDeclaration?.Clauses.FirstOrDefault(c => c.Kind == ClauseKind.On);
        if (plane is not null && FirmamentSyntaxValues.Reference(plane.Value) != "XY")
            return Fail("path-nonplanar", "A profile sweep currently uses a planar XY Path.");
        var path = ProfileAuthoringParser.ResolveConceptPathCore(source, pathName, out var pathDiagnostics, values);
        if (pathDiagnostics.Count > 0) return Fail(pathDiagnostics);
        if (path?.Segments is not [var bend] || bend.Geometry is not LineArcCircularArc2D arc
            || !(Math.Abs(arc.SweepAngleRadians) > Tolerance && Math.Abs(arc.SweepAngleRadians) < Math.Tau - Tolerance))
            return Fail("profile-path-unsupported", "A profile sweep currently requires one open circular Arc.");

        var profile = ProfileAuthoringParser.ResolveNamedProfileCore(source, profileName, new(StringComparer.Ordinal),
            out var profileDiagnostics, values);
        if (profileDiagnostics.Count > 0) return Fail(profileDiagnostics);
        if (profile is null || profile.Loops is not [{ IsOuter: true } outer]
            || outer.Segments.Any(segment => segment.Geometry is not LineArcLineSegment2D))
            return Fail("profile-section-unsupported", "Use one outer polygonal Profile. Sweep<Hollow> derives its inner loop.");
        var profileFrame = profile.EffectiveConstructionPlane;
        var xy = ConstructionPlane.WorldXY;
        if (profileFrame.Origin != xy.Origin || profileFrame.AxisX != xy.AxisX || profileFrame.AxisY != xy.AxisY)
            return Fail("profile-frame-unsupported", "Author the section in local XY. The path places it at the bend.");
        if (profile.Draft is not null || profile.Ends is not null)
            return Fail("profile-draft-unsupported", "The section must stay constant along the bend.");
        var validation = ResolvedProfile2DValidator.Validate(profile);
        if (!validation.IsValid) return Fail(validation.Diagnostics);
        var sides = outer.Segments.Select(segment => (LineArcLineSegment2D)segment.Geometry).ToArray();
        if (sides.Any(line => arc.Radius + line.Start.X <= Tolerance))
            return Fail("bend-radius-too-small", "The section must stay strictly outside the bend axis.");

        if (hollow)
        {
            if (sides.Where((line, i) => TurnsRight(line, sides[(i + 1) % sides.Length])).Any())
                return Fail("hollow-profile-nonconvex", "Sweep<Hollow> currently requires a convex polygonal profile.");
            if (!ProfileDraftOffset.TryOffset([new LineArcProfileLoop2D(sides, false)], thickness, out var inset, out var offsetError))
                return Fail("wall-offset-invalid", offsetError!);
            var inner = outer.Segments.Zip(inset[0].Curves.Cast<LineArcLineSegment2D>(), (sourceSegment, line) =>
                new ResolvedProfileSegment2D("Inner." + sourceSegment.Name, new LineArcLineSegment2D(line.End, line.Start),
                    sourceSegment.Provenance with
                    {
                        StableId = sourceSegment.Provenance.StableId + ":inner",
                        Derivation = "SweepWallOffset",
                        Reversed = !sourceSegment.Provenance.Reversed
                    })).Reverse().ToArray();
            profile = profile with { Loops = [outer, new("Inner", false, inner)] };
        }

        // Keep the section's X direction outward from the bend and its Y direction vertical.
        var name = sweep.Name.Text;
        var radial = Direction3D.Create(new Vector3D(Math.Cos(arc.StartAngleRadians), Math.Sin(arc.StartAngleRadians), 0d));
        var up = xy.AxisZ;
        var origin = new Point3D(arc.Center.X, arc.Center.Y, 0d) + radial.ToVector() * arc.Radius;
        var frame = new ConstructionPlane($"sweep:{name}:section", bend.StableId, origin, radial, up,
            Direction3D.Create(radial.ToVector().Cross(up.ToVector())), bend.StableId, "ProfileArcSweep");
        var axis = new ConceptIrAxisValue($"{bend.StableId}:axis", new(arc.Center.X, arc.Center.Y, 0d), new(0d, 0d, 1d), bend.StableId);
        var revolution = new ResolvedRevolve(name, profile with { ConstructionPlane = frame },
            axis.StableId, axis, arc.SweepAngleRadians, null, $"sweep:{name}");
        return KernelResult<BoundSweep>.Success(new(path, revolution,
            arc.Radius * Math.Abs(arc.SweepAngleRadians), hollow ? thickness : null));
    }

    private static bool TurnsRight(LineArcLineSegment2D first, LineArcLineSegment2D second) =>
        (first.End.X - first.Start.X) * (second.End.Y - second.Start.Y)
        < (first.End.Y - first.Start.Y) * (second.End.X - second.Start.X) - Tolerance;

    private static KernelResult<BoundSweep> Fail(string code, string message)
        => Fail([$"firmament-sweep-{code}: {message}"]);

    private static KernelResult<BoundSweep> Fail(IEnumerable<string> reasons)
        => KernelResult<BoundSweep>.Failure(reasons.Select(reason => new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed,
            KernelDiagnosticSeverity.Error, reason, "FirmamentV2.Sweep")).ToArray());
}
