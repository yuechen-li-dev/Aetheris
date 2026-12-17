using System.Text.Json.Nodes;
using Aetheris.Forge.Host;

namespace Aetheris.Forge.Host.Tests;

/// <summary>Forge Host's MCP mode: a stdio JSON-RPC session that lists, describes and invokes
/// templates with the protocol's own binding, diagnostics and artifacts.</summary>
public sealed class ForgeMcpServerTests
{
    private const string Paperclip = "Standard.Products.Office.Paperclip";
    private const string Enclosure = "Standard.SheetMetal.ElectronicsEnclosure";

    [Fact]
    public void SessionInitializesListsToolsAndAnswersOnlyRequests()
    {
        var responses = Session(Path.GetTempPath(),
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"nope"}""",
            "not json");

        Assert.Equal(4, responses.Count);
        Assert.Equal("2025-06-18", responses[0]["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal(ForgeMcpServer.ServerName, responses[0]["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Equal(["forge_list", "forge_describe", "forge_invoke"],
            responses[1]["result"]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.Equal(-32601, responses[2]["error"]!["code"]!.GetValue<int>());
        Assert.Equal(-32700, responses[3]["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public void InvokeWritesArtifactsAndRefusalsComeBackAsToolErrorsNamingTheConstraint()
    {
        var root = Path.Combine(Path.GetTempPath(), "aetheris-forge-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var responses = Session(root,
                Call(1, "forge_describe", new JsonObject { ["template"] = Paperclip }),
                Call(2, "forge_invoke", new JsonObject { ["template"] = Paperclip,
                    ["arguments"] = new JsonObject { ["P"] = new JsonObject { ["wireDiameter"] = "1.2 mm" } } }),
                Call(3, "forge_invoke", new JsonObject { ["template"] = Enclosure,
                    ["arguments"] = new JsonObject { ["lidLipHeight"] = "1 mm" } }),
                Call(4, "forge_describe", new JsonObject { ["template"] = "Standard.Nope" }));

            Assert.False(responses[0]["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("WireDiameter", Text(responses[0]));

            Assert.False(responses[1]["result"]!["isError"]!.GetValue<bool>());
            var built = JsonNode.Parse(Text(responses[1]))!;
            var directory = built["outputDirectory"]!.GetValue<string>();
            Assert.StartsWith(Path.Combine(root, "forge-out", Paperclip), directory);
            Assert.True(File.Exists(Path.Combine(directory, "paperclip.step")));

            Assert.True(responses[2]["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("firmament-template-require-failed", Text(responses[2]));
            Assert.Contains("LipFits", Text(responses[2]));
            Assert.False(Directory.Exists(Path.Combine(root, "forge-out", Enclosure))
                && Directory.EnumerateFileSystemEntries(Path.Combine(root, "forge-out", Enclosure)).Any());

            Assert.True(responses[3]["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("forge-host-template-not-found", Text(responses[3]));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string Call(int id, string tool, JsonObject arguments) => new JsonObject
    {
        ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
        ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
    }.ToJsonString();

    private static string Text(JsonNode response) => response["result"]!["content"]![0]!["text"]!.GetValue<string>();

    private static List<JsonNode> Session(string workingDirectory, params string[] lines)
    {
        var output = new StringWriter();
        Assert.Equal(0, ForgeMcpServer.Run(new StringReader(string.Join("\n", lines) + "\n"), output, workingDirectory));
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!).ToList();
    }
}
