using System.Text;
using System.IO.Compression;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Drawing;
using Aetheris.Kernel.Firmament.Scene;
using Aetheris.Kernel.Firmament.Visualization;

namespace Aetheris.Kernel.Firmament.Export;

public sealed record ProductExportOption(string Format, string Label, string Description, bool Available, string? Reason = null);
public sealed record DrawingCoverage(string Family, bool NominalGeometryComplete, bool DimensionalTolerancesComplete,
    bool MaterialSpecified, bool ProcessCapabilityVerified, int SheetCount, int ScheduledHoles, IReadOnlyList<string> MissingRequirements);
public sealed record ProductExportFile(string FileName, string MediaType, byte[] Bytes)
{
    public DrawingCoverage? DrawingCoverage { get; init; }
}
public sealed record ProductExportSource(string Name, string? StepText, AssemblyDisplayMeshDocument Display,
    AssemblyIr? Assembly = null, CompiledScene? Scene = null,
    IReadOnlyList<string>? ExpectedPmi = null, string? SourceDocument = null,
    IReadOnlyDictionary<string, double[]>? PmiOffsets = null, IReadOnlyList<DrawingPmiBundle>? PmiBundles = null)
{
    /// <summary>The bodies behind the display's occurrences, so USD can mesh them for a file. Without them USD carries the
    /// display mesh.</summary>
    public IReadOnlyList<(string OccurrenceId, BrepBody Body)> Bodies { get; init; } = [];
}

/// <summary>Download adapters over the existing engineering and presentation exporters.
/// Scratch files belong to this invocation and are removed even when an exporter rejects a product.</summary>
public static class ProductArtifactExporter
{
    public static ProductExportFile Package(IReadOnlyList<ProductExportFile> files)
    {
        if (files.Count == 1) return files[0];
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.FileName);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open(); stream.Write(file.Bytes);
            }
        return new(Path.GetFileNameWithoutExtension(files[0].FileName) + "-exports.zip", "application/zip", memory.ToArray())
        {
            DrawingCoverage = files.Select(f => f.DrawingCoverage).FirstOrDefault(c => c is not null)
        };
    }
    public static IReadOnlyList<ProductExportOption> Options(bool hasStep, bool isPart) =>
    [
        new("step", "STEP AP242", "Exact geometry and supported semantic PMI", hasStep, hasStep ? null : "Scenes have no STEP product artifact."),
        new("glb", "glTF / GLB", "Binary glTF 2.0 · static authored pose", true),
        new("usda", "OpenUSD / USDA", isPart ? "Display mesh plus the exact B-rep (Aetheris layer)" : "Scene hierarchy and static authored pose", true),
        new("stl", "STL", "Validated closed triangle mesh · millimetres", isPart, isPart ? null : "STL export currently requires a single part."),
        new("obj", "OBJ", "SurfaceMeshIR polygons · millimetres", isPart, isPart ? null : "OBJ export currently requires a single part."),
        new("3mf", "3MF", "Validated closed mesh for 3D printing · states millimetres", isPart, isPart ? null : "3MF export currently requires a single part."),
        new("pdf", "PDF drawing", "Dimensioned for supported part families, else reference views", isPart, isPart ? null : "Automatic drawings currently require a single part."),
        new("svg", "SVG drawing", "Vector drawing sheets", isPart, isPart ? null : "Automatic drawings currently require a single part."),
        new("pptx", "PowerPoint drawing", "Drawing sheets in an editable slide deck", isPart, isPart ? null : "Automatic drawings currently require a single part."),
        new("dxf", "DXF drawing", "Drawing sheets as layered lines and text, at paper scale", isPart, isPart ? null : "Automatic drawings currently require a single part.")
    ];

    private static string TriangleObj(TriangleMesh mesh, string name)
    {
        var text = new StringBuilder($"# Aetheris closed display mesh, millimetres\no {name}\n");
        foreach (var p in mesh.Positions) text.Append(FormattableString.Invariant($"v {p.X:R} {p.Y:R} {p.Z:R}\n"));
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
            text.Append(FormattableString.Invariant($"f {mesh.TriangleIndices[i] + 1} {mesh.TriangleIndices[i + 1] + 1} {mesh.TriangleIndices[i + 2] + 1}\n"));
        return text.ToString();
    }

    public static IReadOnlyList<ProductExportFile> Export(ProductExportSource source, IReadOnlyList<string> formats, string scratchRoot)
    {
        if (formats.Count == 0) throw new InvalidOperationException("export-format-required: Select at least one format.");
        var options = Options(source.StepText is not null, source.Assembly is null && source.Scene is null);
        foreach (var format in formats)
        {
            var option = options.SingleOrDefault(o => o.Format == format)
                ?? throw new InvalidOperationException($"export-format-unknown: Unknown export format '{format}'.");
            if (!option.Available) throw new InvalidOperationException($"export-format-unavailable: {option.Label}: {option.Reason}");
        }
        // Never use a document name as a filesystem path, including browser project paths.
        var stem = new string(source.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(stem) || stem is "." or "..") stem = "model";
        var scratch = Path.Combine(Path.GetFullPath(scratchRoot), "export-" + Guid.NewGuid().ToString("N"));
        var files = new List<ProductExportFile>();
        DrawingCompileArtifacts? drawing = null;
        SurfaceMeshDocument? surfaceMesh = null;
        TriangleMesh? closedDisplay = null;
        try
        {
            foreach (var format in formats.Distinct(StringComparer.Ordinal))
            {
                byte[] bytes;
                var mediaType = "application/octet-stream";
                switch (format)
                {
                    case "step": bytes = Encoding.UTF8.GetBytes(source.StepText!); mediaType = "model/step"; break;
                    case "glb":
                        var annotatedDisplay = source.StepText is not null && source.Assembly is null && source.Scene is null
                            ? source.Display with { Annotations = Visualization.PmiDisplayProjection.FromStep(source.StepText, source.Display.TessellationOptions, source.PmiBundles) } : source.Display;
                        if (annotatedDisplay.Annotations.Count > 0)
                            annotatedDisplay = annotatedDisplay with
                            {
                                Annotations = PmiLabelPlacement.Apply(annotatedDisplay.Annotations, source.PmiOffsets),
                                EdgeLines = Visualization.PmiDisplayProjection.EdgeLines(source.StepText!, source.Display.TessellationOptions),
                            };
                        bytes = source.Scene is { } scene ? SceneExport.Glb(scene) : AssemblyGlbExporter.Serialize(annotatedDisplay,
                            occurrenceLooks: source.Assembly?.Instances.Where(i => i.Appearance is not null)
                                .ToDictionary(i => i.StableId, i => i.Appearance!, StringComparer.Ordinal));
                        mediaType = "model/gltf-binary"; break;
                    case "usda":
                        var fileMesh = AssemblyDisplayMeshExporter.ForMeshFile(source.Scene?.Display ?? source.Display, source.Bodies);
                        var usd = source.Scene is { } spatial ? SceneExport.Usd(spatial with { Display = fileMesh })
                            : source.Assembly is { } assembly ? AssemblyUsdExporter.Serialize(assembly, fileMesh)
                            : AssemblyUsdExporter.SerializeSpatial(fileMesh, new(
                                source.Display.Occurrences.ToDictionary(o => o.Id, _ => source.Display.Definitions[0].Identity),
                                new Dictionary<string, AssemblyAppearanceBinding>(), new Dictionary<string, IReadOnlyDictionary<string, string>>(), []));
                        bytes = Encoding.UTF8.GetBytes(usd); mediaType = "text/plain"; break;
                    case "stl":
                    case "obj":
                    case "3mf":
                        if (surfaceMesh is null && closedDisplay is null)
                        {
                            var body = Step242Importer.ImportBody(source.StepText!);
                            if (!body.IsSuccess) throw new InvalidOperationException("mesh-import-failed: " + string.Join("; ", body.Diagnostics.Select(d => d.Message)));
                            // SurfaceMeshIR first (exact charts, polygon cells); where it does not cover a face, or its triangles
                            // are not a closed outward shell, the welded display mesh, which is accepted only when it is one.
                            if (SurfaceMeshIrTessellator.TryBuild(body.Value, SurfaceMeshPolicy.ForMeshExport(body.Value), out var charted, out var failure)
                                && SurfaceMeshIrValidator.TryValidate(charted, out failure)
                                && SurfaceMeshIrTessellator.TryLowerToTriangleMesh(charted, out _, out var charts) && charts.IsWatertight)
                                surfaceMesh = SurfaceMeshIrTessellator.WithFlatCells(body.Value, charted);
                            else if (DisplayClosedMesh.TryBuild(body.Value, out var welded, out var displayFailure))
                                closedDisplay = welded;
                            else throw new InvalidOperationException($"mesh-export-unsupported: {failure ?? "the charted mesh is not a closed outward shell."} The display mesh fallback was refused too: {displayFailure}");
                        }
                        if (format == "obj")
                        {
                            bytes = Encoding.UTF8.GetBytes(surfaceMesh is not null ? SurfaceMeshObjExporter.Export(surfaceMesh, stem).Text : TriangleObj(closedDisplay!, stem));
                            mediaType = "text/plain"; break;
                        }
                        var triangles = closedDisplay;
                        if (triangles is null && !SurfaceMeshIrTessellator.TryLowerToTriangleMesh(surfaceMesh!, out triangles, out var topology))
                            throw new InvalidOperationException($"{format}-mesh-not-closed: cracks={topology.CrackCount}, nonmanifold={topology.NonManifoldEdgeCount}, outward={topology.IsOutwardOriented}.");
                        if (format == "3mf") { bytes = ThreeMfExporter.Serialize(triangles!, source.Name); mediaType = "model/3mf"; break; }
                        Directory.CreateDirectory(scratch);
                        var stl = Path.Combine(scratch, "model.stl"); BinaryStlExporter.Export(stl, triangles!);
                        bytes = File.ReadAllBytes(stl); mediaType = "model/stl"; break;
                    default: // All drawing formats share the same admitted DrawingIR and generation pass.
                        if (drawing is null)
                        {
                            Directory.CreateDirectory(scratch);
                            var generated = FirmamentDrawingCompiler.GenerateFromStepOrReference(source.StepText!, stem,
                                source.SourceDocument ?? stem + ".step", source.ExpectedPmi ?? [], Path.Combine(scratch, "drawing"), source.PmiBundles);
                            if (!generated.IsSuccess) throw new InvalidOperationException(string.Join("; ", generated.Diagnostics));
                            drawing = generated.Artifacts!;
                        }
                        bytes = File.ReadAllBytes(format == "pdf" ? drawing.PdfPath : format == "svg" ? drawing.SvgPath : format == "dxf" ? drawing.DxfPath! : drawing.PptxPath);
                        mediaType = format == "pdf" ? "application/pdf" : format == "svg" ? "image/svg+xml" : format == "dxf" ? "image/vnd.dxf" : "application/vnd.openxmlformats-officedocument.presentationml.presentation";
                        break;
                }
                var file = new ProductExportFile(stem + "." + format, mediaType, bytes);
                if (format is "pdf" or "svg" or "pptx" or "dxf")
                {
                    var definition = drawing!.Drawing.DefinitionEvidence
                        ?? throw new InvalidOperationException("Drawing export lacks definition evidence.");
                    file = file with { DrawingCoverage = new(definition.Family, definition.NominalGeometryComplete,
                        definition.DimensionalTolerancesComplete, definition.MaterialSpecified, definition.ProcessCapabilityVerified,
                        drawing.Drawing.Pages.Count, definition.Holes.Count, definition.MissingRequirements) };
                }
                files.Add(file);
            }
            return files;
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    }
}
