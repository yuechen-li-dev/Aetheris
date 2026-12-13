using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.Lowering;
using Aetheris.Kernel.Firmament.ParsedModel;

namespace Aetheris.Kernel.Firmament.Compatibility.V1;

/// <summary>One-way source conversion. Never executes a V1 boolean or writes the input.</summary>
public static class FirmamentBooleanMigration
{
    internal static KernelDiagnostic Retired(string operation) =>
        new(KernelDiagnosticCode.NotImplemented, KernelDiagnosticSeverity.Error,
            $"V1 operation '{operation}' is retired. Run 'aetheris migrate input.firmament --output converted.firmament' for box/cylinder add and subtract, or rewrite the operation in V2.",
            "Firmament.V1.BooleanRetired");

    public static KernelResult<string> Rewrite(string source)
    {
        var parsed = new LegacyFirmamentV1SourceReader().ReadAuto(source);
        if (!parsed.IsSuccess) return KernelResult<string>.Failure(parsed.Diagnostics);
        var doc = parsed.Value;
        if (doc.Model.Units != "mm") return Refuse($"units '{doc.Model.Units}' (expected mm)");
        if (!Identifier(doc.Model.Name)) return Refuse($"model name '{doc.Model.Name}'");
        if (doc.Schema is not null || doc.Pmi is not null) return Refuse("schema or PMI (transfer these explicitly)");
        var ops = doc.Ops.Entries;
        if (ops.FirstOrDefault(op => op.KnownKind == FirmamentKnownOpKind.Intersect) is { } intersection)
            return Refuse($"operation '{intersection.OpName}'");
        if (ops.Count < 2) return Refuse("expected a stock and an add or subtract operation");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var profiles = new List<string>();
        var features = new List<string>();
        string? previous = null;
        double min = 0, max = 0;
        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            var fields = op.RawFields;
            var id = fields.GetValueOrDefault("id", "");
            if (!Identifier(id) || !ids.Add(id)) return Refuse($"missing, invalid or duplicate feature id '{id}'");
            var action = i == 0 ? "Base" : op.OpName switch { "add" => "Add", "subtract" => "Remove", _ => null };
            if (action is null) return Refuse($"operation '{op.OpName}' on '{id}'");
            var shape = op.OpName;
            if (i > 0)
            {
                var target = action == "Add" ? "to" : "from";
                if (fields.GetValueOrDefault(target) != previous) return Refuse($"branched or missing '{target}' on '{id}'");
                if (!fields.TryGetValue("with", out var raw)) return Refuse($"missing tool on '{id}'");
                if (fields.Keys.FirstOrDefault(x => x is not ("op" or "id" or "place" or "with") && x != target) is { } key)
                    return Refuse($"field '{key}' on '{id}'");
                var tool = FirmamentPrimitiveLowerer.ParseTool(raw);
                shape = tool.OpName;
                fields = tool.RawFields;
            }
            if (shape is not ("box" or "cylinder")) return Refuse($"'{shape}' on '{id}' (expected box or cylinder)");
            foreach (var key in fields.Keys)
                if (key != "op" && !(i == 0 && key == "id") &&
                    !(shape == "box" ? key == "size" : key is "radius" or "height"))
                    return Refuse($"field '{key}' on '{id}'");

            double x = 0, y = 0, z = 0;
            if (op.Placement is { } place)
            {
                // V1 sometimes translated the result instead of the tool, notably
                // for offset cylinders. Never guess which solid the author meant.
                if (i == 0 || (shape == "cylinder" && action == "Remove") ||
                    place is not { On: FirmamentParsedPlacementOriginAnchor, Offset.Count: 3, UnknownFields.Count: 0,
                        OnFace: null, CenteredOn: null, AroundAxis: null, RadialOffset: null, AngleDegrees: null })
                    return Refuse($"placement of '{id}' (recreate its position explicitly in V2)");
                (x, y, z) = (place.Offset[0], place.Offset[1], place.Offset[2]);
            }
            var center = $"[{Mm(x)}, {Mm(y)}]";
            var section = $"Section{i}";
            double height;
            if (shape == "box")
            {
                if (!fields.TryGetValue("size", out var size) || !TrySize(size, out var dims))
                    return Refuse($"invalid size on '{id}'");
                height = dims[2];
                profiles.Add($"  Profile {section} = Rect2 {{ center: {center}; size: [{Mm(dims[0])}, {Mm(dims[1])}] }}");
            }
            else
            {
                if (!Positive(fields.GetValueOrDefault("height", ""), out height) ||
                    !Positive(fields.GetValueOrDefault("radius", ""), out var radius)) return Refuse($"invalid cylinder on '{id}'");
                profiles.Add($"  Profile {section} = Circle2 {{ center: {center}; radius: {Mm(radius)} }}");
            }

            // A placed first union consumes the published (bottom-anchored) stock.
            // Otherwise V1 used the centred primitive. Placed box tools start at z.
            var bottom = i == 0 ? ops[1] is { OpName: "add", Placement: not null } : op.Placement is not null;
            var from = bottom ? z : -height / 2;
            var to = bottom ? z + height : height / 2;
            if (action == "Remove")
            {
                from = double.Max(min, from);
                to = double.Min(max, to);
                if (from >= to) return Refuse($"'{id}' misses the stock");
            }
            else
            {
                min = i == 0 ? from : double.Min(min, from);
                max = i == 0 ? to : double.Max(max, to);
            }
            features.Add($"    {action} {id} {{ profile: {section}; from: {Mm(from)}; to: {Mm(to)} }}");
            previous = id;
        }
        var output = $"Model {doc.Model.Name} {{\n  units: mm\n{string.Join('\n', profiles)}\n  Compose Body {{\n{string.Join('\n', features)}\n  }}\n}}\n";
        var verified = FirmamentBuildAndExport.CompileSource(output);
        if (!verified.IsSuccess) return KernelResult<string>.Failure(verified.Diagnostics);
        if (verified.Value.RuntimeBody is not { } body) return Refuse("a result without a solid");
        var original = BrepMassProperties.Evaluate(body);
        if (!original.IsEnclosed || !original.IsOrientationConsistent || !(original.SignedVolume > 0))
            return Refuse($"'{previous}' because the converted body failed solid validation. {original.Diagnostics.FirstOrDefault()}");

        // STEP import can repair a disconnected loop. Check both sides independently.
        var replay = Step242Importer.ImportBody(verified.Value.StepText);
        if (!replay.IsSuccess) return KernelResult<string>.Failure(replay.Diagnostics);
        var roundTrip = BrepMassProperties.Evaluate(replay.Value);
        const double relativeVolumeTolerance = 1e-4;
        if (!roundTrip.IsEnclosed || !roundTrip.IsOrientationConsistent ||
            !(double.Abs(original.SignedVolume - roundTrip.SignedVolume) <= relativeVolumeTolerance * original.SignedVolume))
            return Refuse($"'{previous}' because STEP replay changed the solid or volume");
        return KernelResult<string>.Success(output);
    }

    private static bool Identifier(string value) => Regex.IsMatch(value, @"\A[A-Za-z_][A-Za-z_0-9]*\z");
    private static string Mm(double value) => value.ToString("R", CultureInfo.InvariantCulture) + "mm";
    private static bool Positive(string raw, out double value) =>
        FirmamentPrimitiveToolParsing.TryParseScalar(raw, out value) && double.IsFinite(value) && value > 0;

    private static bool TrySize(string raw, out double[] dimensions)
    {
        dimensions = new double[3];
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var arr = doc.RootElement;
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() != 3) return false;
            for (var i = 0; i < 3; i++)
                if (!Positive(arr[i].ToString(), out dimensions[i])) return false;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static KernelResult<string> Refuse(string reason) => KernelResult<string>.Failure([
        new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
            $"Cannot migrate {reason}. Rewrite this model explicitly in V2.", "Firmament.V1.Migration")]);
}
