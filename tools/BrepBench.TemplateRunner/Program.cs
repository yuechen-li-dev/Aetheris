using System.Text.Json;
using Aetheris.Forge.Host;
using Aetheris.Kernel.Core.Step242;

if (args is not [var source, var name, var output])
{
    Console.Error.WriteLine("Usage: BrepBench.TemplateRunner <source.firmament> <template> <output-directory>");
    Console.Error.WriteLine("Read one JSON object of numeric arguments per line. Write one JSON receipt per invocation and a STEP on success.");
    return 2;
}

var template = new ForgeHost().LoadModule(source).ResolveTemplate(name);
Directory.CreateDirectory(output);
var index = 0;
while (Console.ReadLine() is { } line)
{
    if (string.IsNullOrWhiteSpace(line)) continue;
    var invocation = template.Invoke("Probe");
    var arguments = JsonSerializer.Deserialize<Dictionary<string, double>>(line)
        ?? throw new InvalidDataException("Expected a JSON argument object.");
    foreach (var parameter in template.Metadata.Parameters)
    {
        if (!arguments.Remove(parameter.Name, out var value)) continue;
        invocation.Bind(parameter.Name, parameter.TypeName switch
        {
            "Length" => ForgeValue.From(new Length(value)),
            "Angle" => ForgeValue.From(new Angle(value)),
            _ => throw new InvalidDataException($"Unsupported benchmark parameter type '{parameter.TypeName}'."),
        });
    }
    if (arguments.Count > 0)
        throw new InvalidDataException($"Unknown template arguments: {string.Join(", ", arguments.Keys)}.");

    var built = invocation.Compile();
    var path = Path.Combine(output, $"{index:D4}.step");
    if (built.IsSuccess) File.WriteAllText(path, built.Artifact!.StepText);
    var reimported = built.IsSuccess ? Step242Importer.ImportBody(built.Artifact!.StepText) : null;
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        index,
        status = built.IsSuccess ? "ok" : "refused",
        specialization = built.TemplateSpecializationIdentity,
        diagnostics = built.Diagnostics.Select(diagnostic => new { diagnostic.Code, diagnostic.Message, diagnostic.Source }),
        reimportedShells = reimported?.IsSuccess == true ? (int?)reimported.Value.Topology.Shells.Count() : null,
        reimportDiagnostics = reimported?.Diagnostics.Select(diagnostic => diagnostic.Message),
    }));
    index++;
}
return 0;
