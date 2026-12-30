#:project ../../Aetheris.Kernel.Firmament/Aetheris.Kernel.Firmament.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Firmament.Assembly;

if (args.Length < 2) throw new ArgumentException("measure.cs <generated directory> <base|edits|check> [rounds] [threads]");
var dir = Path.GetFullPath(args[0]);
var name = Path.GetFileName(dir);
var boxes = name.StartsWith("boxes-");
string[] actions = args[1] switch
{
    "base" => ["base"],
    "repeat" => ["base","base","move"],
    "collision" when !boxes => ["base", "eccentric", "base"],
    "edits" when boxes => ["base", "base", "move", "base"],
    "edits" => ["base", "base", "move", "single", "shared", "base"],
    "check" when boxes => ["base","touch","overlap","base"],
    "check" => ["base","move","single","shared","base"],
    _ => throw new ArgumentException("Unknown run")
};
if (args.Length > 3) KernelParallel.MaxDegree = int.Parse(args[3]);
var rounds = args.Length > 2 ? int.Parse(args[2]) : 1;
var hashes = new Dictionary<string,string>();
const string source = "plant.firmament";
foreach (int round in Enumerable.Range(0, rounds))
{
    using var session = new FirmamentCompilationSession();
    for (int i = 0; i < actions.Length; i++)
    {
        string edit = actions[i];
        var text = File.ReadAllText(Path.Combine(dir, edit + ".firmament"));
        var project = new FirmamentProjectSnapshot(source, new Dictionary<string,string> { [source] = text });
        Console.Error.WriteLine($"{name} {round} {i} {edit} compile");
        BuildPerfTrace.Start();
        long start = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        var result = session.CompileProject(project);
        var compile = clock.Elapsed.TotalMilliseconds;
        if (edit == "eccentric")
        {
            var counts = BuildPerfTrace.Snapshot().Counts;
            BuildPerfTrace.Stop();
            var station = $"Plant.M{int.Parse(name.Split('-')[1]) / 100 - 1:D4}.R7";
            var error = result.Diagnostics.Single(d => d.Code == "assembly-solid-overlap");
            if (result.IsSuccess || !error.Message.Contains(station + "NCollar'") || !error.Message.Contains(station + "Shaft'"))
                throw new Exception("Expected the final collar to strike its shaft: " + error.Message);
            Console.WriteLine(JsonSerializer.Serialize(new { name, round, i, edit, compile, rejected = error.Code, error.Message, counts }));
            continue;
        }
        if (edit == "overlap")
        {
            BuildPerfTrace.Stop();
            var error = result.Diagnostics.Single(d => d.Code == "assembly-solid-volume-interference");
            if (result.IsSuccess || !error.Message.Contains("Plant.M0000.B00'") || !error.Message.Contains("Plant.M0000.B01'"))
                throw new Exception("Missing intended interference");
            Console.WriteLine(JsonSerializer.Serialize(new { name, round, i, edit, compile, rejected = error.Code }));
            continue;
        }
        if (!result.IsSuccess) throw new Exception(string.Join("\n",result.Diagnostics.Take(3)));
        var packet = session.ExportDisplayMesh(result);
        double total = clock.Elapsed.TotalMilliseconds;
        long allocated = GC.GetTotalAllocatedBytes(true) - start;
        var trace = BuildPerfTrace.Snapshot();
        BuildPerfTrace.Stop();
        var hash = result.Geometry!.Artifact.DeterministicSha256;
        if (!hashes.TryAdd(edit, hash) && hash != hashes[edit]) throw new Exception("Unstable geometry");
        if (args[1] == "check")
        {
            using var clean = new FirmamentCompilationSession();
            var fresh = clean.CompileProject(project);
            // Cache telemetry changes between calls, including fresh sessions.
            static string Canonical(AssemblyDisplayMeshDocument doc) => JsonSerializer.Serialize(doc with {
                Definitions = doc.Definitions.Select(d => d.Shader is null ? d :
                    d with { Shader = d.Shader with { CacheHit = false, GenerationMilliseconds = 0 } }).ToArray()
            });
            if (!fresh.IsSuccess || fresh.Geometry!.Artifact.DeterministicSha256 != hash ||
                Canonical(clean.ExportDisplayMesh(fresh)) != Canonical(packet))
                throw new Exception("Session differs from a fresh compile");
        }
        // Check placement and sharing independently of the compiled IR, outside the timings.
        using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, edit + ".json")));
        var inputHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        if (expected.RootElement.GetProperty("sha256").GetString() != inputHash) throw new Exception("Input changed");
        var leaves = expected.RootElement.GetProperty("leaves").EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        var ids = new HashSet<string>();
        var sharing = new Dictionary<string,string>();
        var defs = packet.Definitions.ToDictionary(d => d.Id);
        long triangles = 0, edges = 0;
        foreach (var o in packet.Occurrences)
        {
            if (!ids.Add(o.Id)) throw new Exception("Duplicate identity");
            if (o.DefinitionId is null) continue;
            if (!leaves.Remove(o.Path, out var row)) throw new Exception("Unexpected path " + o.Path);
            string spec = row[0].GetString()!;
            if (!sharing.TryAdd(spec, o.DefinitionId) && sharing[spec] != o.DefinitionId) throw new Exception("Lost sharing " + spec);
            var def = defs[o.DefinitionId];
            triangles += def.Indices.Length / 3;
            edges += def.Edges.Count;
            bool turn = row[4].GetBoolean();
            double[] matrix = [1,0,0,0, 0,turn?0:1,turn?-1:0,0, 0,turn?1:0,turn?0:1,0,
                row[1].GetDouble(),row[2].GetDouble(),row[3].GetDouble(),1];
            if (o.Transform.Length != 16 || o.Transform.Where((x,k) => !double.IsFinite(x) || Math.Abs(x-matrix[k]) > 1e-8).Any())
                throw new Exception(o.Path + " " + string.Join(",",o.Transform));
        }
        if (leaves.Count > 0 || sharing.Count != defs.Count || sharing.Values.Distinct().Count() != defs.Count || triangles == 0)
            throw new Exception($"Missing {leaves.Count} leaves or incorrect definitions {sharing.Count}/{defs.Count}");
        if (i == 0 && round == 0 && Environment.GetEnvironmentVariable("ASSEMBLY_PACKET") == "1")
        {
            using var file = File.Create(Path.Combine(dir,"display.json"));
            JsonSerializer.Serialize(file, packet, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        Console.WriteLine(JsonSerializer.Serialize(new {
            name, round, i, edit, inputHash, hash, threads = KernelParallel.MaxDegree, compile, mesh = total-compile,
            total, allocated, peakBytes = Process.GetCurrentProcess().PeakWorkingSet64,
            nodes = ids.Count, leaves = packet.Occurrences.Count(o => o.DefinitionId != null), definitions = defs.Count,
            triangles, edges, storedTriangles = defs.Values.Sum(d => d.Indices.Length / 3),
            performance = result.Performance,
            uncheckedOverlaps = result.Ir!.OverlapsNotChecked.Count,
            rebuilt = result.Reuse?.RebuiltDefinitions, counts = trace.Counts,
            phases = trace.Phases.GroupBy(s=>s.Name).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.InclusiveMilliseconds))
        }));
    }
}
