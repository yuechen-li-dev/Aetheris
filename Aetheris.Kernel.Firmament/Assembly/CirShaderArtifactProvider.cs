using System.Diagnostics;
using Aetheris.Continuum.Backends.Sdf;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Copeland.TS.Gpu;
using Copeland.TS.Gpu.Wgsl;
using Copeland.TS.Gpu.VdMir;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record DisplayShaderBinding(int Group, int Binding, string Kind, int ByteSize);
public sealed record DisplayShaderArtifact(string ShaderId, string Wgsl, string VertexEntryPoint,
    string FragmentEntryPoint, IReadOnlyList<DisplayShaderBinding> Bindings, IReadOnlyList<string> Capabilities,
    string SourceIdentity, string CompilerVersion, string Schema = "aetheris/display-shader/1");
public sealed record CirShaderBinding(DisplayShaderArtifact? Artifact, string Status, string? Reason,
    bool CacheHit, double GenerationMilliseconds);

/// <summary>Bounded display-only compilation over compiler-retained CIR. No GPU or product state.</summary>
public static class CirShaderArtifactProvider
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, CirShaderBinding> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> Order = new();
    private static readonly string Template = ReadTemplate();
    private static readonly string Compiler = WgslGraphicsBackend.CompatibilityVersion + ":" +
        typeof(WgslGraphicsBackend).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    private static readonly string Contract = Compiler + ":" + Hash(Template);
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string ReadTemplate()
    {
        using var stream = typeof(CirShaderArtifactProvider).Assembly.GetManifestResourceStream("Aetheris.Display.TelosField.v.ts")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }
#if COPELAND_EXTENDED_MATERIALS
    internal static bool SupportsExtendedMaterials => true;
#else
    internal static bool SupportsExtendedMaterials => false;
#endif

    private static string DisplayTemplate(int vectors, bool uniform)
    {
        if (vectors == 0) return Template;
        var names = Enumerable.Range(0, vectors).Select(i => $"q{i}").ToArray();
        if (uniform)
        {
            var members = string.Join(" ", names.Select(name => name + ": float4;"));
            var values = string.Join(", ", names.Select(name => "resources.frame." + name));
            return Template.Replace("/*FieldMembers*/", members)
                .Replace("/*FieldValues*/", values + ", ");
        }
        // The compatibility path loads values before divergent ray-march control flow.
        var loads = names.Select((name, i) => FormattableString.Invariant(
            $"let {name}: float4 = Sample(resources.values, resources.nearest, float2({2 * i + 1}.0 / {2 * vectors}.0, 0.5));"));
        return Template.Replace("/*FieldResources*/", "@binding(1) values: Texture2D<float4>; @binding(2) nearest: Sampler;")
            .Replace("/*FieldArguments*/", string.Join("\n    ", loads))
            .Replace("/*FieldValues*/", string.Join(", ", names) + ", ");
    }

    // Assemblies and scenes already prepare meshes. Avoid compiling and
    // drawing a full-screen specialized profile shader per occurrence.
    internal static CirShaderBinding ResolveAggregate(FirmamentCirRetention? cir) =>
        cir?.RuntimeRoot is SdfTransformNode { Child: SdfProfileExtrusionNode }
            ? new(null, "mesh-fallback", "profile-aggregate-uses-prepared-mesh", false, 0)
            : Resolve(cir);

    public static CirShaderBinding Resolve(FirmamentCirRetention? cir) => Resolve(cir, false);

    internal static CirShaderBinding Resolve(FirmamentCirRetention? cir, bool forceTexture)
    {
        if (cir?.Qualification != "cir-qualified")
            return new(null, "mesh-fallback", cir?.FallbackReason ?? "no-field-representation", false, 0);
        if (cir.FieldSource is null || cir.StructuralIdentity is null ||
            cir.Parameters is { } values && (values.Count is 0 or > 512 || values.Count % 4 != 0 || values.Any(v => !float.IsFinite(v))) ||
            CirVisualTsLowerer.Identity(cir.FieldSource, cir.Parameters) != cir.StructuralIdentity)
            return new(null, "shader-artifact-generation-failed", "Retained field source/structural identity mismatch.", false, 0);
        // Cached code belongs to a layout. SourceIdentity belongs to this
        // definition and must also match its values on cache hits.
        var vectors = (cir.Parameters?.Count ?? 0) / 4;
        var uniform = vectors > 0 && SupportsExtendedMaterials && !forceTexture;
        var key = Contract + (uniform ? ":uniform:" : ":texture:") + vectors + ":" + Hash(cir.FieldSource);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached with
            {
                Artifact = cached.Artifact is { } code ? code with { SourceIdentity = cir.StructuralIdentity } : null,
                CacheHit = true, GenerationMilliseconds = 0
            };
            var timer = Stopwatch.StartNew();
            var result = WgslGraphicsBackend.Compile(new GpuCompilationRequest([new GpuSourceFile("TelosField.v.ts", cir.FieldSource + DisplayTemplate(vectors, uniform))]));
            CirShaderBinding binding;
            if (!result.Success)
                binding = new(null, "shader-artifact-generation-failed", string.Join("; ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)), false, timer.Elapsed.TotalMilliseconds);
            else
            {
                var program = result.Program!;
                var material = program.Semantics.Material!;
                // Telos updates appearance independently of the parameter tail.
                // Refuse a layout change instead of silently reading the wrong geometry.
                var slots = uniform ? vectors : 0;
                if (material.Size != 32 + slots * 16 || material.Fields.Count != 2 + slots ||
                    material.Fields[0].Offset != 0 || material.Fields[1].Offset != 16 ||
                    material.Fields.Skip(2).Where((field, i) => field.Offset != 32 + i * 16 || field.Size != 16).Any())
                    return new(null, "shader-artifact-generation-failed", "Unexpected field material layout.", false, timer.Elapsed.TotalMilliseconds);
                var bindings = new List<DisplayShaderBinding> { new(0, 0, "uniform", material.Size) };
                if (vectors > 0 && !uniform)
                {
                    bindings.Add(new(0, 1, "rgba32float", vectors * 16));
                    bindings.Add(new(0, 2, "non-filtering", 0));
                }
                var artifact = new DisplayShaderArtifact(Hash(Contract + ":" + program.SemanticHash), program.Code,
                    program.VertexEntryPoint, program.FragmentEntryPoint,
                    bindings.AsReadOnly(),
                    ["fragment-depth", "telos-field-rays/2", "rigid-occurrence"], cir.StructuralIdentity, Compiler);
                binding = new(artifact, "shader-artifact-bound", null, false, timer.Elapsed.TotalMilliseconds);
            }
            if (Cache.Count == 256) Cache.Remove(Order.Dequeue());
            Cache.Add(key, binding); Order.Enqueue(key);
            return binding;
        }
    }
}
