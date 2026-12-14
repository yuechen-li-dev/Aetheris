#:project ../Aetheris.Kernel.Firmament/Aetheris.Kernel.Firmament.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// Compare fresh native assembly sessions. Inspect retained fields outside the timed region.
using System.Diagnostics;
using System.Text.Json;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Firmament.Assembly;

var rounds = args.Length > 0 ? int.Parse(args[0]) : 11;
if (rounds < 1) throw new ArgumentOutOfRangeException(nameof(rounds));
string[] paths = args.Length > 1 ? args[1..] :
[
    "fixtures/Canonical/Assembly/template-block-pair.firmament",
    "fixtures/Canonical/AssemblyInterfaces/IndustrialAtlas/atlas-industrial.firmament"
];
var previous = KernelParallel.MaxDegree;
try
{
    foreach (var path in paths) Measure(Path.GetFullPath(path));
}
finally
{
    BuildPerfTrace.Stop();
    KernelParallel.MaxDegree = previous;
}

void Measure(string path)
{
    var samples = new List<Sample>();
    AssemblyExecutedGeometry? first = null;
    for (var i = -2; i < rounds; i++)
    foreach (var threads in i % 2 == 0 ? new[] { 1, 4 } : new[] { 4, 1 })
    {
        KernelParallel.MaxDegree = threads;
        using var session = new FirmamentCompilationSession();
        BuildPerfTrace.Start();
        var timer = Stopwatch.StartNew();
        var result = session.CompileFile(path);
        timer.Stop();
        var trace = BuildPerfTrace.Snapshot();
        BuildPerfTrace.Stop();
        if (!result.IsSuccess) throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        var geometry = result.Geometry!;
        first ??= geometry;
        if (geometry.Artifact.DeterministicSha256 != first.Artifact.DeterministicSha256 ||
            JsonSerializer.Serialize(geometry.DefinitionCir) != JsonSerializer.Serialize(first.DefinitionCir))
            throw new InvalidOperationException($"Geometry or retained fields changed in {path}, round {i}.");
        if (i >= 0) samples.Add(new(threads, timer.Elapsed.TotalMilliseconds,
            result.Performance!.DefinitionMaterializationMilliseconds,
            trace.Counts.GetValueOrDefault("assembly.template-jobs"),
            trace.Counts.GetValueOrDefault("assembly.definition-workers")));
    }

    var definitions = first!.DefinitionBodies;
    var fields = first.DefinitionCir.Values;
    var lowered = definitions.Values.Count(body => BrepSdfVolumeLowering.TryLower(body, out _, out _));
    foreach (var group in samples.GroupBy(s => s.Threads))
    {
        double Median(Func<Sample, double> metric)
        {
            var sorted = group.Select(metric).Order().ToArray();
            return Math.Round((sorted[(rounds - 1) / 2] + sorted[rounds / 2]) / 2, 2);
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            assembly = Path.GetFileName(path), threads = group.Key, rounds,
            medianMs = Median(s => s.Total), definitionMs = Median(s => s.Definitions),
            templateJobs = Median(s => s.Templates), multiWorkerRuns = group.Count(s => s.Workers > 1),
            definitions = definitions.Count, occurrences = first.InstanceBodies.Count,
            retainedRoots = fields.Count(c => c.RuntimeRoot is not null),
            displayQualified = fields.Count(c => c.Qualification == "cir-qualified"),
            exportedPrimitiveRoots = fields.Count(c => c.RuntimeRootIsExportedPrimitive && c.RuntimeRoot is not null),
            finalPlateFields = lowered, first.Artifact.DeterministicSha256
        }));
    }
}

record Sample(int Threads, double Total, double Definitions, long Templates, long Workers);
