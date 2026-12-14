using System.Text.Json;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Surfacing;

if (args is not (["cut-sweep"] or ["sweep"] or ["smoke"] or ["jsonl"] or ["inspect", _, ..]))
{
    Console.Error.WriteLine("Usage: Aetheris.FreeCad smoke | sweep | cut-sweep | inspect FILE.step ... | jsonl");
    return 2;
}

try
{
    using var client = new FreeCadClient();
    switch (args[0])
    {
        case "cut-sweep":
            await RingCutSweep.Run(client);
            break;
        case "sweep":
            await Sweep(client);
            break;
        case "inspect":
            foreach (var path in args.Skip(1))
            {
                var result = await client.InspectStepAsync(path);
                Console.WriteLine(JsonSerializer.Serialize(new { path, result }));
            }
            break;
        case "jsonl":
            var failed = false;
            while (Console.ReadLine() is { } line)
            {
                try
                {
                    var result = await client.QueryAsync(JsonSerializer.Deserialize<JsonElement>(line));
                    Console.WriteLine(JsonSerializer.Serialize(new { result }));
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { error = ex.Message }));
                    failed = true;
                }
            }
            if (failed) return 1;
            break;
        default:
            await Smoke(client);
            break;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task Smoke(FreeCadClient client)
{
    Console.WriteLine(await client.QueryAsync(new { op = "version" }));
    var a = new { kind = "box", size = new[] { 4, 4, 4 } };
    var b = new { kind = "cylinder", radius = 1, height = 6, @base = new[] { 2, 2, -1 } };
    foreach (var (op, expected) in new[] { ("cut", 64 - 4 * Math.PI), ("common", 4 * Math.PI), ("fuse", 64 + 2 * Math.PI) })
    {
        var result = await client.QueryAsync(new { op, a, b });
        if (!result.GetProperty("valid").GetBoolean() || !result.GetProperty("closed").GetBoolean() ||
            Math.Abs(result.GetProperty("volume").GetDouble() - expected) > 1e-7)
            throw new Exception($"{op} failed {result}");
    }
    try
    {
        await client.QueryAsync(new { op = "inspect", a = new { kind = "sphere", radius = -1 } });
        throw new Exception("Negative radius accepted.");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("positive dimension")) { }
    var distance = await client.QueryAsync(new { op = "distance", a, b = new { kind = "point", position = new[] { 6, 2, 2 } } });
    if (Math.Abs(distance.GetProperty("distance").GetDouble() - 2) > 1e-9) throw new Exception("Distance mismatch.");
    Console.WriteLine("FreeCAD smoke passed.");
}

static async Task Sweep(FreeCadClient client)
{
    Console.Error.WriteLine(await client.QueryAsync(new { op = "version" }));
    var failed = false;
    for (var degrees = 0; degrees <= 30; degrees++)
    {
        var tilt = Math.PI / 2 - degrees * Math.PI / 180;
        var center = new Vector3D(0, .43, .1);
        var axis = new Vector3D(Math.Sin(tilt), 0, Math.Cos(tilt));
        var pair = new SdfSubtractNode(new SdfTorusNode(6, 2), new SdfTransformNode(new SdfCylinderNode(.82, 24),
            Transform3D.CreateRotationY(tilt) * Transform3D.CreateTranslation(center)));
        var source = SourceSurfaceExtractor.Extract(pair.Right).Descriptors.Single(s => s.Family == SurfacePatchFamily.Cylindrical);
        var field = SurfaceRestrictedFieldFactory.ForSubtractSource(pair, source, SubtractOperandSide.Right);
        var search = RestrictedFieldDiscovery.Discover(field, 8);
        var trace = CirNumericalRingTrace.Trace(search, useAxialShortcut: false);
        var curves = trace.Branches.Select(b => FreeCadClient.Spline(b.Curve3D.BSpline3!.Value)).ToArray();
        static double[] XYZ(Vector3D v) => [v.X, v.Y, v.Z];
        Task<JsonElement> Section(string[]? commonSupports) => client.QueryAsync(new
        {
            op = "section",
            a = new { kind = "torus", major = 6, minor = 2 },
            b = new { kind = "cylinder", radius = .82, height = 24, @base = XYZ(center - axis * 12), axis = XYZ(axis) },
            commonSupports, curves, samples = 64
        });

        // section() returns degree-one segments on FreeCAD 1.0.2. Keep its
        // distances as evidence, but compare fit quality to the common solid.
        Console.Error.WriteLine($"Comparing {degrees} degrees, {trace.Branches.Count} loops.");
        var rawSection = await Section(null);
        var reference = await Section(["Part::GeomToroid", "Part::GeomCylinder"]);
        bool SameTopology(JsonElement report) =>
            report.GetProperty("wires").GetArrayLength() == trace.Branches.Count &&
            report.GetProperty("wires").EnumerateArray().All(w => w.GetProperty("closed").GetBoolean()) &&
            (trace.IsSuccess || (trace.Classification == SurfaceIntersectionClassification.NoIntersection &&
                report.GetProperty("vertices").GetInt32() == 0));
        var wires = reference.GetProperty("wires");
        var valid = SameTopology(rawSection) && SameTopology(reference) &&
            reference.GetProperty("matches").EnumerateArray().All(m =>
                m.GetProperty("closure").GetDouble() < 1e-8 && m.GetProperty("toSection").GetDouble() < .001 &&
                m.GetProperty("fromSection").GetDouble() < .001 &&
                Math.Abs(m.GetProperty("length").GetDouble() -
                    wires[m.GetProperty("wire").GetInt32()].GetProperty("length").GetDouble()) < .001);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            degrees, valid, trace.Diagnostics, loops = trace.Branches.Count, reference, rawSection
        }));
        failed |= !valid;
    }
    if (failed) throw new Exception("Section comparison failed. Inspect the rows with valid=false.");
}
