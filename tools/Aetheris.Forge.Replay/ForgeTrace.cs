using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Aetheris.Forge.Host;

namespace Aetheris.Forge.Replay;

internal sealed record ToolCall(string Tool, JsonObject Input, int Slot, JsonObject Expect);

internal sealed record ForgeTrace(int Version, string Revision, int Protocol, string[] Tools, ToolCall[] Calls)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static ForgeTrace Empty(ForgeProtocolHost host)
    {
        var info = host.GetHostInfo();
        var response = ForgeMcpServer.Handle(host, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", ".")!;
        var tools = response["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToArray();
        return new(1, info.AetherisVersion, info.ProtocolVersion, tools, []);
    }

    internal void Validate(ForgeProtocolHost host)
    {
        var current = Empty(host);
        if (Version != current.Version || Protocol != current.Protocol || !Tools.SequenceEqual(current.Tools)
            || string.IsNullOrWhiteSpace(Revision) || Calls.Length == 0)
            throw new InvalidDataException("Session version, protocol or tool list differs, or the session is empty.");
        foreach (var call in Calls)
        {
            if (call is null || !Tools.Contains(call.Tool) || call.Slot < 0 || call.Input.ContainsKey("outputDirectory")
                || call.Expect["isError"] is not JsonValue flag || !flag.TryGetValue<bool>(out _))
                throw new InvalidDataException("Expected a declared tool, local output slot and boolean isError assertion.");
        }
    }

    internal static ForgeTrace Load(string path) =>
        JsonSerializer.Deserialize<ForgeTrace>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Missing session.");

    internal void Save(string path, bool replace = false)
    {
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(file, this, Json);
        File.Move(temp, path, overwrite: replace);
    }

    // All fields except run time, host revision and the external output path stay under comparison.
    internal static JsonObject Outcome(string tool, JsonObject response)
    {
        if (response["error"] is JsonObject error)
            return new() { ["isError"] = true, ["rpcError"] = error.DeepClone() };
        var result = response["result"]!;
        var failed = result["isError"]!.GetValue<bool>();
        var text = result["content"]![0]!["text"]!.GetValue<string>();
        if (failed && !text.StartsWith('{'))
            return new() { ["isError"] = true, ["message"] = text };
        var payload = JsonNode.Parse(text)!.AsObject();
        if (tool != "forge_invoke")
            return new() { ["isError"] = failed, ["sha256"] = Digest(System.Text.Encoding.UTF8.GetBytes(payload.ToJsonString())) };
        var built = payload["result"]!.AsObject();
        built.Remove("executionMilliseconds");
        built["identity"]!.AsObject().Remove("aetherisVersion");
        return new() { ["isError"] = failed, ["build"] = built.DeepClone() };
    }

    internal static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

internal sealed class Recorder
{
    private readonly string directory;
    private readonly string workingDirectory;
    private readonly ForgeTrace header = ForgeTrace.Empty(new ForgeProtocolHost());
    private readonly List<ToolCall> calls = [];
    private readonly Dictionary<string, int> slots = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private int nextSlot;

    internal Recorder(string directory, string workingDirectory)
    {
        this.directory = directory;
        this.workingDirectory = workingDirectory;
        Directory.CreateDirectory(directory);
        // Reserve a new session. Never replace a previous recording.
        using var file = new FileStream(Path.Combine(directory, "session.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(file, header, ForgeTrace.Json);
    }

    internal void Observe(string line, JsonObject response)
    {
        // JSON-RPC errors are malformed envelopes, not dispatched CAD operations.
        if (response["error"] is not null) return;
        if (JsonNode.Parse(line) is not JsonObject message || message["method"]?.ToString() != "tools/call"
            || message["params"] is not JsonObject parameters || parameters["name"]?.ToString() is not string name
            || !header.Tools.Contains(name)) return;
        var input = parameters["arguments"] as JsonObject ?? new JsonObject();
        var slot = 0;
        if (name == "forge_invoke")
        {
            if (input["outputDirectory"] is JsonValue v && v.TryGetValue<string>(out var path) && path.Length > 0)
            {
                var absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, workingDirectory));
                if (!slots.TryGetValue(absolute, out slot)) slots[absolute] = slot = ++nextSlot;
            }
            else slot = ++nextSlot;
        }
        input.Remove("outputDirectory");
        var expected = ForgeTrace.Outcome(name, response);
        calls.Add(new(name, input, slot, expected));
        var trace = header with { Calls = calls.ToArray() };
        trace.Save(Path.Combine(directory, "session.json"), replace: true);
        if (name != "forge_invoke" || expected["build"]?["success"]?.GetValue<bool>() != false) return;
        var target = Path.Combine(directory, $"failure-{calls.Count:D4}.json");
        if (File.Exists(target)) throw new IOException($"Capture exists: {target}");
        var reduced = Reduction.Minimize(trace);
        if (reduced is not null) reduced.Save(target);
        else Console.Error.WriteLine($"Call {calls.Count} did not reproduce in isolation. Kept the original trace.");
    }
}
