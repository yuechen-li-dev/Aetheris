using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Continuum.Backends.Sdf;

namespace Aetheris.Kernel.Firmament;

/// <summary>Compiler-owned display eligibility. The field never owns engineering topology.</summary>
public sealed record FirmamentCirRetention(string DefinitionId, string Qualification, string? FallbackReason,
    string? StructuralIdentity, string? FieldSource, double[]? MinimumMm, double[]? MaximumMm)
{
    public const string Version = "aetheris/cir-retention/1";
    public string Schema => Version;
    public IReadOnlyList<float>? Parameters { get; init; }
    [JsonIgnore] public SdfNode? RuntimeRoot { get; init; }
    // Display eligibility alone is not proof of occupied-volume parity. The
    // exporter grants this only when the same single primitive produced STEP.
    [JsonIgnore] public bool RuntimeRootIsExportedPrimitive { get; init; }

    // Admit the complete final boundary only. Bound specialized shader size even
    // for dense perforations (six planes and up to sixteen single-wall holes).
    internal static FirmamentCirRetention? FromDrilledStock(Core.Brep.BrepBody body, string step) =>
        body.Topology.Faces.Take(23).Count() <= 22 && Execution.FirmamentManifoldChecker.IsManifold(body)
            && BrepSdfVolumeLowering.AuthoredPlateDisplay(body) is { } root
            ? FromRoot(root, step) : null;

    internal static FirmamentCirRetention? FromExtrusion(LineArcProfileExtrudeResult emitted, ResolvedProfile2D profile, string step)
    {
        var body = emitted.Body!;
        if (profile.Draft is not null || profile.Ends is not null || emitted.BRepPlan is not { Construction: var construction } plan
            || plan.Faces.Count != body.Topology.Faces.Count() || !Execution.FirmamentManifoldChecker.IsManifold(body))
            return null;
        return FromSection(construction.Loops, construction.Frame, construction.LocalStartDepth, construction.LocalEndDepth, step);
    }

    private static FirmamentCirRetention? FromSection(IReadOnlyList<LineArcProfileLoop2D> loops,
        ConstructionPlane frame, double from, double to, string step)
    {
        if (loops.Sum(l => l.Curves.Count) > 32) return null;
        var section = new List<SdfProfileEdge[]>();
        foreach (var loop in loops)
        {
            var edges = new List<SdfProfileEdge>();
            foreach (var curve in loop.Curves)
            {
                switch (curve)
                {
                    case LineArcLineSegment2D l: edges.Add(new SdfProfileLine(l.Start, l.End)); break;
                    case LineArcCircularArc2D a: edges.Add(new SdfProfileArc(a.Center, a.Radius, a.StartAngleRadians, a.SweepAngleRadians)); break;
                    case LineArcFullCircle2D c: edges.Add(new SdfProfileArc(c.Center, c.Radius, 0, Math.Tau)); break;
                    default: return null;
                }
            }
            section.Add(edges.ToArray());
        }
        if (SdfProfileExtrusionNode.TryCreate(section, from, to) is not { } prism) return null;
        var (x, y, z, o) = (frame.AxisX, frame.AxisY, frame.AxisZ, frame.Origin);
        Transform3D transform;
        try
        {
            transform = Transform3D.FromRowMajor([x.X,x.Y,x.Z,0, y.X,y.Y,y.Z,0, z.X,z.Y,z.Z,0, o.X,o.Y,o.Z,1]);
        }
        catch (ArgumentException) { return null; }
        return FromRoot(new SdfTransformNode(prism, transform), step);
    }

    internal static FirmamentCirRetention FromRoot(SdfNode? root, string step, bool exportedPrimitive = false)
    {
        var definition = "definition:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(step)))[..16].ToLowerInvariant();
        if (root is null) return new(definition, "mesh", "no-qualified-cir-mirror", null, null, null, null);
        var display = CirVisualTsLowerer.LowerForDisplay(root);
        if (!display.Success) return new(definition, "mesh", display.FallbackReason, null, null, null, null)
            { RuntimeRoot = root, RuntimeRootIsExportedPrimitive = exportedPrimitive };
        var program = display.Program!;
        return new(definition, "cir-qualified", null, program.StructuralHash, program.FieldSource,
            [program.Bounds.Min.X, program.Bounds.Min.Y, program.Bounds.Min.Z],
            [program.Bounds.Max.X, program.Bounds.Max.Y, program.Bounds.Max.Z])
            { Parameters = program.Parameters, RuntimeRoot = root, RuntimeRootIsExportedPrimitive = exportedPrimitive };
    }
}
