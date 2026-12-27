using System.Globalization;
using Aetheris.Partdown;

const string Usage = """
    aetheris-partdown export PART.part --shapekit COMMAND [--out PART.step] [--set name=value]... [--face NAME]...

    Exports a Partdown part as STEP and writes PART.faces.json beside it, so a Firmament
    Declare block can use the part's own face names and parameters.
    aetheris-partdown build PROJECT.firmasm --shapekit COMMAND

    Exports the members of the project's part families that are missing or out of date.

    --shapekit  the ShapeKit command to run. This tool does not contain one.
    --set       build with another parameter value. The .part file is not changed.
    --face      also name this face, such as 'bolts[2].wall'. Fails if it is not there.
    """;

if (args is ["build", var project, "--shapekit", var shapekit])
{
    try { return PartdownFamilies.Build(project, PartdownExport.ShapeKit(shapekit), Console.Out, Console.Error) ? 0 : 1; }
    catch (Exception error) when (error is PartdownException or IOException) { Console.Error.WriteLine(error.Message); return 1; }
}
if (args is not ["export", var input, ..]) { Console.Error.WriteLine(Usage); return 2; }
string? command = null, output = null;
var values = new Dictionary<string, double>(StringComparer.Ordinal);
var faces = new List<string>();
for (var i = 2; i < args.Length; i += 2)
{
    var value = i + 1 < args.Length ? args[i + 1] : null;
    if (value is null) { Console.Error.WriteLine($"{args[i]} needs a value."); return 2; }
    switch (args[i])
    {
        case "--shapekit": command = value; break;
        case "--out": output = value; break;
        case "--face": faces.Add(value); break;
        case "--set" when value.Split('=') is [var name, var text] && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number): values[name] = number; break;
        default: Console.Error.WriteLine($"Unknown option '{args[i]} {value}'.\n{Usage}"); return 2;
    }
}
if (command is null) { Console.Error.WriteLine("--shapekit is required."); return 2; }
output ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input))!, Path.GetFileName(input).Split('.')[0] + ".step");
if (!output.EndsWith(".step", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("--out must end in .step."); return 2; }
try
{
    var beside = Path.GetDirectoryName(Path.GetFullPath(output)) == Path.GetDirectoryName(Path.GetFullPath(input));
    var result = PartdownExport.Run(new PartdownSource(File.ReadAllText(input)).With(values), PartdownExport.ShapeKit(command), faces, beside ? Path.GetFileName(input) : null);
    var names = output[..^".step".Length] + ".faces.json";
    File.WriteAllText(output, result.Step);
    File.WriteAllText(names, result.FaceNames);
    Console.WriteLine($"{output}\n{names}: {result.Resolved.Count} face names");
    return 0;
}
catch (Exception error) when (error is PartdownException or IOException) { Console.Error.WriteLine(error.Message); return 1; }
