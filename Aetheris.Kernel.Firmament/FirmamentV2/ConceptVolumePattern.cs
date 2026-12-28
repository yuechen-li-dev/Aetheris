using System.Globalization;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary><c>Radial Pattern</c> of a volume of a Concept Struct. The volume stays, and its turned copies are the sites of the pattern.</summary>
internal static class ConceptVolumePattern
{
    internal static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
        { "Sphere", "Box", "Cylinder", "Cone", "Frustum", "Torus" };

    internal static (string Source, IReadOnlyList<FirmamentV2RadialInstance> Instances)? Turn(DeclarationSyntax pattern, DeclarationSyntax layout, string seedName,
        IReadOnlyList<DeclarationSyntax> declarations, SemanticSymmetryTransform.Axis about, int count, double step,
        Func<ExpressionSyntax, ExpressionSyntax>? bind, List<string> diagnostics)
    {
        var name = pattern.Name!.Text;
        (string, IReadOnlyList<FirmamentV2RadialInstance>)? Reject(string code, string message)
        { diagnostics.Add($"{SemanticSymmetryAuthoring.Prefix}{code}:{name}: {message}"); return null; }
        var seed = layout.Body!.Statements.OfType<DeclarationSyntax>().Single(d => d.Name?.Text == seedName);
        var kind = seed.Type.Name.Text;
        var read = new FirmamentSyntaxFields(seed, diagnostics, "mm", bind);
        var axis = kind is "Sphere" or "Box" ? null : AxisValueAuthoring.Read(AxisValueAuthoring.Find(declarations, read.Word("Axis"), seed), diagnostics, bind);
        double[] centre = [], low = [], high = [];
        if (kind == "Sphere" ? !read.Vector("Center", "mm", out centre) || centre.Length != 3
            : kind == "Box" ? !read.Vector("Min", "mm", out low) || !read.Vector("Max", "mm", out high) || low.Length != 3 || high.Length != 3
            : axis is null)
            return Reject("radial-volume-invalid", $"The position of {kind} '{seedName}' must be known where it is patterned.");
        // The fields that say where the volume is are written anew. All others, sizes and stations, are kept as they are.
        string[] placed = kind switch { "Sphere" => ["Center"], "Box" => ["Min", "Max"], _ => ["Axis"] };
        var kept = seed.Body!.Statements.Where(s => s is not FieldSyntax f || !placed.Any(p => FirmamentSyntaxFields.SameField(f.Name.Text, p))).ToArray();
        var output = new List<string>(); var instances = new List<FirmamentV2RadialInstance>();
        for (var i = 0; i < count; i++)
        {
            var id = "Instance" + i.ToString(CultureInfo.InvariantCulture); var theta = i * step;
            Point3D At(double[] p) => SemanticSymmetryTransform.Rotate(new Point3D(p[0], p[1], p[2]), about, theta);
            string position; Point3D where;
            if (kind == "Sphere") position = $"Center: {Length(where = At(centre))}";
            else if (kind == "Box")
            {
                Vector3D[] sides = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
                if (sides.Select(s => SemanticSymmetryTransform.Rotate(s, about, theta)).Any(v => double.Max(double.Abs(v.X), double.Max(double.Abs(v.Y), double.Abs(v.Z))) < 1 - 1e-9))
                    return Reject("radial-box-turned", $"A Box keeps its sides along X, Y and Z, and {id} would stand at an angle. Use quarter turns, or a Cylinder.");
                var (a, b) = (At(low), At(high)); where = a + (b - a) * 0.5;
                position = $"Min: {Length(new(double.Min(a.X, b.X), double.Min(a.Y, b.Y), double.Min(a.Z, b.Z)))}; Max: {Length(new(double.Max(a.X, b.X), double.Max(a.Y, b.Y), double.Max(a.Z, b.Z)))}";
            }
            else
            {
                where = SemanticSymmetryTransform.Rotate(axis!.Origin, about, theta);
                position = $"Axis: Axis({Length(where)}, {Number(SemanticSymmetryTransform.Rotate(axis.Direction.ToVector(), about, theta))})";
            }
            output.Add($"{kind} {name}_{id} {{ PatternIdentity: {name}.{id}; {position}; {string.Join(" ", kept.Select(s => FirmamentSyntaxWriter.Statement(s)))} }}");
            instances.Add(new($"{name}.{id}", i, theta, where.X, where.Y, [seedName, $"Rotate({theta.ToString("R", CultureInfo.InvariantCulture)})", $"{name}.{id}"]));
        }
        return (AxisValueAuthoring.Lower($"Concept Struct Sites {{\n{string.Join("\n", output)}\n}}", diagnostics) is var text ? text[(text.IndexOf('{') + 1)..text.LastIndexOf('}')] : "", instances);

        static string F(double v) => (double.Abs(v) < 1e-12 ? 0d : v).ToString("0.################", CultureInfo.InvariantCulture);
        static string Length(Point3D p) => $"[{F(p.X)}mm, {F(p.Y)}mm, {F(p.Z)}mm]";
        static string Number(Vector3D v) => $"[{F(v.X)}, {F(v.Y)}, {F(v.Z)}]";
    }
}
