using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Partdown;

/// <summary>Turns Partdown text into STEP text. ShapeKit does this; a test may stand in for it.</summary>
public delegate string PartdownBuilder(string partdown);

public sealed record PartdownExportResult(string Step, string FaceNames, IReadOnlyList<string> Resolved, IReadOnlyList<string> Unresolved);

public static class PartdownExport
{
    /// <summary>Exports the part twice, once as it is and once with name probes, and writes which STEP faces each name means.
    /// <paramref name="sourceFile"/> is the part's file name when it lies beside the STEP file.</summary>
    public static PartdownExportResult Run(PartdownSource source, PartdownBuilder build, IReadOnlyList<string>? extraNames = null, string? sourceFile = null)
    {
        var step = build(source.Text).Replace("\r", "", StringComparison.Ordinal);
        var wanted = (extraNames ?? []).ToHashSet(StringComparer.Ordinal);
        var names = source.CandidateFaces.Concat(wanted).Distinct(StringComparer.Ordinal).ToArray();
        var probe = build(source.Probe(names)).Replace("\r", "", StringComparison.Ordinal);
        var faces = Read(step, probe, names);
        if (wanted.Where(n => !faces.ContainsKey(n)).ToArray() is { Length: > 0 } missing)
            throw new PartdownException($"ShapeKit found no face for {string.Join(", ", missing)}.");
        return new(step, Write(source, step, faces, sourceFile), faces.Keys.ToArray(), names.Where(n => !faces.ContainsKey(n)).ToArray());
    }

    /// <summary>
    /// Entity numbers of the probe export are used for the clean export only when both hold the same solid, entity for
    /// entity. Nothing is matched by geometry.
    /// </summary>
    internal static SortedDictionary<string, IReadOnlyList<int>> Read(string step, string probe, IReadOnlyList<string> names)
    {
        var clean = Solid(step);
        var probed = Solid(probe);
        if (clean.Count == 0 || clean.Count != probed.Count || clean.Any(e => !probed.TryGetValue(e.Key, out var other) || other != e.Value))
            throw new PartdownException("The probe export does not hold the same solid as the part's own export, so its names cannot be used.");
        var inspected = Step242SemanticPmiInspector.Inspect(probe);
        if (!inspected.Success) throw new PartdownException("The probe export's annotations could not be read: " + string.Join(" ", inspected.Diagnostics));
        var found = new SortedDictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        foreach (var item in inspected.Items)
        {
            var name = item.AuthoredName ?? item.Name;
            if (!name.StartsWith(PartdownSource.ProbePrefix, StringComparison.Ordinal)
                || !int.TryParse(name.AsSpan(PartdownSource.ProbePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= names.Count) continue;
            if (item.GeometricFaceEntityIds.Count > 0) found[names[index]] = item.GeometricFaceEntityIds.Distinct().Order().ToArray();
        }
        return found;
    }

    // The solid and everything it is made of.
    private static Dictionary<int, string> Solid(string step)
    {
        var entities = new Dictionary<int, string>();
        foreach (var statement in step[(step.IndexOf("DATA;", StringComparison.Ordinal) + 5)..].Split(";\n"))
        {
            var line = statement.Trim();
            var equals = line.IndexOf('=');
            if (line.StartsWith('#') && equals > 1 && int.TryParse(line.AsSpan(1, equals - 1), out var id)) entities[id] = line[(equals + 1)..].Trim();
        }
        var result = new Dictionary<int, string>();
        var pending = new Stack<int>(entities.Where(e => e.Value.StartsWith("MANIFOLD_SOLID_BREP", StringComparison.Ordinal) || e.Value.StartsWith("BREP_WITH_VOIDS", StringComparison.Ordinal)).Select(e => e.Key));
        while (pending.TryPop(out var id))
            if (entities.TryGetValue(id, out var text) && result.TryAdd(id, text))
                foreach (System.Text.RegularExpressions.Match reference in System.Text.RegularExpressions.Regex.Matches(text, @"'(?:[^']|'')*'|#(?<id>\d+)"))
                    if (reference.Groups["id"].Success) pending.Push(int.Parse(reference.Groups["id"].Value, CultureInfo.InvariantCulture));
        return result;
    }

    private static string Write(PartdownSource source, string step, SortedDictionary<string, IReadOnlyList<int>> faces, string? sourceFile)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new() { Indented = true, NewLine = "\n" }))
        {
            json.WriteStartObject();
            json.WriteString("schema", "aetheris/step-face-names/v1");
            json.WriteString("stepSha256", Hash(step));
            json.WriteString("source", "partdown");
            if (sourceFile is not null) json.WriteString("sourceFile", sourceFile);
            json.WriteString("sourceSha256", Hash(source.FileText.Replace("\r", "", StringComparison.Ordinal)));
            json.WriteStartObject("parameters");
            foreach (var p in source.Parameters)
            {
                json.WriteStartObject(p.Name); json.WriteNumber("value", p.Value);
                json.WriteString("unit", p.Kind switch { "length" => "mm", "angle" => "deg", "count" or "ratio" => "", _ => p.Kind }); json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteStartObject("faces");
            foreach (var (name, entities) in faces)
            { json.WriteStartArray(name); foreach (var entity in entities) json.WriteNumberValue(entity); json.WriteEndArray(); }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>
    /// Runs the ShapeKit command the caller supplies, through its documented <c>PROJECT --step FILE</c> form, on a
    /// private copy of the part. The copy is a new project each time, which <c>--manifest new</c> says. Aetheris ships no part of ShapeKit.
    /// </summary>
    public static PartdownBuilder ShapeKit(string command) => partdown =>
    {
        var work = Directory.CreateTempSubdirectory("aetheris-partdown-");
        try
        {
            var project = work.CreateSubdirectory("project");
            File.WriteAllText(Path.Combine(project.FullName, "main.part.txt"), partdown);
            var output = Path.Combine(work.FullName, "out.step");
            var start = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = work.FullName };
            foreach (var argument in new[] { project.FullName, "--step", output, "--manifest", "new" }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new PartdownException($"Could not start '{command}'.");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new PartdownException($"ShapeKit did not export the part: {(stderr.Result + "\n" + stdout).Trim()}");
            return File.ReadAllText(output);
        }
        catch (System.ComponentModel.Win32Exception error) { throw new PartdownException($"Could not start '{command}': {error.Message}"); }
        finally { work.Delete(recursive: true); }
    };
}
