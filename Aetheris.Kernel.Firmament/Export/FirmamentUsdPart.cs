using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Interchange;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.Kernel.Firmament.Export;

/// <summary>What a saved part reports about itself.</summary>
public sealed record FirmamentUsdSaveReport(string UsdPath, string ContentSha256, string? StepSha256, bool StepReproducible,
    string? StepNotReproducibleReason, int Faces, int SemanticEntries, bool SourceIncluded);

/// <summary>A part read back from its USDA file.</summary>
public sealed record FirmamentUsdPart(BrepUsdaHeader Header, BrepBody Body, SemanticTopologyCorrespondence? Correspondence,
    StoredStepExport? StepInputs, string? StepSha256, string ContentSha256, string? SourceText, string? SourceSha256)
{
    /// <summary>Writes the STEP the original build wrote, from the stored body and inputs.</summary>
    public KernelResult<string> ExportStep()
    {
        if (StepInputs is null || StepSha256 is null)
            return Failure("usd-step-not-reproducible: this file does not store the inputs of its STEP export.");
        var exported = StepInputs.Export(Body);
        if (!exported.IsSuccess) return exported;
        var sha = FirmamentUsdParts.Sha256(exported.Value);
        return sha == StepSha256 ? exported
            : Failure($"usd-step-hash-mismatch: the stored body exported {sha}, the file expects {StepSha256}.");
    }

    private static KernelResult<string> Failure(string message) => KernelResult<string>.Failure(
        [new Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic(Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticCode.ValidationFailed,
            Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error, message, "Firmament.Usd")]);
}

/// <summary>
/// Saves a built Firmament part as OpenUSD: a display mesh any USD tool reads,
/// plus the Aetheris layer that holds the exact B-rep, its semantic names, the
/// inputs of its STEP export and, when asked, the Firmament source.
/// </summary>
public static class FirmamentUsdParts
{
    private const string SourceScope = "AetherisSource";

    /// <summary>Builds the part as <c>aetheris build</c> does and writes its USDA file from the same build.</summary>
    public static KernelResult<(FirmamentBuildAndExportResult Build, FirmamentUsdSaveReport Usd)> Build(
        string sourcePath, string? stepOutputPath, string usdPath, bool includeSource)
    {
        KernelResult<FirmamentBuildAndExportResult> build;
        IReadOnlyList<Step242ExportCall> calls;
        using (var capture = Step242ExportCapture.Begin())
        {
            build = FirmamentBuildAndExport.Run(sourcePath, stepOutputPath);
            calls = capture.Calls;
        }
        if (!build.IsSuccess) return KernelResult<(FirmamentBuildAndExportResult, FirmamentUsdSaveReport)>.Failure(build.Diagnostics);
        var export = build.Value.Export;
        if (BodyOf(export.RuntimeBody, export.StepText, calls) is not { } body)
            return Failure<(FirmamentBuildAndExportResult, FirmamentUsdSaveReport)>(
                "usd-part-unsupported: this part's route keeps no in-memory body and its STEP was not written from one, so only its STEP file can be written.");

        var source = File.ReadAllText(Path.GetFullPath(sourcePath), Encoding.UTF8);
        var lockPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!, FirmamentDependencyLock.FileName);
        var lockText = File.Exists(lockPath) ? File.ReadAllText(lockPath, Encoding.UTF8) : null;
        try
        {
            var (text, report) = Write(body, export.RuntimeCorrespondence, export.StepText, calls,
                Path.GetFileNameWithoutExtension(sourcePath), source, lockText, includeSource, usdPath);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(usdPath))!);
            File.WriteAllText(usdPath, text, new UTF8Encoding(false));
            return KernelResult<(FirmamentBuildAndExportResult, FirmamentUsdSaveReport)>.Success((build.Value, report));
        }
        catch (InvalidDataException e)
        {
            return Failure<(FirmamentBuildAndExportResult, FirmamentUsdSaveReport)>(e.Message);
        }
    }

    /// <summary>Builds a part with <paramref name="build"/> while recording its STEP export, for hosts
    /// (the web runtime) that compile from memory and save OpenUSD later. Null when the build
    /// failed or its route keeps no in-memory body.</summary>
    public static (KernelResult<FirmamentStepExportResult> Build, FirmamentUsdPartState? Usd) Capture(
        Func<KernelResult<FirmamentStepExportResult>> build, string name, string source, string? lockText)
    {
        KernelResult<FirmamentStepExportResult> result;
        IReadOnlyList<Step242ExportCall> calls;
        using (var capture = Step242ExportCapture.Begin())
        {
            result = build();
            calls = capture.Calls;
        }
        return (result, result.IsSuccess && result.Value?.StepText is { } step && BodyOf(result.Value.RuntimeBody, step, calls) is { } body
            ? new FirmamentUsdPartState(body, result.Value.RuntimeCorrespondence, step, calls, name, source, lockText)
            : null);
    }

    /// <summary>The build's body, or, for routes that keep none (they write STEP and drop the
    /// body), the body of the single export call that wrote the build's STEP.</summary>
    private static BrepBody? BodyOf(BrepBody? runtimeBody, string stepText, IReadOnlyList<Step242ExportCall> calls) =>
        runtimeBody ?? (calls.Where(c => c.Text == stepText).ToArray() is [var only] ? only.Body : null);

    internal static (string Text, FirmamentUsdSaveReport Report) Write(BrepBody body, SemanticTopologyCorrespondence? correspondence,
        string stepText, IReadOnlyList<Step242ExportCall> calls, string name, string source, string? lockText, bool includeSource, string usdPath)
    {
        var columns = BrepColumnCodec.Encode(body);
        var bodySha = BrepUsda.ContentSha256(columns);
        SemanticColumns.Encode(columns, correspondence);

        // Keep the export call that wrote this build's STEP, and prove the stored
        // body and inputs write it again before claiming the file can.
        var stepSha = Sha256(stepText);
        string? reason = null;
        var call = calls.LastOrDefault(c => c.Text == stepText);
        if (call is null) reason = "the build's STEP was not written by a single body export";
        else if (BrepUsda.ContentSha256(BrepColumnCodec.Encode(call.Body)) != bodySha) reason = "the STEP was exported from a different body than the runtime body";
        else
        {
            var inputs = new StoredStepExport(call.SemanticPmi, call.Options);
            var probe = new BrepColumns();
            StepExportInputsCodec.Encode(probe, inputs);
            var restored = StepExportInputsCodec.Decode(probe)!;
            var again = restored.Export(BrepColumnCodec.Decode(BrepColumnCodec.Encode(body)));
            if (!again.IsSuccess || again.Value != stepText) reason = "the stored body and inputs did not write identical STEP";
            else StepExportInputsCodec.Encode(columns, inputs);
        }

        var header = new BrepUsdaHeader(BrepColumnCodec.FormatVersion, KernelVersion(), name, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sourceSha256"] = Sha256(source),
            ["lockSha256"] = lockText is null ? "" : Sha256(lockText),
            ["stepSha256"] = reason is null ? stepSha : "",
            ["stepNotReproducible"] = reason ?? "",
        });
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForMeshFile(body));
        var text = BrepUsda.Write(columns, header, prims =>
        {
            if (mesh.IsSuccess) DisplayMesh(prims, mesh.Value);
            if (includeSource) Source(prims, source, lockText);
        });
        var report = new FirmamentUsdSaveReport(usdPath, BrepUsda.ContentSha256(columns), reason is null ? stepSha : null, reason is null, reason,
            body.Topology.Faces.Count(), correspondence?.Descendants.Count ?? 0, includeSource);
        return (text, report);
    }

    public static KernelResult<FirmamentUsdPart> Read(string text)
    {
        try
        {
            var document = BrepUsda.Read(text);
            var body = BrepColumnCodec.Decode(document.Columns);
            var strings = document.Header.PartStrings;
            string? Value(string key) => strings.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
            var sourceScope = document.Layer?.Prims.SelectMany(p => p.Children).FirstOrDefault(c => c.Name == SourceScope);
            var sourceText = sourceScope?.Attributes.FirstOrDefault(a => a.Name == "aetheris:source:root")?.Value as string;
            return KernelResult<FirmamentUsdPart>.Success(new FirmamentUsdPart(document.Header, body, SemanticColumns.Decode(document.Columns),
                StepExportInputsCodec.Decode(document.Columns), Value("stepSha256"), document.ContentSha256, sourceText, Value("sourceSha256")));
        }
        catch (InvalidDataException e)
        {
            return Failure<FirmamentUsdPart>(e.Message);
        }
    }

    internal static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string KernelVersion() =>
        typeof(FirmamentUsdParts).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private static void DisplayMesh(StringBuilder text, DisplayTessellationResult mesh)
    {
        var points = new List<string>();
        var normals = new List<string>();
        var indices = new List<int>();
        var triangleFaces = new List<int>();
        foreach (var patch in mesh.FacePatches)
        {
            var offset = points.Count;
            points.AddRange(patch.Positions.Select(p => $"({F(p.X)}, {F(p.Y)}, {F(p.Z)})"));
            normals.AddRange(patch.Normals.Select(n => $"({F(n.X)}, {F(n.Y)}, {F(n.Z)})"));
            indices.AddRange(patch.TriangleIndices.Select(i => i + offset));
            triangleFaces.AddRange(Enumerable.Repeat(patch.FaceId.Value, patch.TriangleIndices.Count / 3));
        }
        text.Append("\n    def Mesh \"Display\"\n    {\n")
            .Append("        uniform token subdivisionScheme = \"none\"\n")
            .Append("        uniform token orientation = \"rightHanded\"\n")
            .Append($"        point3f[] points = [{string.Join(", ", points)}]\n");
        if (normals.Count == points.Count)
            text.Append($"        normal3f[] normals = [{string.Join(", ", normals)}] (\n            interpolation = \"vertex\"\n        )\n");
        text.Append($"        int[] faceVertexCounts = [{string.Join(", ", Enumerable.Repeat("3", triangleFaces.Count))}]\n")
            .Append($"        int[] faceVertexIndices = [{string.Join(", ", indices)}]\n")
            .Append($"        custom int[] aetheris:display:triangleFace = [{string.Join(", ", triangleFaces)}]\n")
            .Append("    }\n");
    }

    private static void Source(StringBuilder text, string source, string? lockText)
    {
        text.Append($"\n    def Scope \"{SourceScope}\"\n    {{\n")
            .Append($"        custom string aetheris:source:root = {BrepUsda.Quote(source)}\n");
        if (lockText is not null) text.Append($"        custom string aetheris:source:lock = {BrepUsda.Quote(lockText)}\n");
        text.Append("    }\n");
    }

    private static string F(double value) => ((float)value).ToString("R", CultureInfo.InvariantCulture);

    private static KernelResult<T> Failure<T>(string message) => KernelResult<T>.Failure(
        [new Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic(Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticCode.ValidationFailed,
            Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error, message, "Firmament.Usd")]);
}

/// <summary>A built part kept so it can be saved as OpenUSD with its exact B-rep later.</summary>
public sealed class FirmamentUsdPartState
{
    private readonly BrepBody _body;
    private readonly SemanticTopologyCorrespondence? _correspondence;
    private readonly string _stepText;
    private readonly IReadOnlyList<Step242ExportCall> _calls;
    private readonly string _source;
    private readonly string? _lockText;

    internal FirmamentUsdPartState(BrepBody body, SemanticTopologyCorrespondence? correspondence, string stepText,
        IReadOnlyList<Step242ExportCall> calls, string name, string source, string? lockText)
    {
        (_body, _correspondence, _stepText, _calls, Name, _source, _lockText) = (body, correspondence, stepText, calls, name, source, lockText);
    }

    public string Name { get; }

    /// <summary>The USDA text: display mesh plus the Aetheris B-rep layer. Throws
    /// <see cref="InvalidDataException"/> (usd-brep-unsupported) for bodies the layer cannot hold.</summary>
    public (string Text, FirmamentUsdSaveReport Report) Write(bool includeSource, string fileName) =>
        FirmamentUsdParts.Write(_body, _correspondence, _stepText, _calls, Name, _source, _lockText, includeSource, fileName);
}

/// <summary>Semantic correspondence as columns prefixed "sem". Source spans point into
/// the source text and are not stored.</summary>
internal static class SemanticColumns
{
    public static void Encode(BrepColumns columns, SemanticTopologyCorrespondence? correspondence)
    {
        columns.Set("semPresent", [correspondence is null ? 0 : 1]);
        columns.Set("semBody", correspondence is null ? Array.Empty<string>() : [correspondence.BodyStableId]);
        columns.Set("semProvenance", correspondence?.ProvenanceChain.ToArray() ?? []);
        var w = new RecordWriter();
        foreach (var d in correspondence?.Descendants ?? [])
        {
            w.Begin();
            w.Text(d.StableId); w.Text(d.Kind); w.Text(d.Role.ToString()); w.Text(d.SourceStableId); w.Text(d.Addressability.ToString());
            w.OptionalText(d.ParentStableId); w.OptionalText(d.GeometryPreview); w.OptionalText(d.FirmamentSelector);
            w.Int(d.Edge?.Value ?? -1, d.Face?.Value ?? -1, d.Loop?.Value ?? -1, d.Vertex?.Value ?? -1, d.IsTopologyAlias ? 1 : 0,
                d.SupportOrigin?.Length ?? -1);
            if (d.SupportOrigin is { } origin) w.Double(origin);
        }
        w.Flush(columns, "sem");
    }

    public static SemanticTopologyCorrespondence? Decode(BrepColumns columns)
    {
        if (!columns.TryGetInts("semPresent", out var present) || present is not [1]) return null;
        var count = columns.Ints("semIntOffsets").Length - 1;
        var r = new RecordReader(columns, "sem", count);
        var descendants = new List<SemanticTopologyDescendant>(count);
        for (var i = 0; i < count; i++)
        {
            r.Seek(i);
            var (stableId, kind, role, source, addressability) = (r.Text(), r.Text(), r.Text(), r.Text(), r.Text());
            var (parent, preview, selector) = (r.OptionalText(), r.OptionalText(), r.OptionalText());
            var ids = r.Ints(6);
            var origin = ids[5] >= 0 ? r.Doubles(ids[5]) : null;
            r.End();
            descendants.Add(new SemanticTopologyDescendant(stableId, kind, Enum.Parse<SemanticTopologyRole>(role), source,
                ids[0] >= 0 ? new EdgeId(ids[0]) : null, ids[1] >= 0 ? new FaceId(ids[1]) : null,
                ids[2] >= 0 ? new LoopId(ids[2]) : null, ids[3] >= 0 ? new VertexId(ids[3]) : null,
                parent, preview, selector, Enum.Parse<SemanticTopologyAddressability>(addressability), ids[4] == 1, origin));
        }
        return new SemanticTopologyCorrespondence(columns.Strings("semBody").Single(), descendants, columns.Strings("semProvenance"));
    }
}
