using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Continuum.Backends.Sdf;

public sealed record CirVisualTsProgram(string StructuralHash, string FieldSource, SdfBounds Bounds)
{
    // The admitted rigid primitive/Boolean family is 1-Lipschitz in source units.
    // This is an exterior stepping bound, not a promise of exact Euclidean distance.
    public bool ConservativeExteriorStep { get; internal init; }
    // Optional packed float4 arguments for a display program. The standalone
    // lowering remains self-contained for non-Telos consumers.
    public IReadOnlyList<float>? Parameters { get; init; }
    /// <summary>Generated source is output: any terms, under the additional permission in LICENSING.md.</summary>
    public string SourceLicense => "LicenseRef-Aetheris-Output";
}

public sealed record CirVisualTsLoweringResult(CirVisualTsProgram? Program, string? FallbackReason)
{
    public bool Success => Program is not null;
}

/// <summary>Specializes the existing CIR tape into Visual TypeScript source. No shader-side tape interpreter.</summary>
public static class CirVisualTsLowerer
{
    public const string CompatibilityVersion = "cir-visual-ts/2";

    public static CirVisualTsLoweringResult Lower(SdfNode root) => Lower(root, false);

    public static CirVisualTsLoweringResult LowerForDisplay(SdfNode root) => Lower(root, true);

    public static string Identity(string field, IReadOnlyList<float>? parameters)
    {
        var content = CompatibilityVersion + "\n" + field;
        if (parameters is not null)
            content += "\n" + string.Join(",", parameters.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
    }

    private static CirVisualTsLoweringResult Lower(SdfNode root, bool parameterize)
    {
        ArgumentNullException.ThrowIfNull(root);
        string? rejection = Validate(root);
        if (rejection is not null)
        {
            return new(null, rejection);
        }
        SdfTape tape = SdfTapeLowerer.Lower(root);
        var source = new StringBuilder();
        var parameters = new List<float>();
        string Argument(double value)
        {
            if (!parameterize) return Literal(value);
            // Assign by operand position. Equal dimensions can vary independently.
            int index = parameters.Count;
            parameters.Add((float)value);
            return $"q{index / 4}.{"xyzw"[index % 4]}";
        }
        foreach (SdfTapeInstruction instruction in tape.Instructions)
        {
            string value = instruction.OpCode switch
            {
                SdfTapeOpCode.Min => $"Min(v{instruction.InputA}, v{instruction.InputB})",
                SdfTapeOpCode.Max => $"Max(v{instruction.InputA}, v{instruction.InputB})",
                SdfTapeOpCode.Neg => $"-v{instruction.InputA}",
                _ => EmitPrimitive(source, tape, instruction, Argument),
            };
            source.AppendLine($"    let v{instruction.DestSlot}: f32 = {value};");
        }
        source.AppendLine($"    return v{tape.OutputSlot};");
        source.AppendLine("}");
        if (parameters.Count > 512 || parameters.Any(v => !float.IsFinite(v)))
            return new(null, "cir-display-parameter-budget");
        while (parameters.Count % 4 != 0) parameters.Add(0);
        var arguments = string.Concat(Enumerable.Range(0, parameters.Count / 4).Select(i => $"q{i}: float4, "));
        source.Insert(0, $"export function Field({arguments}x: f32, y: f32, z: f32): f32 {{\n");
        string field = source.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        var values = parameterize ? parameters.AsReadOnly() : null;
        return new(new CirVisualTsProgram(Identity(field, values), field, root.Bounds)
        {
            Parameters = values,
            ConservativeExteriorStep = true,
        }, null);
    }

    private static string? Validate(SdfNode node)
    {
        // The X0 numerical range is explicit; broader CIR occupancy capability alone is not admission.
        bool Positive(double value) => double.IsFinite(value) && value >= 0.00001 && value <= 1_000_000;
        switch (node)
        {
            case SdfProfileExtrusionNode:
            case SdfSphereNode sphere when Positive(sphere.Radius):
            case SdfCylinderNode cylinder when Positive(cylinder.Radius) && Positive(cylinder.Height):
            case SdfBoxNode box when Positive(box.Width) && Positive(box.Height) && Positive(box.Depth):
            case SdfTorusNode torus when Positive(torus.MinorRadius) && Positive(torus.MajorRadius) && torus.MajorRadius >= torus.MinorRadius:
            case SdfConeNode cone when Positive(cone.Height) && cone.BottomRadius >= 0 && cone.TopRadius >= 0
                && Positive(Math.Max(cone.BottomRadius, cone.TopRadius)):
                return null;
            case SdfTransformNode transformed:
                if (!transformed.Transform.IsRigid())
                {
                    return "cir-display-transform-not-rigid: affine fields do not preserve the X0 distance-step bound.";
                }
                if (transformed.Transform.ToRowMajor().Any(value => !double.IsFinite(value) || Math.Abs(value) > 1_000_000))
                {
                    return "cir-display-transform-out-of-range";
                }
                return Validate(transformed.Child);
            case SdfUnionNode union:
                return Validate(union.Left) ?? Validate(union.Right);
            case SdfIntersectNode intersection:
                return Validate(intersection.Left) ?? Validate(intersection.Right);
            case SdfSubtractNode subtraction:
                return Validate(subtraction.Left) ?? Validate(subtraction.Right);
            default:
                return "cir-display-field-unqualified: unsupported node or invalid X0 primitive dimensions.";
        }
    }

    private static string EmitPrimitive(StringBuilder source, SdfTape tape, SdfTapeInstruction instruction, Func<double, string> argument)
    {
        int index = instruction.PayloadIndex;
        Transform3D inverse = instruction.OpCode switch
        {
            SdfTapeOpCode.EvalProfileExtrusion => tape.ProfilePayloads[index].InverseTransform,
            SdfTapeOpCode.EvalSphere => tape.SpherePayloads[index].InverseTransform,
            SdfTapeOpCode.EvalCylinder => tape.CylinderPayloads[index].InverseTransform,
            SdfTapeOpCode.EvalCone => tape.ConePayloads[index].InverseTransform,
            SdfTapeOpCode.EvalTorus => tape.TorusPayloads[index].InverseTransform,
            SdfTapeOpCode.EvalBox => tape.BoxPayloads[index].InverseTransform,
            _ => throw new InvalidOperationException("CIR tape operation has no qualified display lowering."),
        };
        double[] matrix = inverse.ToRowMajor();
        string prefix = $"p{instruction.DestSlot}";
        for (int axis = 0; axis < 3; axis++)
        {
            source.AppendLine($"    let {prefix}{axis}: f32 = x * {argument(matrix[axis])} + y * {argument(matrix[4 + axis])} + z * {argument(matrix[8 + axis])} + {argument(matrix[12 + axis])};");
        }
        string x = prefix + "0";
        string y = prefix + "1";
        string z = prefix + "2";
        string radial = $"Sqrt({x} * {x} + {y} * {y})";
        switch (instruction.OpCode)
        {
            case SdfTapeOpCode.EvalProfileExtrusion:
                return EmitProfile(source, tape.ProfilePayloads[index].Profile, prefix, x, y, z, argument);
            case SdfTapeOpCode.EvalSphere:
                return $"Sqrt({x} * {x} + {y} * {y} + {z} * {z}) - {argument(tape.SpherePayloads[index].Radius)}";
            case SdfTapeOpCode.EvalTorus:
                var torus = tape.TorusPayloads[index];
                source.AppendLine($"    let {prefix}r: f32 = {radial} - {argument(torus.MajorRadius)};");
                return $"Sqrt({prefix}r * {prefix}r + {z} * {z}) - {argument(torus.MinorRadius)}";
            case SdfTapeOpCode.EvalCylinder:
                var cylinder = tape.CylinderPayloads[index];
                source.AppendLine($"    let {prefix}r: f32 = {radial} - {argument(cylinder.Radius)};");
                source.AppendLine($"    let {prefix}h: f32 = Abs({z}) - {argument(cylinder.Height * 0.5)};");
                source.AppendLine($"    let {prefix}a: f32 = Max({prefix}r, 0.0);");
                source.AppendLine($"    let {prefix}b: f32 = Max({prefix}h, 0.0);");
                return $"Sqrt({prefix}a * {prefix}a + {prefix}b * {prefix}b) + Min(Max({prefix}r, {prefix}h), 0.0)";
            case SdfTapeOpCode.EvalBox:
                var box = tape.BoxPayloads[index];
                source.AppendLine($"    let {prefix}a: f32 = Abs({x}) - {argument(box.Width * 0.5)};");
                source.AppendLine($"    let {prefix}b: f32 = Abs({y}) - {argument(box.Height * 0.5)};");
                source.AppendLine($"    let {prefix}c: f32 = Abs({z}) - {argument(box.Depth * 0.5)};");
                source.AppendLine($"    let {prefix}u: f32 = Max({prefix}a, 0.0);");
                source.AppendLine($"    let {prefix}v: f32 = Max({prefix}b, 0.0);");
                source.AppendLine($"    let {prefix}w: f32 = Max({prefix}c, 0.0);");
                return $"Sqrt({prefix}u * {prefix}u + {prefix}v * {prefix}v + {prefix}w * {prefix}w) + Min(Max({prefix}a, Max({prefix}b, {prefix}c)), 0.0)";
            case SdfTapeOpCode.EvalCone:
                // Same capped-frustum formula as SdfConeNode/SdfTape, expressed as straight-line typed locals.
                var cone = tape.ConePayloads[index];
                source.AppendLine($"    let {prefix}r: f32 = {radial};");
                source.AppendLine($"    var {prefix}cap: f32 = {argument(cone.TopRadius)};");
                source.AppendLine($"    if ({z} < 0.0) {{ {prefix}cap = {argument(cone.BottomRadius)}; }}");
                double delta = cone.TopRadius - cone.BottomRadius;
                source.AppendLine($"    let {prefix}a: f32 = {prefix}r - Min({prefix}r, {prefix}cap);");
                source.AppendLine($"    let {prefix}b: f32 = Abs({z}) - {argument(cone.Height * 0.5)};");
                source.AppendLine($"    let {prefix}h: f32 = Clamp((({argument(cone.TopRadius)} - {prefix}r) * {argument(delta)} + ({argument(cone.Height * 0.5)} - {z}) * {argument(cone.Height)}) / {argument(delta * delta + cone.Height * cone.Height)}, 0.0, 1.0);");
                source.AppendLine($"    let {prefix}c: f32 = {prefix}r - {argument(cone.TopRadius)} + {argument(delta)} * {prefix}h;");
                source.AppendLine($"    let {prefix}d: f32 = {z} - {argument(cone.Height * 0.5)} + {argument(cone.Height)} * {prefix}h;");
                source.AppendLine($"    var {prefix}sign: f32 = 1.0;");
                source.AppendLine($"    if ({prefix}c < 0.0 && {prefix}b < 0.0) {{ {prefix}sign = -1.0; }}");
                return $"{prefix}sign * Sqrt(Min({prefix}a * {prefix}a + {prefix}b * {prefix}b, {prefix}c * {prefix}c + {prefix}d * {prefix}d))";
            default:
                throw new InvalidOperationException("CIR tape primitive has no qualified display lowering.");
        }
    }

    // Mirror SdfProfileExtrusionNode on the same canonical spans. Distance is
    // unsigned until all half-open crossings (including inner loops) are counted.
    private static string EmitProfile(StringBuilder source, SdfProfileExtrusionNode profile,
        string prefix, string x, string y, string z, Func<double, string> F)
    {
        void Write(string line) => source.AppendLine("    " + line);
        var min = prefix + "min";
        var sign = prefix + "sign";
        Write($"var {min}: f32 = 1.0e30;");
        Write($"var {sign}: f32 = 1.0;");
        for (var i = 0; i < profile.Spans.Count; i++)
        {
            var span = profile.Spans[i];
            var (a, b, c, r) = span;
            var key = $"{prefix}s{i}";
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            string Bind(string name, string expression)
            {
                Write($"let {key}{name}: f32 = {expression};");
                return key + name;
            }
            var px = Bind("x", $"{x} - {F(a.X)}");
            var py = Bind("y", $"{y} - {F(a.Y)}");
            string crosses;
            if (r == 0)
            {
                var t = Bind("t", $"Clamp(({px} * {F(dx)} + {py} * {F(dy)}) / {F(dx * dx + dy * dy)}, 0.0, 1.0)");
                var u = Bind("u", $"{px} - {t} * {F(dx)}");
                var v = Bind("v", $"{py} - {t} * {F(dy)}");
                Write($"{min} = Min({min}, {u} * {u} + {v} * {v});");
                crosses = $"{px} * {F(dy)} < {py} * {F(dx)}";
            }
            else
            {
                var u = Bind("u", $"{x} - {F(c.X)}");
                var v = Bind("v", $"{y} - {F(c.Y)}");
                var dr = Bind("r", $"Sqrt({u} * {u} + {v} * {v}) - {F(r)}");
                var side = span.Right ? 1 : -1;
                var start = $"{F(side * (a.X - c.X))} * {v} - {F(side * (a.Y - c.Y))} * {u}";
                var end = $"{F(side * (b.X - c.X))} * {v} - {F(side * (b.Y - c.Y))} * {u}";
                var qx = Bind("b", $"{x} - {F(b.X)}");
                var qy = Bind("c", $"{y} - {F(b.Y)}");
                Write($"var {key}d: f32 = Min({px} * {px} + {py} * {py}, {qx} * {qx} + {qy} * {qy});");
                Write($"if ({start} >= 0.0 && {end} <= 0.0) {{ {key}d = {dr} * {dr}; }}");
                Write($"{min} = Min({min}, {key}d);");
                crosses = span.Right ? $"{u} < 0.0 || {dr} < 0.0" : $"{u} < 0.0 && {dr} > 0.0";
            }
            if (dy > 0)
                Write($"if ({y} >= {F(a.Y)} && {y} < {F(b.Y)} && ({crosses})) {{ {sign} = -{sign}; }}");
        }
        Write($"let {prefix}d: f32 = {sign} * Sqrt({min});");
        Write($"let {prefix}h: f32 = Max({F(profile.Bounds.Min.Z)} - {z}, {z} - {F(profile.Bounds.Max.Z)});");
        Write($"let {prefix}a: f32 = Max({prefix}d, 0.0);");
        Write($"let {prefix}b: f32 = Max({prefix}h, 0.0);");
        return $"Sqrt({prefix}a * {prefix}a + {prefix}b * {prefix}b) + Min(Max({prefix}d, {prefix}h), 0.0)";
    }

    private static string Literal(double value)
        => value.ToString("0.0###############################", CultureInfo.InvariantCulture);
}
