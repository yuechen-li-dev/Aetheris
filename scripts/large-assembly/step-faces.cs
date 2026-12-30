#:project ../../Aetheris.Kernel.Firmament/Aetheris.Kernel.Firmament.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
using System.Diagnostics;
using Aetheris.Kernel.Core.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

// Match the inspection path, using the same packet in every run.
// Long budget for comparing results independently of workstation load.
if (args.Length < 2) throw new ArgumentException("step-faces.cs <assembly.step> <threads> [name substring]");
KernelParallel.MaxDegree = int.Parse(args[1]);
var index = Step242AssemblyImporter.OpenInspection(File.ReadAllText(args[0])).Value;
// Probe the real internal planner without publishing a new kernel API for a benchmark.
var plan = typeof(BrepDisplayTessellator).GetMethod("PlanPrism", BindingFlags.Static | BindingFlags.NonPublic)!;
var options = new DisplayTessellationOptions(double.Pi / 16, .3, 6, 64)
    { Presentation = true, FlatFaces = FlatFaceMeshing.Display };
int.TryParse(Environment.GetEnvironmentVariable("STEP_FACE_LANES"), out var lanes);
var parts = index.Parts
    .Where(p => p.Root.HasValue && (args.Length == 2 || p.Name.Contains(args[2], StringComparison.OrdinalIgnoreCase)))
    .OrderByDescending(p => p.Faces);
bool profile = Environment.GetEnvironmentVariable("STEP_FACE_PROFILE") == "1";
foreach (var part in parts)
{
    var packet = index.Packet(part.Id);
    if (profile) BuildPerfTrace.Start();
    var clock = Stopwatch.StartNew();
    var body = packet.Materialize().Value;
    double importMs = clock.Elapsed.TotalMilliseconds;
    var eligible = plan.Invoke(null, [body, options]) != null;
    clock.Restart();
    long bytes = 0;
    AssemblyDisplayMeshDefinition mesh;
    if (lanes > 1)
    {
        var job = new StepFacePreview(part.Id, body);
        var snapshot = job.Start(lanes);
        job.ComputeLocal();
        for (var i = lanes - 1; i > 0; i--)
        {
            var reply = StepFacePreview.RunPeer(snapshot, i);
            bytes += snapshot.Length + reply.Length;
            job.Accept(i, reply);
        }
        mesh = job.Finish();
    }
    else mesh = AssemblyDisplayMeshExporter.PreparePartialStepPreview(part.Id, body, TimeSpan.FromMinutes(5));
    double meshMs = clock.Elapsed.TotalMilliseconds;
    var phases = profile ? BuildPerfTrace.Snapshot().Phases
        .Where(p => p.Name.StartsWith("step.") || p.Name.StartsWith("preview."))
        .GroupBy(p => p.Name).ToDictionary(g => g.Key,
            g => new { ms = g.Sum(p => p.InclusiveMilliseconds), bytes = g.Sum(p => p.AllocatedBytes) }) : null;
    if (profile) BuildPerfTrace.Stop();
    // Include every display position, triangle, normal, face range and edge. Avoid
    // unstable timings or diagnostics in the geometry fingerprint.
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(mesh.Positions.AsSpan()));
    hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(mesh.Normals.AsSpan()));
    hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(mesh.Indices.AsSpan()));
    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(mesh.Ranges));
    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(mesh.Edges));
    var digest = Convert.ToHexString(hash.GetHashAndReset());
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        part.Id, part.Name, part.Root, part.Faces, part.EquivalentTo, eligible,
        shells = body.FaceOrientationReport?.Shells,
        bits = string.Concat(body.Bindings.FaceBindings.Select(b => b.Orientation.IsAlignedWithSurface ? "1" : "0")), importMs, meshMs, lanes, bytes, phases,
        triangles = mesh.Indices.Length / 3, missing = mesh.Ranges!.Count(r => r.TriangleCount == 0), digest
    }));
}
