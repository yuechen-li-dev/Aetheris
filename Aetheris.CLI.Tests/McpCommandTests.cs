using System.Text.Json.Nodes;

namespace Aetheris.CLI.Tests;

public sealed class McpCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mcp").FullName;
    private readonly List<string[]> _ran = [];
    public void Dispose() => Directory.Delete(_root, true);

    private JsonObject Ask(string method, JsonObject parameters, int code = 0, string output = "{}", string error = "") =>
        new McpCommand(_root, TimeSpan.FromSeconds(5), false, (words, _, _) => { _ran.Add(words); return (code, output, error); })
            .Handle(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString())!;

    private JsonObject Call(string tool, JsonObject arguments, int code = 0, string output = "{}") => Ask("tools/call", new() { ["name"] = tool, ["arguments"] = arguments }, code, output);
    private static (string Text, bool Error) Said(JsonObject answer) => (answer["result"]!["content"]![0]!["text"]!.GetValue<string>(), answer["result"]!["isError"]?.GetValue<bool>() ?? false);

    [Fact]
    public void EveryListedToolNamesACommandWithTheOptionsItPasses()
    {
        var tools = Ask("tools/list", [])["result"]!["tools"]!.AsArray();
        Assert.Contains(tools, t => t!["name"]!.GetValue<string>() == "aetheris_run");
        foreach (var tool in tools.Where(t => !t!["name"]!.GetValue<string>().StartsWith("aetheris_", StringComparison.Ordinal)))
        {
            var properties = tool!["inputSchema"]!["properties"]!.AsObject(); var given = new JsonObject();
            foreach (var (name, schema) in properties)
                given[name] = schema!["enum"] is JsonArray choices ? choices[0]!.DeepClone() : schema["type"]!.GetValue<string>() == "number" ? 1 : "x";
            _ran.Clear(); Assert.Equal(("ok", false), Said(Call(tool["name"]!.GetValue<string>(), given, output: "ok")));
            var words = _ran.Single(); var help = new StringWriter();
            var command = words.TakeWhile(w => w != "x").ToArray();
            CliRunner.Run([.. command, "--help"], help, help);
            foreach (var option in words.Where(w => w.StartsWith("--", StringComparison.Ordinal)).Distinct())
                Assert.True(help.ToString().Contains(option, StringComparison.Ordinal), $"`{string.Join(' ', command)}` does not document {option}.");
        }
    }

    [Fact]
    public void AFindingIsAnAnswerAndAFailureIsAnError()
    {
        // `check` and `diff` use their exit code to report what they found.
        Assert.Equal((false, true), (Said(Call("part_check", new() { ["part"] = "a.step" }, 0, "found")).Error, Said(Call("part_check", new() { ["part"] = "a.step" }, 9, "broke")).Error));
        Assert.Contains("exit code 9", Said(Call("part_check", new() { ["part"] = "a.step" }, 9, "broke")).Text);
    }

    [Fact]
    public void ItKeepsToItsFolderAndRefusesWhatCannotRunThere()
    {
        foreach (var words in new[] { new[] { "analyze", "/etc/hostname" }, ["analyze", "../x.step"], ["build", "a.firmament", "--out=/tmp/x.step"], ["view", "a.step"] })
            Assert.True(Said(Call("aetheris_run", new() { ["args"] = new JsonArray([.. words.Select(w => (JsonNode)w)]) })).Error, string.Join(' ', words));
        Assert.Empty(_ran);
        Assert.Contains("takes", Call("part_mesh", new() { ["part"] = "a.step", ["output"] = "a.stl" }).ToJsonString());
        Assert.Null(new McpCommand(_root, TimeSpan.FromSeconds(1), false, (_, _, _) => default).Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
    }

    [Fact]
    public void ALongAnswerIsSavedWhole()
    {
        var (text, _) = Said(Call("aetheris_run", new() { ["args"] = new JsonArray("analyze") }, 0, new string('a', 500_000)));
        Assert.True(text.Length < 100_000); Assert.Contains("more characters", text);
        Assert.Equal(500_000, new FileInfo(Directory.GetFiles(Path.Combine(_root, "artifacts/local/mcp")).Single()).Length);
    }
}
