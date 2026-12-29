using System.Text.Json;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.CLI;

internal static class PresetCommand
{
    private const string Usage = "aetheris preset <file> [--owner <Static node> --field <path> --value <selector> [--cam <part|occurrence> --shop <file>]] [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args is ["--help" or "-h"]) { stdout.WriteLine(Usage); return 0; }
        var json = args.Contains("--json");
        int Error(string code, string message)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = false, code, message }, CliRunner.JsonOptions));
            else stderr.WriteLine(message);
            return 1;
        }
        if (args.Length == 0 || args[0].StartsWith('-')) return Error("preset-usage", Usage);
        var options = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; ++i)
        {
            if (args[i] == "--json") continue;
            if (args[i] is not ("--owner" or "--field" or "--value" or "--cam" or "--shop")
                || i + 1 >= args.Length || !options.TryAdd(args[i], args[i + 1])) return Error("preset-usage", Usage);
            ++i;
        }
        try
        {
            var path = Path.GetFullPath(args[0]);
            var source = File.ReadAllText(path);
            if (options.Count == 0)
            {
                var choices = FirmamentLanguageOutlineService.Outline(source, path, "1").Nodes
                    .SelectMany(n => (n.TemplateControls?.Presets ?? []).Select(p => new { instance = n.Id, preset = p })).ToArray();
                if (choices.Length == 0) return Error("preset-none", "No typed table selection was found. Check the template and its Record argument.");
                if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = true, choices }, CliRunner.JsonOptions));
                else foreach (var x in choices)
                    stdout.WriteLine($"{x.instance}  {x.preset.Owner}  {x.preset.Path} = {x.preset.SelectorText}  " +
                        (x.preset.Editable ? string.Join(", ", x.preset.Options.Select(o => o.Selector)) : "(computed)"));
                return 0;
            }
            if (!options.TryGetValue("--owner", out var owner) || !options.TryGetValue("--field", out var field)
                || !options.TryGetValue("--value", out var value) || options.ContainsKey("--cam") != options.ContainsKey("--shop"))
                return Error("preset-usage", Usage);
            var result = FirmamentPresetReplay.Preview(source, path, "1",
                new("setTablePreset") { Node = owner, Field = field, Value = value }, options.GetValueOrDefault("--cam"),
                options.TryGetValue("--shop", out var shop) ? File.ReadAllText(shop) : null);
            if (json) stdout.WriteLine(JsonSerializer.Serialize(result, CliRunner.JsonOptions));
            else
            {
                foreach (var r in result.References)
                    stdout.WriteLine($"{r.Status}  {r.Kind}  {r.Scope}  {r.Name}  {r.Advice}".TrimEnd());
                foreach (var d in result.Diagnostics) stderr.WriteLine($"{d.Revision}  {d.Code}  {d.Message}");
                stdout.WriteLine(result.Success ? "Replay passed. Source unchanged." : "Replay refused. Source unchanged.");
            }
            return result.Success ? 0 : 1;
        }
        catch (FirmamentLanguageEditException error) { return Error(error.Code, error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return Error("preset-input", error.Message); }
    }
}
