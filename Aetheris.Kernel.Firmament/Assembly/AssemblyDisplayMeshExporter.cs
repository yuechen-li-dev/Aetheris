using System.Text.Json;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;

namespace Aetheris.Kernel.Firmament.Assembly;

internal sealed record AssemblyPrismBands(double TopZ, double[] Columns);
public sealed record AssemblyDisplayMeshRange(int StartTriangle, int TriangleCount, string FaceId, string? SemanticEntityId);
public sealed record DisplayProjectionDiagnostic(string Code, string Message, string? FaceId = null);
public sealed record DisplayProjectionEdge(string EdgeId, double[][] Points, bool Closed);
public sealed record AssemblyDisplayMeshDefinition(string Id, string Identity, double[] Positions, double[] Normals, int[] Indices,
    string MeshPipeline = "LegacyTessellator", IReadOnlyList<AssemblyDisplayMeshRange>? Ranges = null)
{
    public IReadOnlyList<Visualization.ConceptDisplayWire> Concepts { get; init; } = [];
    public FirmamentCirRetention? Cir { get; init; }
    public string? GeometryRevision { get; init; }
    public CirShaderBinding? Shader { get; init; }
    public IReadOnlyList<DisplayProjectionEdge> Edges { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [System.Text.Json.Serialization.JsonInclude]
    internal AssemblyPrismBands? Prism { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool ImportedStep { get; init; }
    public string DisplayPath => Shader?.Artifact is not null ? "cir" : "mesh";
    public string? FallbackReason => Shader?.Artifact is not null ? null : Shader?.Reason ?? DisplayProjection.FallbackReason(Cir);
    public IReadOnlyList<DisplayProjectionDiagnostic> Diagnostics { get; init; } = [];
}
public sealed record AssemblyDisplayMeshOccurrence(string Id, string Path, string? ParentId, string? DefinitionId, double[] Transform,
    string? SemanticEntityId = null)
{
    public IReadOnlyList<Visualization.ConceptDisplayWire> Concepts { get; init; } = [];
    public ResolvedDisplayMaterial? Material { get; init; }
    public string? Kind { get; init; }
}
public sealed record ResolvedDisplayMaterial(double[] BaseColor, double Roughness, double Metallic, double Opacity, double[] Emissive);
public sealed record AssemblyDisplayMeshDocument(string Schema, string Name, string Units,
    IReadOnlyList<AssemblyDisplayMeshDefinition> Definitions, IReadOnlyList<AssemblyDisplayMeshOccurrence> Occurrences)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssemblyRemovalResult? RemovalPlan { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssemblyBillOfMaterials? Bom { get; init; }
    /// <summary>Producer's sampling budget for downstream surface witnesses. Presentation
    /// bookkeeping only; excluded from the serialized display-mesh contract.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DisplayTessellationOptions? TessellationOptions { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string GeometryAuthority { get; init; } = "BRep/STEP; GLB is a presentation asset";
    public IReadOnlyList<Visualization.PmiDisplayAnnotation> Annotations { get; init; } = [];
    /// <summary>Optional B-rep edge polylines in Z-up millimetres, drawn over a translucent PMI presentation.</summary>
    public IReadOnlyList<double[][]> EdgeLines { get; init; } = [];
    public IReadOnlyList<DisplayCamera> Cameras { get; init; } = [];
    public double[]? MinimumMm { get; init; }
    public double[]? MaximumMm { get; init; }
    public IReadOnlyList<Aetheris.Kernel.Firmament.Scene.SceneBoundary> Boundaries { get; init; } = [];
}

/// <summary>Deterministic local-definition meshes plus world occurrence frames. Never drops failed geometry.</summary>
public static class AssemblyDisplayMeshExporter
{
    // The structured spline grid grows quadratically and rejects limits above
    // 256. Keep its bounded budget separate from the per-arc presentation limit.
    internal static readonly DisplayTessellationOptions BoundedOptions = new(double.Pi / 16, .3, 6, 64)
        { Presentation = true, FlatFaces = FlatFaceMeshing.Display };

    /// <summary>Apply a new pure pose to an existing display document without tessellating
    /// or rebuilding any shared part definition.</summary>
    public static AssemblyDisplayMeshDocument WithPose(AssemblyDisplayMeshDocument document, AssemblyPoseResult pose)
    {
        if (!pose.IsSuccess) throw new InvalidOperationException("assembly-mesh-invalid-pose");
        var transforms = pose.Instances.ToDictionary(instance => instance.StableId, instance => instance.ResolvedTransform, StringComparer.Ordinal);
        if (transforms.Count != document.Occurrences.Count || document.Occurrences.Any(occurrence =>
                !transforms.TryGetValue(occurrence.Id, out var transform) || transform is null))
            throw new InvalidOperationException("assembly-mesh-pose-occurrence-mismatch");
        return document with
        {
            RemovalPlan = null,
            Occurrences = document.Occurrences.Select(occurrence => occurrence with
            {
                Transform = transforms[occurrence.Id]!.Matrix.ToArray()
            }).ToArray()
        };
    }

    public static AssemblyDisplayMeshDocument Export(AssemblyM1CompilationResult compilation, DisplayTessellationOptions? options = null,
        AssemblyPoseResult? pose = null) => ExportCore(compilation, options, pose, (prepare, _) => prepare());

    /// <summary>A display document with its definitions meshed again for a mesh file. The viewport's mesh is made to be
    /// looked at; a file's is made to be used. Each body is found through an occurrence that places it, and a definition
    /// without one, or whose body will not mesh this way, keeps the triangles it has.</summary>
    public static AssemblyDisplayMeshDocument ForMeshFile(AssemblyDisplayMeshDocument document,
        IEnumerable<(string OccurrenceId, Aetheris.Kernel.Core.Brep.BrepBody Body)> bodies)
    {
        var definitionOf = document.Occurrences.Where(o => o.DefinitionId is not null).ToDictionary(o => o.Id, o => o.DefinitionId!, StringComparer.Ordinal);
        var bodyOf = new Dictionary<string, Aetheris.Kernel.Core.Brep.BrepBody>(StringComparer.Ordinal);
        foreach (var (occurrence, body) in bodies)
            if (definitionOf.TryGetValue(occurrence, out var id)) bodyOf.TryAdd(id, body);
        return document with { Definitions = document.Definitions.Select(d => bodyOf.TryGetValue(d.Id, out var body) ? Remesh(d, body, document.TessellationOptions) : d).ToArray() };
    }

    /// <summary>The same for an assembly just compiled.</summary>
    public static AssemblyDisplayMeshDocument ForMeshFile(AssemblyDisplayMeshDocument document, AssemblyM1CompilationResult compilation)
    {
        var bodies = compilation.Geometry!.DefinitionBodies;
        return ForMeshFile(document, compilation.Ir!.Instances.Where(i => bodies.ContainsKey(i.DefinitionIdentity))
            .Select(i => (i.StableId, bodies[i.DefinitionIdentity])));
    }

    private static AssemblyDisplayMeshDefinition Remesh(AssemblyDisplayMeshDefinition definition, Aetheris.Kernel.Core.Brep.BrepBody body,
        DisplayTessellationOptions? displayed)
    {
        // Curves stay as closely sampled as they were displayed. Only what fills the flat faces differs.
        var options = displayed ?? (definition.ImportedStep ? BoundedOptions : DisplayTessellationOptions.ForAssembly(body));
        AssemblyDisplayMeshDefinition file;
        try { file = PrepareDefinition(definition.Id, definition.Identity, body,
            options with { Presentation = true, FlatFaces = FlatFaceMeshing.MeshFile }, definition.ImportedStep); }
        catch (InvalidOperationException) { return definition; }
        var owners = (definition.Ranges ?? []).GroupBy(r => r.FaceId).ToDictionary(g => g.Key, g => g.First().SemanticEntityId, StringComparer.Ordinal);
        return definition with
        {
            Positions = file.Positions, Normals = file.Normals, Indices = file.Indices, MeshPipeline = file.MeshPipeline, Prism = null,
            Ranges = definition.Ranges is null ? null : file.Ranges!.Select(r => r with { SemanticEntityId = owners.GetValueOrDefault(r.FaceId) }).ToArray(),
        };
    }

    /// <summary>Export with a hook around each definition's preparation (identity → prepared mesh),
    /// used by a compilation session to reuse unchanged definitions.</summary>
    internal static AssemblyDisplayMeshDocument ExportCore(AssemblyM1CompilationResult compilation, DisplayTessellationOptions? options,
        AssemblyPoseResult? pose, Func<Func<AssemblyDisplayMeshDefinition>, string, AssemblyDisplayMeshDefinition> definition, bool planPrisms = false)
    {
        if (!compilation.IsSuccess || compilation.Ir is null || compilation.Geometry is null)
            throw new InvalidOperationException("assembly-mesh-invalid-compilation");
        if (pose is { IsSuccess: false }) throw new InvalidOperationException("assembly-mesh-invalid-pose");
        if (pose is not null && (pose.Instances.Count != compilation.Ir.Instances.Count
            || pose.Instances.Any(instance => !compilation.Ir.Instances.Any(original => original.StableId == instance.StableId
                && original.DefinitionIdentity == instance.DefinitionIdentity))))
            throw new InvalidOperationException("assembly-mesh-pose-occurrence-mismatch");
        var geometry = compilation.Geometry;
        var ids = geometry.Artifact.Definitions.ToDictionary(d => d.DefinitionIdentity, d => d.StableId, StringComparer.Ordinal);
        var definitions = new List<AssemblyDisplayMeshDefinition>();
        foreach (var (identity, body) in geometry.DefinitionBodies.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            using var phase = Aetheris.Kernel.Core.Diagnostics.BuildPerfTrace.Phase("mesh.definition");
            var artifact = geometry.Artifact.Definitions.Single(d => d.DefinitionIdentity == identity);
            var externalStep = artifact.Provenance.Any(p => p.Stage == "imported-step-definition");
            definitions.Add(definition(() => (planPrisms && !externalStep
                && BrepDisplayTessellator.PlanPrism(body, DisplayTessellationOptions.ForAssembly(body)) is { } plan
                ? PreparePrism(ids[identity], identity, body, plan)
                : PrepareDefinition(ids[identity], identity, body, options, externalStep)) with
            { Cir = geometry.DefinitionCir.GetValueOrDefault(identity), Shader = CirShaderArtifactProvider.ResolveAggregate(geometry.DefinitionCir.GetValueOrDefault(identity)), GeometryRevision = artifact.StepSha256,
                Concepts = Visualization.ConceptDisplayProjection.Project(geometry.DefinitionConcepts.GetValueOrDefault(identity) ?? []) }, identity));
        }
        var occurrences = (pose?.Instances ?? compilation.Ir.Instances).OrderBy(i => i.Path.ToString(), StringComparer.Ordinal).Select(instance =>
        {
            var id = instance.Kind == AssemblyInstanceKind.Part
                ? ids.GetValueOrDefault(instance.DefinitionIdentity) ?? throw new InvalidOperationException($"assembly-mesh-missing-definition:{instance.Path}") : null;
            if (instance.ResolvedTransform is null || instance.ResolvedTransform.Matrix.Length != 16 || instance.ResolvedTransform.Matrix.Any(v => !double.IsFinite(v)))
                throw new InvalidOperationException($"assembly-mesh-unresolved-transform:{instance.Path}");
            return new AssemblyDisplayMeshOccurrence(instance.StableId, instance.Path.ToString(), instance.ParentStableId, id, instance.ResolvedTransform.Matrix.ToArray(), instance.StableId)
            { Material = DisplayProjection.Material(instance.Appearance), Kind = instance.Kind.ToString(),
                Concepts = Visualization.ConceptDisplayProjection.Project(instance.SemanticRoot) };
        }).ToArray();
        return new("aetheris/assembly-display-mesh/1", compilation.Ir.Name, "mm", definitions, occurrences)
            { RemovalPlan = pose == null ? compilation.Ir.RemovalPlan : null };
    }

    private static AssemblyDisplayMeshDefinition PreparePrism(string id, string identity, Aetheris.Kernel.Core.Brep.BrepBody body, PrismPlan plan)
    {
        // The SDK completes the opposite cap and the strips before publishing the snapshot.
        var count = plan.Cap.TriangleIndices.Count / 3;
        var ranges = new List<AssemblyDisplayMeshRange>
        {
            new(0, count, $"face:{plan.Cap.FaceId.Value}", null),
            new(count, count, $"face:{plan.Top.Value}", null)
        };
        var start = count * 2;
        foreach (var band in plan.Bands)
        {
            var triangles = 2 * (band.Count - 1);
            ranges.Add(new(start, triangles, $"face:{band.Face.Value}", null));
            start += triangles;
        }
        return new(id, identity, plan.Cap.Positions.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(),
            [], plan.Cap.TriangleIndices.ToArray(), "PrismBands", ranges)
        {
            Prism = new(plan.TopZ, plan.Columns),
            Edges = DisplayEdgeVisibility.Visible(body, plan.Edges).Select(e => new DisplayProjectionEdge($"edge:{e.EdgeId.Value}",
                e.Points.Select(p => new[] { p.X, p.Y, p.Z }).ToArray(), e.IsClosed)).ToArray()
        };
    }

    public static AssemblyDisplayMeshDefinition PrepareDefinition(string id, string identity, Aetheris.Kernel.Core.Brep.BrepBody body,
        DisplayTessellationOptions? options = null, bool externalStep = false, TimeSpan? executionTimeout = null)
    {
            var effectiveOptions = options ?? (externalStep ? BoundedOptions : DisplayTessellationOptions.ForAssembly(body));
            // Reuse the OBJ export's shared-boundary mesher for planar/cylindrical
            // and formed-wire torus parts. A failure on this admitted family must remain visible; do not
            // silently replace a failed cap or bore with the legacy mesh.
            // External STEP provenance does not admit arbitrary trims to the authored
            // shared-boundary family. Preserve its existing bounded display route.
            var useSurfaceMeshIr = !externalStep && body.Topology.Faces.All(face =>
                body.TryGetFaceSurfaceGeometry(face.Id, out var surface)
                && surface?.Kind is SurfaceGeometryKind.Plane or SurfaceGeometryKind.Cylinder or SurfaceGeometryKind.Torus);
            var structuredSpline = !externalStep && !useSurfaceMeshIr && RectangularSplineDisplayTessellator.TryTessellate(body, options ?? BoundedOptions, out var splineMesh)
                ? splineMesh : null;
            var tessellation = structuredSpline is not null
                ? Aetheris.Kernel.Core.Results.KernelResult<DisplayTessellationResult>.Success(structuredSpline)
                : useSurfaceMeshIr
                ? BrepDisplayTessellator.TessellateSurfaceMeshIr(body, effectiveOptions)
                : BrepDisplayTessellator.TessellateBounded(body, effectiveOptions, executionTimeout);
            if (!tessellation.IsSuccess || tessellation.Value.FacePatches.Count != body.Topology.Faces.Count())
                throw new InvalidOperationException($"assembly-mesh-definition-failed:{identity}:" + string.Join(";", tessellation.Diagnostics.Select(d => d.Message)));
            return Pack(id, identity, body, tessellation.Value, externalStep,
                tessellation.Diagnostics.Select(d => new DisplayProjectionDiagnostic(d.Source ?? d.Code.ToString(), d.Message)).ToList());
    }

    /// <summary>Inspection only. Preserve the identity of every unmeshed STEP face
    /// as a zero-length range with a diagnostic. Never substitute this for a build.</summary>
    public static AssemblyDisplayMeshDefinition PreparePartialStepPreview(string id, Aetheris.Kernel.Core.Brep.BrepBody body,
        TimeSpan? executionTimeout = null)
    {
        var mesh = BrepDisplayTessellator.TessellateBoundedPartial(body, BoundedOptions, executionTimeout);
        return PackPartialStepPreview(id, body, mesh);
    }

    internal static AssemblyDisplayMeshDefinition PackPartialStepPreview(string id, Aetheris.Kernel.Core.Brep.BrepBody body,
        DisplayTessellationResult mesh)
    {
        var patches = mesh.FacePatches.ToDictionary(p => p.FaceId);
        var faces = body.Topology.Faces.Select(f =>
            patches.TryGetValue(f.Id, out var patch) && patch.TriangleIndices.Count > 0
                ? patch : new DisplayFaceMeshPatch(f.Id, [], [], [])).ToArray();
        var diagnostics = (mesh.FaceDiagnostics ?? []).Select(d => new DisplayProjectionDiagnostic(
            d.Code, d.Message, d.FaceId is { } face ? $"face:{face.Value}" : null)).ToList();
        return Pack(id, id, body, mesh with { FacePatches = faces }, true, diagnostics);
    }

    private static AssemblyDisplayMeshDefinition Pack(string id, string identity, Aetheris.Kernel.Core.Brep.BrepBody body,
        DisplayTessellationResult mesh, bool externalStep, List<DisplayProjectionDiagnostic> diagnostics)
    {
        using var phase = Aetheris.Kernel.Core.Diagnostics.BuildPerfTrace.Phase("preview.pack");
        // A patch already knows its size. Write directly into the final bridge buffers.
        var positions = new double[checked(mesh.FacePatches.Sum(f => f.Positions.Count) * 3)];
        var normals = new double[positions.Length];
        var indices = new int[mesh.FacePatches.Sum(f => f.TriangleIndices.Count)];
        int vertex = 0, index = 0;
        var ranges = new List<AssemblyDisplayMeshRange>(mesh.FacePatches.Count);
        foreach (var rawFace in mesh.FacePatches.OrderBy(p => p.FaceId.Value))
        {
            // Both tessellation paths emit canonically oriented patches. Assembly placement transforms
            // positions and normals but never reinterprets interchange orientation evidence.
            var face = rawFace;
            if (externalStep && face.Positions.Count == 0 && face.Normals.Count == 0 && face.TriangleIndices.Count == 0)
            {
                var faceId = $"face:{face.FaceId.Value}";
                ranges.Add(new(index / 3, 0, faceId, null));
                diagnostics.Add(new("display-external-face-unmeshed", "The bounded importer display route supplied no triangles for this face; engineering BRep remains retained.", faceId));
                continue;
            }
            if (face.Positions.Count == 0 || face.Normals.Count != face.Positions.Count || face.TriangleIndices.Count == 0
                || face.TriangleIndices.Count % 3 != 0 || face.TriangleIndices.Any(i => i < 0 || i >= face.Positions.Count))
                throw new InvalidOperationException($"assembly-mesh-face-invalid:{identity}:{face.FaceId}:positions={face.Positions.Count};normals={face.Normals.Count};indices={face.TriangleIndices.Count};" + string.Join(";", diagnostics.Select(d => d.Message)));
            var offset = vertex / 3;
            var startTriangle = index / 3;
            for (var i = 0; i < face.Positions.Count; i++)
            {
                var p = face.Positions[i];
                var n = face.Normals[i];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)
                    || !double.IsFinite(n.X) || !double.IsFinite(n.Y) || !double.IsFinite(n.Z))
                    throw new InvalidOperationException($"assembly-mesh-nonfinite:{identity}");
                positions[vertex] = p.X; normals[vertex++] = n.X;
                positions[vertex] = p.Y; normals[vertex++] = n.Y;
                positions[vertex] = p.Z; normals[vertex++] = n.Z;
            }
            foreach (var i in face.TriangleIndices) indices[index++] = i + offset;
            // Shared faces own topology, not one occurrence's semantic node.
            // The SDK resolves an unbound range through the selected occurrence.
            ranges.Add(new(startTriangle, face.TriangleIndices.Count / 3, $"face:{face.FaceId.Value}", null));
        }
        return new(id, identity, positions, normals, indices,
            mesh.MeshPipeline.ToString(), ranges) { Diagnostics = diagnostics, ImportedStep = externalStep,
                Edges = DisplayEdgeVisibility.Visible(body, mesh.EdgePolylines).Select(e=>new DisplayProjectionEdge($"edge:{e.EdgeId.Value}",
                    e.Points.Select(p=>new[]{p.X,p.Y,p.Z}).ToArray(),e.IsClosed)).ToArray() };
    }

    public static string Serialize(AssemblyDisplayMeshDocument document)
        => JsonSerializer.Serialize(document, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}
