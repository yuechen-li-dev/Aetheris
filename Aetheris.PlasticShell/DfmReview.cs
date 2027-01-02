using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aetheris.Collaboration;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.PlasticShell;

/// <summary>A value the tool is designed for, in words, and where it comes from.</summary>
public sealed record DfmParameter(string Name, string Value, string Basis);

/// <summary><c>DfmReview name { … }</c>: who reviews which part with whom, the tool it is reviewed for, and the issues.</summary>
public sealed record DfmReview(string Name, string Part, string Title, string Revision, DateOnly Date, string PreparedBy, string From, string To,
    string? Construction, int? Cavities, double? CavityPressureMpa, double? CycleSeconds, int? AnnualVolume, IReadOnlyList<DfmParameter> Parameters, ReviewIr Issues, string SourcePath)
{
    /// <summary>The decisions every tool needs before steel is cut. They have a slide each, and a thread of this name once somebody has said something.</summary>
    public static readonly IReadOnlyList<(string Id, string Title)> SignOffs = [("TOOL", "Tool design"), ("PARTING", "Parting line"), ("GATE", "Gate"), ("EJECTION", "Ejection")];
    public ReviewThreadIr? Thread(string id) => Issues.Threads.FirstOrDefault(t => t.Id == id);

    public static (DfmReview? Review, IReadOnlyList<string> Problems) Read(string path)
    {
        var source = File.ReadAllText(path); var problems = new List<string>();
        var syntax = FirmamentSyntaxParser.Parse(source, path);
        var reviews = syntax.Document.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "DfmReview").ToArray();
        var issues = FirmamentReviewCompiler.Compile(source, path);
        problems.AddRange(issues.Diagnostics);
        if (reviews.Length != 1 || reviews[0].Name is null) { problems.Add("dfm-review-required: declare one DfmReview Name { part: \"part.firmament\"; … } in the file."); return (null, problems); }
        foreach (var other in syntax.Document.Statements.Where(s => s is not DeclarationSyntax { Type.Name.Text: "DfmReview" or "Review" }))
            problems.Add($"dfm-statement-unknown: a DFM review file holds one DfmReview and its Reviews, not '{source.Substring(other.Span.Start, int.Min(40, other.Span.Length)).Split('\n')[0]}'.");
        var body = new FirmamentSyntaxScope(reviews[0], source, path); var name = reviews[0].Name!.Text;
        string Need(string field) { var value = body.Word(field); if (string.IsNullOrWhiteSpace(value)) problems.Add($"dfm-field-required: {name} needs {field}."); return value ?? ""; }
        var (part, title, revision, by, from, to) = (Need("Part"), Need("Title"), Need("Revision"), Need("PreparedBy"), Need("From"), Need("To"));
        if (!DateOnly.TryParseExact(body.Raw("Date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) problems.Add($"dfm-date-invalid: {name} needs a date such as 2027-01-31.");
        var parameters = new List<DfmParameter>(); string? construction = null; int? cavities = null, annual = null; double? pressure = null, cycle = null;
        foreach (var tool in body.Children("Tool"))
        {
            construction = tool.Word("Construction");
            double? Number(string field, string unit)
            {
                if (tool.Raw(field) is not { } raw) return null;
                var match = Regex.Match(raw.Trim(), $@"^(\d+(?:\.\d+)?)\s*{unit}$");
                if (match.Success && double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) is > 0 and var n) return n;
                problems.Add($"dfm-tool-value-invalid: {field} is a positive number{(unit.Length > 0 ? " of " + unit : "")}, not '{raw}'."); return null;
            }
            (cavities, annual, pressure, cycle) = ((int?)Number("Cavities", ""), (int?)Number("AnnualVolume", ""), Number("CavityPressure", "MPa"), Number("Cycle", "s"));
            foreach (var p in tool.Children("Parameter"))
                parameters.Add(new(p.Word("Title") ?? p.Name, p.Word("Value") ?? "", p.Word("Basis") ?? "Not stated"));
            foreach (var p in parameters.Where(p => p.Value.Length == 0)) problems.Add($"dfm-parameter-invalid: Parameter {p.Name} needs a value.");
        }
        problems.AddRange(body.CompleteTree().Select(d => d.Code + ": " + d.Message));
        return (problems.Count > 0 ? null : new(name, part, title, revision, date, by, from, to, construction, cavities, pressure, cycle, annual, parameters, issues.Review!, path), problems);
    }

    /// <summary>Eight characters that change when the part does.</summary>
    public static string Fingerprint(string partStep) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(partStep)))[..8];

    /// <summary>Whose turn it is. A refusal is not an end: whoever's proposal was refused owes another one.</summary>
    public string WaitingFor(ReviewThreadIr? thread) => thread is null ? To : thread.Status is not (ReviewStatus.Open or ReviewStatus.Rejected) ? "-"
        : thread.Entries.Count == 0 || Organization(thread.Entries[^1]) == From ? To : From;
    public string Organization(ReviewEntryIr entry) => entry.Author.Organization ?? (entry.Author.Name == PreparedBy ? From : "");
}
