#:project ../Aetheris.Kernel.Firmament/Aetheris.Kernel.Firmament.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// Compare the same assembly compilation with one and four kernel threads.
// Optional arguments are the sample count, root document and included documents.
using System.Diagnostics;
using System.Text.Json;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Firmament.Assembly;

var rounds = args.Length > 0 ? int.Parse(args[0]) : 35;
if (rounds < 1) throw new ArgumentOutOfRangeException(nameof(rounds));
var path = Path.GetFullPath(args.Length > 1 ? args[1] : "fixtures/Canonical/AssemblyInterfaces/planetary-engagement.firmament");
var root = Path.GetFileName(path);
var documents = args.Skip(2).ToDictionary(
    file => Path.GetRelativePath(Path.GetDirectoryName(path)!, file).Replace('\\', '/'),
    File.ReadAllText, StringComparer.Ordinal);
FirmamentProjectSnapshot Snapshot(string text) =>
    new(root, new Dictionary<string, string>(documents, StringComparer.Ordinal) { [root] = text });
var source = File.ReadAllText(path);
var bore = source.Replace("BoreDiameter: 14mm", "BoreDiameter: 16mm", StringComparison.Ordinal);
var backlash = source.Replace("Backlash: 0.12mm", "Backlash: 0.13mm", StringComparison.Ordinal);
if (bore == source || backlash == source) throw new ArgumentException("Expected the planetary bore and backlash fields.");
var edited = Snapshot(bore);
var steps = new[] { ("fresh", Snapshot(source)), ("bore", edited), ("repeat", edited), ("gears", Snapshot(backlash)) };
var hashes = new Dictionary<string, string>();
var samples = new List<Sample>();
var degree = KernelParallel.MaxDegree;
try
{
    for (var i = -3; i < rounds; i++)
    foreach (var threads in i % 2 == 0 ? new[] { 1, 4 } : new[] { 4, 1 })
    {
        KernelParallel.MaxDegree = threads;
        using var session = new FirmamentCompilationSession();
        foreach (var (name, project) in steps)
        {
            BuildPerfTrace.Start();
            var timer = Stopwatch.StartNew();
            var result = session.CompileProject(project);
            timer.Stop();
            var trace = BuildPerfTrace.Snapshot();
            BuildPerfTrace.Stop();
            if (!result.IsSuccess) throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
            var hash = result.Geometry!.Artifact.DeterministicSha256;
            if (!hashes.TryAdd(name, hash) && hashes[name] != hash)
                throw new InvalidOperationException($"Geometry changed in {name}, round {i}, {threads} threads.");
            var rebuilt = result.Reuse!.RebuiltDefinitions;
            if ((name == "bore" && rebuilt != 1) || (name == "repeat" && rebuilt != 0) || (name == "gears" && rebuilt != 3))
                throw new InvalidOperationException($"Unexpected invalidation in {name}: {rebuilt} definitions.");
            if (i < 0) continue;
            double Phase(string phase) => trace.Phases.Where(p => p.Name == phase).Sum(p => p.InclusiveMilliseconds);
            samples.Add(new Sample(name, threads, timer.Elapsed.TotalMilliseconds,
                Phase("assembly.definition-batch") + Phase("assembly.definition-materialize"),
                Phase("assembly.place-bodies"), Phase("assembly.validate-interference"),
                trace.Counts.GetValueOrDefault("assembly.gear-workers")));
        }
    }
}
finally
{
    BuildPerfTrace.Stop();
    KernelParallel.MaxDegree = degree;
}

foreach (var group in samples.GroupBy(s => (s.Name, s.Threads)))
{
    double Median(Func<Sample, double> metric)
    {
        var sorted = group.Select(metric).Order().ToArray();
        return Math.Round((sorted[(rounds - 1) / 2] + sorted[rounds / 2]) / 2, 3);
    }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        group.Key.Name, group.Key.Threads, rounds, medianMs = Median(s => s.Total),
        materializeMs = Median(s => s.Materialize), placeMs = Median(s => s.Place),
        interferenceMs = Median(s => s.Interference), concurrentBatches = group.Count(s => s.Workers > 1),
        geometrySha256 = hashes[group.Key.Name]
    }));
}

record Sample(string Name, int Threads, double Total, double Materialize, double Place, double Interference, long Workers);
