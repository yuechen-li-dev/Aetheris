using System.Text.Json.Nodes;
using Aetheris.Forge.Replay;
using Aetheris.Kernel.Core.Step242;
using Engine = Aetheris.Forge.Replay.Replay;

namespace Aetheris.Forge.Host.Tests;

public sealed class ForgeReplayTests : IDisposable
{
    private const string Plate = "Standard.Products.Mechanical.MountingPlate";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("forge-replay-test-");
    private readonly ForgeProtocolHost host = new();
    private static ForgeTrace Fixture() => ForgeTrace.Load(Path.Combine(AppContext.BaseDirectory,
        "ForgeReplay", "mounting-plate-counterbore.json"));

    public void Dispose() => root.Delete(true);

    [Fact]
    public void ReplayRecordedRefusalAndProveBothDimensionsAreNecessary()
    {
        var trace = Fixture();
        Engine.Verify(trace);
        var call = Assert.Single(trace.Calls);
        Assert.True(call.Expect["isError"]!.GetValue<bool>());
        Assert.Equal(4, call.Expect["build"]!["diagnostics"]!.AsArray().Count);
        Assert.Contains("ComposeCounterboreFootprintLeavesProfileMaterial", call.Expect.ToJsonString());
        foreach (var key in new[] { "Width", "CounterboreDiameter" })
        {
            var input = call.Input.DeepClone().AsObject();
            Assert.True(input["arguments"]!["P"]!.AsObject().Remove(key));
            var receipt = Invoke(call.Tool, input);
            Assert.True(receipt["build"]!["success"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void PlateSpacingControlsActualStepAxesAndRejectsBreakout()
    {
        var trace = ForgeTrace.Load(Path.Combine(AppContext.BaseDirectory, "ForgeReplay", "mounting-plate-spacing.json"));
        Engine.Verify(trace);
        var input = Assert.Single(trace.Calls).Input.DeepClone().AsObject();
        var policy = input["arguments"]!["P"]!.AsObject();
        Assert.Single(policy);
        policy["HoleSpacingX"] = "84 mm";
        policy["HoleSpacingY"] = "46 mm";
        input["outputDirectory"] = root.FullName;
        var outcome = Invoke("forge_invoke", input);
        Assert.True(outcome["build"]!["success"]!.GetValue<bool>());
        var imported = Step242Importer.ImportBody(File.ReadAllText(Path.Combine(root.FullName, "part.step")));
        Assert.True(imported.IsSuccess);
        var holes = imported.Value.Geometry.Surfaces.Select(s => s.Value.Cylinder)
            .OfType<Aetheris.Kernel.Core.Geometry.Surfaces.CylinderSurface>()
            .Select(c => (c.Origin.X, c.Origin.Y, c.Radius)).ToHashSet();
        Assert.Equal(8, holes.Count);
        foreach (double x in new[] { -42d, 42d })
        foreach (double y in new[] { -23d, 23d })
        foreach (double radius in new[] { 3.3, 5.5 })
            Assert.Contains((x, y, radius), holes);
    }

    [Fact]
    public void LiveDiscoveryAndAABThenRefusalAndRecoveryAreIsolatedAndReduced()
    {
        var recorder = new Recorder(root.FullName, root.FullName);
        Invoke("forge_list", new(), recorder);
        Invoke("forge_describe", new() { ["template"] = Plate }, recorder);

        JsonObject Build(string width, string bore) => Invoke("forge_invoke", new()
        {
            ["template"] = Plate, ["outputDirectory"] = root.FullName,
            ["artifacts"] = new JsonArray("StepAp242"),
            ["arguments"] = new JsonObject
            {
                ["P"] = new JsonObject
                {
                    ["Width"] = width, ["CounterboreDiameter"] = bore, ["Height"] = "85 mm",
                    ["Thickness"] = "9 mm", ["HoleSpacingY"] = "45 mm", ["HoleDiameter"] = "6.5 mm",
                    ["CounterboreDepth"] = "3 mm"
                }
            }
        }, recorder);

        var a = Build("115 mm", "11 mm");
        Assert.True(JsonNode.DeepEquals(a, Build("115 mm", "11 mm")));
        var b = Build("135 mm", "27 mm");
        var part = Path.Combine(root.FullName, "part.step");
        var prior = File.ReadAllBytes(part);
        Assert.Equal(ForgeTrace.Digest(prior), Hash(b));
        Assert.NotEqual(Hash(a), Hash(b));
        Assert.True(Build("115 mm", "27 mm")["isError"]!.GetValue<bool>());
        Assert.Equal(prior, File.ReadAllBytes(part));
        Assert.True(JsonNode.DeepEquals(b, Build("135 mm", "27 mm")));

        var trace = ForgeTrace.Load(Path.Combine(root.FullName, "session.json"));
        Assert.Equal(7, trace.Calls.Length);
        Assert.All(trace.Calls.Skip(2), call =>
        {
            Assert.Equal(1, call.Slot);
            Assert.False(call.Input.ContainsKey("outputDirectory"));
        });
        File.WriteAllText(part, "outside replay");
        Engine.Verify(trace);
        Assert.Equal("outside replay", File.ReadAllText(part));
        var reduced = ForgeTrace.Load(Path.Combine(root.FullName, "failure-0006.json"));
        var minimal = Assert.Single(reduced.Calls);
        Assert.True(JsonNode.DeepEquals(Fixture().Calls[0].Input, minimal.Input));
        Assert.True(JsonNode.DeepEquals(trace.Calls[5].Expect, minimal.Expect));
        Engine.Verify(reduced);
        Assert.Throws<IOException>(() => new Recorder(root.FullName, root.FullName));

        trace.Calls[2].Expect["build"]!["artifacts"]![0]!["sha256"] = "incorrect";
        Assert.Throws<Engine.Mismatch>(() => Engine.Verify(trace));
        static string Hash(JsonObject outcome) => outcome["build"]!["artifacts"]![0]!["sha256"]!.GetValue<string>();
    }

    [Fact]
    public void RejectChangedCapabilitiesPathInjectionAndStringAssertions()
    {
        var trace = Fixture();
        Assert.Throws<InvalidDataException>(() => Engine.Verify(trace with { Tools = ["forge_invoke"] }));
        Assert.Throws<InvalidDataException>(() => Engine.Verify(trace with { Calls = [] }));
        var call = trace.Calls[0];
        call.Input["outputDirectory"] = root.FullName;
        Assert.Throws<InvalidDataException>(() => Engine.Verify(trace));
        call.Input.Remove("outputDirectory");
        call.Expect["isError"] = "true";
        Assert.Throws<InvalidDataException>(() => Engine.Verify(trace));
    }

    private JsonObject Invoke(string tool, JsonObject input, Recorder? recorder = null)
    {
        var line = new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = input }
        }.ToJsonString();
        var response = ForgeMcpServer.Handle(host, line, root.FullName)!;
        recorder?.Observe(line, response);
        return ForgeTrace.Outcome(tool, response);
    }
}
