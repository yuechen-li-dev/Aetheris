using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aetheris.CLI;

/// <summary>
/// <c>aetheris mcp</c>: the whole command line as a Model Context Protocol server over stdio (newline-delimited JSON-RPC 2.0).
/// The everyday jobs have tools with typed arguments; <c>aetheris_run</c> runs any other command and <c>aetheris_help</c> says
/// what it takes. Each call runs in its own process, so a job that hangs, crashes or leaves state behind costs that call
/// alone. Stdout carries protocol messages only.
/// </summary>
internal sealed class McpCommand(string root, TimeSpan timeout, bool anywhere, Func<string[], TimeSpan, string, (int Code, string Out, string Error)> run)
{
    private const string Usage = "Usage: aetheris mcp [--root <folder>] [--timeout <seconds>] [--allow-outside-root]";
    private const string ProtocolVersion = "2025-06-18";
    // About 15,000 tokens. A longer answer is saved beside the work and its head returned.
    private const int LongestAnswer = 60_000;
    private static readonly string[] NotHere = ["mcp", "view"];
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(string[] args, TextReader input, TextWriter stdout, TextWriter stderr)
    {
        var root = Directory.GetCurrentDirectory(); var timeout = TimeSpan.FromMinutes(10); var anywhere = false;
        for (var i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "-h" or "--help":
                    CommandHelp.Write(stdout, Usage, "Serve every aetheris command to an AI agent over the Model Context Protocol. Files are read and written under --root, the current folder unless given.", "aetheris mcp --root ./parts");
                    return 0;
                case "--root" when i + 1 < args.Length: root = args[++i]; break;
                case "--allow-outside-root": anywhere = true; break;
                case "--timeout" when i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 86400: timeout = TimeSpan.FromSeconds(s); i++; break;
                default: stderr.WriteLine($"Unknown option or missing value: '{args[i]}'."); stderr.WriteLine(Usage); return 1;
            }
        if (!Directory.Exists(root)) { stderr.WriteLine($"Root folder not found: {root}"); return 1; }
        new McpCommand(Real(Path.GetFullPath(root)), timeout, anywhere, Spawn).Serve(input, stdout);
        return 0;
    }

    internal void Serve(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || Handle(line) is not { } response) continue;
            output.Write(response.ToJsonString(Plain) + "\n"); output.Flush();
        }
    }

    /// <summary>One message in, its answer out; null for a notification.</summary>
    internal JsonObject? Handle(string line)
    {
        JsonObject? message;
        try { message = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException e) { return Error(null, -32700, "Parse error: " + e.Message); }
        if (message is null) return Error(null, -32600, "Expected one JSON object.");
        if (message["id"]?.DeepClone() is not { } id) return null;
        try
        {
            var parameters = message["params"] as JsonObject;
            return message["method"]?.GetValue<string>() switch
            {
                "initialize" => Result(id, new JsonObject
                {
                    ["protocolVersion"] = parameters?["protocolVersion"]?.GetValue<string>() ?? ProtocolVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "aetheris", ["version"] = typeof(McpCommand).Assembly.GetName().Version?.ToString(3) ?? "0" },
                    ["instructions"] = "Aetheris reads, checks, compares, draws and builds mechanical parts (STEP or .firmament source). Start from the typed tools. "
                        + "part_drawing returns the drawing's tables as text: hole positions, face levels and every stated tolerance, each row naming its feature, so read those rather than the picture. "
                        + "The same feature names (H3.2, FLAT Z 12) are used by part_check and part_diff. For anything else call aetheris_help, then aetheris_run. "
                        + "Paths are relative to " + root + ".",
                }),
                "ping" => Result(id, new JsonObject()),
                "tools/list" => Result(id, new JsonObject { ["tools"] = new JsonArray(Tools.Select(t => (JsonNode)t.Describe()).ToArray()) }),
                "tools/call" => Result(id, Call(parameters)),
                var method => Error(id, -32601, $"Method '{method}' is not supported."),
            };
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException) { return Error(id, -32602, e.Message); }
    }

    private sealed record Argument(string Name, string Type, string Description, bool Required = false, string? Flag = null, string[]? Values = null);

    /// <param name="Command">The words before the positional arguments.</param>
    /// <param name="Fine">Exit codes that are an answer, not a failure.</param>
    private sealed record Tool(string Name, string Description, string[] Command, Argument[] Arguments, string[] Always, int[] Fine, bool ReadOnly)
    {
        public JsonObject Describe()
        {
            var properties = new JsonObject();
            foreach (var a in Arguments)
            {
                var schema = new JsonObject { ["type"] = a.Type, ["description"] = a.Description };
                if (a.Values is not null) schema["enum"] = new JsonArray(a.Values.Select(v => (JsonNode)v).ToArray());
                if (a.Type == "array") schema["items"] = new JsonObject { ["type"] = "string" };
                properties[a.Name] = schema;
            }
            return new()
            {
                ["name"] = Name, ["description"] = Description,
                ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = new JsonArray(Arguments.Where(a => a.Required).Select(a => (JsonNode)a.Name).ToArray()), ["additionalProperties"] = false },
                ["annotations"] = new JsonObject { ["readOnlyHint"] = ReadOnly },
            };
        }
    }

    private static readonly Argument Part = new("part", "string", "STEP (.step, .stp) or .firmament file.", true);

    private static readonly Tool[] Tools =
    [
        new("part_drawing", "Draw a part and return the drawing as text tables: overall levels, hole types and positions, slots, bosses, rounds, and every datum and tolerance the file states. Also writes PDF, SVG, DXF and PowerPoint. State the general tolerance and material if you know them; otherwise the sheets say they are open.",
            ["drawing", "generate"], [Part, new("out", "string", "Folder for the files. Default: drawings/<part name>.", Flag: "--out-dir"), new("linearTolerance", "number", "General tolerance, ± mm.", Flag: "--linear-tolerance"),
                new("angularTolerance", "number", "General angular tolerance, ± degrees.", Flag: "--angular-tolerance"), new("material", "string", "Material for the title block.", Flag: "--material")], ["--json"], [0], false),
        new("part_check", "Check a part against machining, sheet metal, molding and printing limits. Returns each rule's limit, where it came from, the worst place and every place outside it. 'NotMeasured' is not a pass.",
            ["check"], [Part, new("process", "string", "One or more of machining, sheetmetal, molding, additive, separated by commas. Default: all.", Flag: "--process"), new("shop", "string", "A .firmament file with the shop's own limits.", Flag: "--shop"),
                new("material", "string", "Molding resin, such as ABS or PA66.", Flag: "--material"), new("pull", "string", "Mold opening direction: +Z, -X or x,y,z.", Flag: "--pull"), new("build", "string", "Print direction (up).", Flag: "--build")], ["--json"], [0, 2], true),
        new("part_diff", "Compare two revisions of a part. Returns a diff with one hunk a feature: holes, flats, rounds, datums and tolerances added (+), removed (-) or changed.",
            ["diff"], [new("before", "string", "The older part.", true), new("after", "string", "The newer part.", true), new("tolerance", "number", "Smallest difference that counts, mm. Default 0.002.", Flag: "--tolerance")], [], [0, 2], true),
        new("part_analyze", "Topology, surfaces, extents, units and semantic PMI of a STEP file, with STEP entity numbers.", ["analyze"], [new("part", "string", "STEP file.", true)], ["--json"], [0], true),
        new("aetheris_help", "Without a command, every aetheris command with one line on each. With one, its usage and an example. Use before aetheris_run.", [], [new("command", "string", "Command words, such as \"sheetmetal\" or \"cnc-setup\".")], [], [0], true),
        new("aetheris_run", "Run any aetheris command. 'args' is the command line as separate words. Add \"--json\" where a command offers it.", [], [new("args", "array", "For example [\"sheetmetal\", \"flatten\", \"bracket.step\", \"--svg\", \"flat.svg\", \"--json\"].", true)], [], [0], false),
        new("part_editable_features", "Holes, finishes, pockets and patterns of a supplier's STEP that can be edited in place, with ready-made Firmament edit templates.", ["imported-features", "inspect"],
            [new("part", "string", "STEP file.", true), new("importTolerance", "number", "Import tolerance in mm. Default 0.001.", Flag: "--import-tolerance")], ["--json"], [0], true),
        new("source_validate", "Validate Firmament source. Returns diagnostics with codes, lines and suggested fixes.", ["validate"], [new("source", "string", ".firmament file.", true)], ["--json"], [0, 1], true),
        new("source_build", "Build Firmament source to STEP.", ["build"], [new("source", "string", ".firmament file.", true), new("out", "string", "STEP file to write.", Flag: "--out")], ["--json"], [0], false),
        new("part_mesh", "Write a mesh of a part: 3MF, STL or OBJ by the output's extension.", ["mesh"], [Part, new("out", "string", "Mesh file to write.", true, "--out")], [], [0], false),
    ];

    private JsonObject Call(JsonObject? parameters)
    {
        var name = parameters?["name"]?.GetValue<string>() ?? throw new InvalidOperationException("tools/call needs a tool name.");
        var given = parameters["arguments"] as JsonObject ?? [];
        if (name == "aetheris_help")
        {
            var about = (given["command"]?.GetValue<string>() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var help = run([.. about, "--help"], TimeSpan.FromSeconds(60), root);
            return Text(help.Out.Length > 0 ? help.Out : help.Error, help.Code != 0 && help.Out.Length == 0);
        }
        if (name == "aetheris_run")
        {
            var words = (given["args"] as JsonArray)?.Select(a => a?.GetValue<string>() ?? "").ToArray();
            if (words is not { Length: > 0 }) throw new InvalidOperationException("aetheris_run needs 'args', for example [\"sheetmetal\", \"flatten\", \"bracket.step\"].");
            return Answer(words, null, name);
        }
        if (Tools.FirstOrDefault(t => t.Name == name) is not { } tool || tool.Command.Length == 0) throw new InvalidOperationException($"There is no tool '{name}'.");
        if (given.Select(p => p.Key).FirstOrDefault(k => tool.Arguments.All(a => a.Name != k)) is { } unknown)
            throw new InvalidOperationException($"{name} has no argument '{unknown}'. It takes {string.Join(", ", tool.Arguments.Select(a => a.Name))}.");
        var positional = new List<string>(); var options = new List<string>();
        foreach (var a in tool.Arguments)
        {
            var value = given[a.Name] is JsonValue v ? v.TryGetValue<string>(out var text) ? text : v.ToJsonString() : null;
            if (string.IsNullOrWhiteSpace(value)) { if (a.Required) throw new InvalidOperationException($"{name} needs '{a.Name}': {a.Description}"); continue; }
            // A value that starts with a dash would be read as an option, unless it is a number or a direction.
            if (value.StartsWith('-') && !(a.Type == "number" || a.Name is "pull" or "build")) throw new InvalidOperationException($"'{a.Name}' cannot start with a dash.");
            if (a.Flag is null) positional.Add(value); else options.AddRange([a.Flag, value]);
        }
        if (name == "part_drawing" && !options.Contains("--out-dir")) options.AddRange(["--out-dir", "drawings/" + Path.GetFileNameWithoutExtension(positional[0])]);
        return Answer([.. tool.Command, .. positional, .. options, .. tool.Always], tool, name);
    }

    private JsonObject Answer(string[] words, Tool? tool, string name)
    {
        if (NotHere.Contains(words[0])) return Text($"'{words[0]}' opens a window or a server and cannot run here.", true);
        if (!anywhere && words.FirstOrDefault(Outside) is { } path)
            return Text($"'{path}' is outside {root}. Copy the file in, or start the server with a wider --root.", true);
        var (code, output, error) = run(words, timeout, root);
        var fine = (tool?.Fine ?? [0]).Contains(code); var text = output;
        if (fine && name == "part_drawing") text = Drawing(output) ?? output;
        if (!fine || text.Trim().Length == 0) text = string.Join("\n", new[] { text.Trim(), error.Trim() }.Where(t => t.Length > 0));
        if (text.Length == 0) text = fine ? "Done." : $"The command stopped with exit code {code} and said nothing.";
        else if (!fine) text += $"\n(exit code {code})";
        if (text.Length > LongestAnswer)
        {
            var file = Path.Combine("artifacts", "local", "mcp", $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{words[0]}.txt"); Directory.CreateDirectory(Path.Combine(root, Path.GetDirectoryName(file)!));
            File.WriteAllText(Path.Combine(root, file), text);
            text = text[..LongestAnswer] + $"\n… {text.Length - LongestAnswer} more characters. The whole answer is in {file.Replace('\\', '/')}.";
        }
        return Text(text, !fine);
    }

    /// <summary>The drawing's own words in place of a list of file names.</summary>
    private static string? Drawing(string output)
    {
        if (!output.TrimStart().StartsWith('{') || JsonNode.Parse(output) is not JsonObject made || made["textPath"]?.GetValue<string>() is not { } path || !File.Exists(path)) return null;
        string File_(string key) => Path.GetFileName(made[key]?.GetValue<string>() ?? "");
        return $"Files in {Path.GetDirectoryName(path)}: {File_("pdfPath")}, {File_("svgPath")}, {File_("dxfPath")}, {File_("pptxPath")}, {File_("drawingIrPath")}\n\n" + File.ReadAllText(path);
    }

    /// <summary>A guard against slips, not a sandbox: source files may themselves name others.</summary>
    private bool Outside(string word)
    {
        if (word.StartsWith("--", StringComparison.Ordinal) && word.IndexOf('=') is var equals and > 0) word = word[(equals + 1)..];
        else if (word.StartsWith('-')) return false;
        if (word.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !(Path.IsPathRooted(word) || word.Contains("..", StringComparison.Ordinal) || Path.Exists(Path.Combine(root, word)))) return false;
        var full = Real(Path.GetFullPath(word, root));
        return !(full + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>The path with every link along it followed, as far as it exists.</summary>
    private static string Real(string path)
    {
        var walked = Path.GetPathRoot(path)!;
        foreach (var part in path[walked.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            walked = Path.Combine(walked, part);
            FileSystemInfo info = Directory.Exists(walked) ? new DirectoryInfo(walked) : new FileInfo(walked);
            if (info.Exists && info.LinkTarget is not null) walked = info.ResolveLinkTarget(true)?.FullName ?? walked;
        }
        return walked;
    }

    private static (int, string, string) Spawn(string[] words, TimeSpan limit, string folder)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = folder, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "aetheris.dll"));
        foreach (var word in words) start.ArgumentList.Add(word);
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        if (!process.WaitForExit(limit))
        {
            process.Kill(entireProcessTree: true); process.WaitForExit();
            return (-1, "", $"Stopped after {limit.TotalSeconds:0} seconds. Start the server with a longer --timeout for jobs like this.");
        }
        process.WaitForExit();
        return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }

    private static JsonObject Text(string text, bool isError) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = isError };
    private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    private static JsonObject Error(JsonNode? id, int code, string message) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
