using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aetheris.Forge.Host;

/// <summary>
/// Forge Host as a Model Context Protocol server over stdio (newline-delimited JSON-RPC 2.0).
/// The three tools are the three protocol operations: list, describe and invoke, with the same
/// semantics, diagnostics and artifacts as the process commands. Stdout carries only protocol
/// messages; anything else the process writes goes to stderr.
/// </summary>
public static class ForgeMcpServer
{
    public const string ServerName = "aetheris-forge";
    private const string DefaultMcpVersion = "2025-06-18";

    public static int Run(TextReader input, TextWriter output, string workingDirectory)
        => Run(input, output, workingDirectory, null);

    internal static int Run(TextReader input, TextWriter output, string workingDirectory, Action<string, JsonObject>? observed)
    {
        var host = new ForgeProtocolHost();
        // The kernel never writes to Console.Out by contract, but a stray line would corrupt the stream.
        var console = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            while (input.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var response = Handle(host, line, workingDirectory);
                if (response is null) continue;
                output.WriteLine(response.ToJsonString());
                output.Flush();
                // Return the real operation before an optional recorder tries to reduce it.
                observed?.Invoke(line, response);
            }
            return 0;
        }
        finally
        {
            Console.SetOut(console);
        }
    }

    /// <summary>One JSON-RPC message in, the response out (null for notifications).</summary>
    internal static JsonObject? Handle(ForgeProtocolHost host, string line, string workingDirectory)
    {
        JsonObject? message;
        try { message = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException exception) { return Error(null, -32700, "Parse error: " + exception.Message); }
        if (message is null) return Error(null, -32600, "Invalid request: expected a JSON object.");

        var id = message["id"]?.DeepClone();
        if (id is null) return null; // notifications (initialized, cancelled) need no answer
        var parameters = message["params"] as JsonObject;
        try
        {
            var method = message["method"]?.GetValue<string>();
            return method switch
            {
                "initialize" => Result(id, new JsonObject
                {
                    ["protocolVersion"] = parameters?["protocolVersion"]?.GetValue<string>() ?? DefaultMcpVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = host.GetHostInfo().AetherisVersion },
                    ["instructions"] = "Aetheris Forge builds manufacturable parts from typed product templates. Call forge_list, then "
                        + "forge_describe for a template's parameters (names, units, defaults, allowed values, constraints), then "
                        + "forge_invoke with only the values you want to change. Lengths are strings with units, e.g. \"120 mm\".",
                }),
                "ping" => Result(id, new JsonObject()),
                "tools/list" => Result(id, new JsonObject { ["tools"] = Tools() }),
                "tools/call" => Result(id, Call(host, parameters, workingDirectory)),
                _ => Error(id, -32601, $"Method '{method}' is not supported."),
            };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return Error(id, -32602, "Invalid params: " + exception.Message);
        }
    }

    private static JsonArray Tools() =>
    [
        Tool("forge_list", "List the public Forge templates: stable id, human signature and output kind.", new JsonObject()),
        Tool("forge_describe", "Describe one template: parameters with types, units (mm, deg), defaults, allowed enum values and "
            + "record fields; named constraints; and the artifacts it can produce.",
            new JsonObject { ["template"] = Str("Stable template id from forge_list.") }, "template"),
        Tool("forge_invoke", "Build one part from a template and write its artifacts. Arguments use the names forge_describe gives "
            + "(case-insensitive). Omitted values take their defaults; a record parameter may be given partially and only the "
            + "named fields change. Constraint failures come back as diagnostics naming the constraint.",
            new JsonObject
            {
                ["template"] = Str("Stable template id from forge_list."),
                ["arguments"] = new JsonObject { ["type"] = "object", ["description"] = "Parameter values, e.g. {\"width\": \"120 mm\", \"kFactor\": 0.42}." },
                ["artifacts"] = new JsonObject
                {
                    ["type"] = "array", ["description"] = "Artifacts to write; the template's defaults when omitted.",
                    ["items"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Enum.GetNames<ForgeArtifactKind>().Select(n => (JsonNode)n).ToArray()) },
                },
                ["outputDirectory"] = Str("Directory for the artifacts. Default: forge-out/<template>/<timestamp> under the server's working directory."),
            }, "template"),
    ];

    private static JsonObject Call(ForgeProtocolHost host, JsonObject? parameters, string workingDirectory)
    {
        var name = parameters?["name"]?.GetValue<string>() ?? throw new InvalidOperationException("tools/call requires a tool name.");
        var arguments = parameters["arguments"] as JsonObject ?? new JsonObject();
        string Template() => arguments["template"]?.GetValue<string>() is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"{name} requires 'template'.");
        switch (name)
        {
            case "forge_list":
                return Text(JsonSerializer.Serialize(host.ListTemplates(), ForgeProtocolJsonContext.Default.ForgeTemplateListResponse), false);
            case "forge_describe":
            {
                var description = host.DescribeTemplate(Template());
                return description is null
                    ? Text($"forge-host-template-not-found: Public template '{Template()}' was not found. Call forge_list for the ids.", true)
                    : Text(JsonSerializer.Serialize(description, ForgeProtocolJsonContext.Default.ForgeTemplateDescription), false);
            }
            case "forge_invoke":
            {
                var template = Template();
                // The request goes through the protocol's own contract, so MCP and the process command bind identically.
                var request = JsonSerializer.Deserialize(new JsonObject
                {
                    ["protocolVersion"] = ForgeHostProtocol.Version,
                    ["arguments"] = arguments["arguments"]?.DeepClone() ?? new JsonObject(),
                    ["artifacts"] = arguments["artifacts"]?.DeepClone(),
                }.ToJsonString(), ForgeProtocolJsonContext.Default.ForgeTemplateInvocationRequest)!;
                var chosen = arguments["outputDirectory"]?.GetValue<string>() is { Length: > 0 } given ? given : null;
                var directory = Path.GetFullPath(chosen is not null
                    ? Path.Combine(workingDirectory, chosen)
                    : Path.Combine(workingDirectory, "forge-out", template,
                        DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)));
                Directory.CreateDirectory(directory);
                var result = host.InvokeTemplate(template, request, directory);
                // A refused build writes nothing; don't leave an empty timestamped folder behind.
                if (!result.Success && chosen is null && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
                var payload = new JsonObject
                {
                    ["outputDirectory"] = result.Success || Directory.Exists(directory) ? directory : null,
                    ["result"] = JsonNode.Parse(JsonSerializer.Serialize(result, ForgeProtocolJsonContext.Default.ForgeTemplateInvocationResult)),
                };
                return Text(payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), !result.Success);
            }
            default:
                return Text($"Unknown tool '{name}'. Tools: forge_list, forge_describe, forge_invoke.", true);
        }
    }

    private static JsonObject Tool(string name, string description, JsonObject properties, params string[] required) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        },
    };

    private static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Text(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };
}
