#:project ../../Aetheris.Kernel.Firmament/Aetheris.Kernel.Firmament.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
using System.Diagnostics;
using System.Text.Json;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

// Isolate the exchange and display costs from Firmasm packaging and validation.
// No manufacturing verdict is produced. Keep source and packets local.
if (args.Length != 2) throw new ArgumentException("step.cs <assembly.step> <new local run name>");
if (!System.Text.RegularExpressions.Regex.IsMatch(args[1], @"^[a-zA-Z0-9_-]+$")) throw new ArgumentException("Use a simple run name.");
var dir = Path.Combine("artifacts", "local", "large-assembly", args[1]);
if (Directory.Exists(dir)) throw new IOException("Use a fresh run name.");
Directory.CreateDirectory(dir);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
void Write(string name, object data)
{
    using var file = File.Create(Path.Combine(dir, name + ".json"));
    JsonSerializer.Serialize(file, data, json);
}
void Report(object data) => Console.WriteLine(JsonSerializer.Serialize(data, json));
var step = File.ReadAllText(args[0]);
var clock = Stopwatch.StartNew();
var imported = Step242AssemblyImporter.ImportForWorkspace(step);
Report(new { stage = "import", ms = clock.ElapsedMilliseconds, imported.IsSuccess,
    diagnostics = imported.Diagnostics.Take(8).Select(d => new { d.Source, d.Message }) });
if (!imported.IsSuccess) return 1;
var graph = imported.Value;
var definitions = graph.Definitions.Where(d => d.Geometry != null).ToDictionary(d => d.StableId);
var nodes = graph.Occurrences.ToDictionary(o => o.StableId);
var world = new Dictionary<string, Transform3D>();
Transform3D World(Step242ImportedProductOccurrence o)
{
    if (world.TryGetValue(o.StableId, out var known)) return known;
    var local = Transform3D.FromRowMajor(o.LocalTransform);
    return world[o.StableId] = o.ParentStableId is null ? local : local * World(nodes[o.ParentStableId]);
}
var solids = graph.Occurrences.Where(o => definitions.ContainsKey(o.DefinitionStableId)).ToArray();
var ledger = solids.Select(o => {
    var body = definitions[o.DefinitionStableId].Geometry!;
    var transform = World(o);
    var vertices = body.Topology.Vertices.Select(v => {
        if (!body.TryGetVertexPoint(v.Id, out var p)) throw new InvalidOperationException("Missing BRep vertex");
        var q = transform.Apply(p);
        return new[]{ q.X, q.Y, q.Z };
    }).ToArray();
    return new { o.StableId, o.DefinitionStableId, faces = body.Topology.Faces.Count(), vertices };
}).ToArray();
Write("ledger", ledger);
Report(new { stage = "assembly", definitions = definitions.Count, occurrences = nodes.Count,
    solids = solids.Length, faces = ledger.Sum(x => x.faces), graph.Performance });
var meshes = new AssemblyDisplayMeshDefinition[definitions.Count];
var jobs = definitions.Values.ToArray();
clock.Restart();
Parallel.For(0, jobs.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, i =>
{
    var def = jobs[i];
    try { meshes[i] = AssemblyDisplayMeshExporter.PrepareDefinition(def.StableId, def.StableId, def.Geometry!, externalStep: true); }
    catch (InvalidOperationException e) { Report(new { stage = "mesh-failure", def.StableId, e.Message }); }
});
var failed = Enumerable.Range(0, jobs.Length).Where(i => meshes[i] is null).ToArray();
Report(new { stage = "strict", ms = clock.ElapsedMilliseconds, failed = failed.Length });
foreach (var i in failed)
    meshes[i] = AssemblyDisplayMeshExporter.PreparePartialStepPreview(jobs[i].StableId, jobs[i].Geometry!);
if (meshes.Any(m => m.Indices.Length == 0))
{
    Report(new { stage = "empty", definitions = meshes.Where(m => m.Indices.Length == 0).Select(m => m.Id) });
    return 2;
}
var occurrences = graph.Occurrences.Select(o => new AssemblyDisplayMeshOccurrence(o.StableId, o.Name, o.ParentStableId,
    definitions.ContainsKey(o.DefinitionStableId) ? o.DefinitionStableId : null, World(o).ToRowMajor(), o.StableId)).ToArray();
var packet = new AssemblyDisplayMeshDocument("aetheris/assembly-display-mesh/1", graph.RootDefinitionStableId, "mm", meshes, occurrences);
var gaps = meshes.SelectMany(m => m.Ranges!.Where(r => r.TriangleCount == 0).Select(r => new { m.Id, r.FaceId })).ToArray();
var missing = gaps.Length;
var filename = missing == 0 && failed.Length == 0 ? "packet" : "partial";
if (missing > 0) Write("gaps", gaps);
Report(new { stage = "mesh", ms = clock.ElapsedMilliseconds, triangles = meshes.Sum(m => m.Indices.Length/3),
    edges = meshes.Sum(m => m.Edges.Count), missing, viewFaces = meshes.Sum(m => m.Ranges!.Count) });
clock.Restart();
// A single JSON string can exceed V8's limit. Stream the same document
// as one header with placements, then one independently decodable definition per line.
using (var stream = File.Create(Path.Combine(dir, filename + ".ndjson")))
{
    JsonSerializer.Serialize(stream, packet with { Definitions = [] }, json);
    stream.WriteByte(10);
    foreach (var definition in meshes)
    {
        JsonSerializer.Serialize(stream, definition, json);
        stream.WriteByte(10);
    }
}
Report(new {stage = "serialize", ms = clock.ElapsedMilliseconds, bytes = new FileInfo(Path.Combine(dir, filename + ".ndjson")).Length});
clock.Restart();
var workspace = Step242FirmasmPackageImporter.Prepare(graph, Path.GetFileName(args[0]), 64 * 1024 * 1024);
Report(new { stage = "workspace", ms = clock.ElapsedMilliseconds, workspace.IsSuccess,
    diagnostics = workspace.Diagnostics.Take(8).Select(d => new { d.Source, d.Message }) });
if (filename != "packet") return 3;
return workspace.IsSuccess ? 0 : 4;
