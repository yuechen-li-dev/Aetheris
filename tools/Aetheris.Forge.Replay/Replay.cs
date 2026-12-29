using System.Text.Json.Nodes;
using Aetheris.Forge.Host;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Persistence;
using Dominatus.Core.Runtime;

namespace Aetheris.Forge.Replay;

internal static class Replay
{
    private const string Operation = "forge.tools/call";

    internal static void Verify(ForgeTrace trace)
    {
        Run(trace, new ForgeProtocolHost());
        var reused = new ForgeProtocolHost();
        Run(trace, reused);
        Run(trace, reused);
    }

    internal static void Run(ForgeTrace trace, ForgeProtocolHost host)
    {
        trace.Validate(host);
        var world = new AiWorld();
        var graph = new HfsmGraph { Root = "forge" }.Add("forge", _ => Enumerable.Empty<AiStep>().GetEnumerator());
        var agent = new AiAgent(new HfsmInstance(graph));
        world.Add(agent);
        // The log contains inputs only. Expectations never flow into the dispatcher.
        var log = new ReplayLog(1, trace.Calls.Select(call => new ReplayEvent.External(
            agent.Id.ToString(), Operation, new JsonObject
            {
                ["name"] = call.Tool, ["arguments"] = call.Input.DeepClone()
            }.ToJsonString())).ToArray());
        var driver = new ReplayDriver(world, log, []);
        EventCursor cursor = default;
        var root = Directory.CreateTempSubdirectory("forge-replay-");
        try
        {
            while (!driver.IsComplete)
            {
                var call = trace.Calls[driver.Cursor];
                driver.ApplyNext();
                if (!agent.Events.TryConsume(ref cursor, (ExternalReplayEvent e) => e.Type == Operation, out var evt))
                    throw new InvalidOperationException($"Missing Dominatus event {driver.Cursor}.");
                var parameters = JsonNode.Parse(evt.JsonPayload)!.AsObject();
                var directory = Path.Combine(root.FullName, $"slot-{call.Slot}");
                if (call.Tool == "forge_invoke") parameters["arguments"]!["outputDirectory"] = directory;
                var message = new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = driver.Cursor, ["method"] = "tools/call", ["params"] = parameters
                };
                var before = Snapshot(root);
                var response = ForgeMcpServer.Handle(host, message.ToJsonString(), root.FullName)!;
                var actual = ForgeTrace.Outcome(call.Tool, response);
                var failed = actual["isError"]!.GetValue<bool>();
                if ((failed || call.Tool != "forge_invoke") && !before.SequenceEqual(Snapshot(root)))
                    throw new InvalidDataException($"Call {driver.Cursor} changed artifacts on a refusal or read.");
                if (!JsonNode.DeepEquals(call.Expect, actual))
                    throw new Mismatch($"Call {driver.Cursor} ({call.Tool}) expected {call.Expect.ToJsonString()}, got {actual.ToJsonString()}.");
                if (failed || call.Tool != "forge_invoke") continue;
                foreach (var item in actual["build"]!["artifacts"]!.AsArray())
                {
                    var name = item!["name"]!.GetValue<string>();
                    if (name != Path.GetFileName(name)) throw new InvalidDataException("Expected a local artifact name.");
                    var bytes = File.ReadAllBytes(Path.Combine(directory, name));
                    if (ForgeTrace.Digest(bytes) != item["sha256"]!.GetValue<string>() || bytes.LongLength != item["size"]!.GetValue<long>())
                        throw new InvalidDataException($"Call {driver.Cursor} artifact {name} differs from its receipt.");
                }
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static IEnumerable<KeyValuePair<string, string>> Snapshot(DirectoryInfo root) =>
        root.EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal)
            .Select(f => KeyValuePair.Create(f.FullName, ForgeTrace.Digest(File.ReadAllBytes(f.FullName)))).ToArray();

    internal sealed class Mismatch(string message) : Exception(message);
}
