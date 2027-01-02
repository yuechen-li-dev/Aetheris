using System.Globalization;
using System.Text.Json;
using Aetheris.Collaboration;
using Aetheris.Kernel.Firmament.Drawing;
using Aetheris.PlasticShell;

namespace Aetheris.CLI;

/// <summary>DFM review decks: written from a part and its review, and read back after the other side has answered.</summary>
internal static class DfmCommand
{
    private const string Purpose = "Write a DFM review as a PowerPoint deck, and read the answers back from the copy that returns.";
    internal const string Usage = """
        Usage: aetheris dfm build <review.firmament> [--out <deck.pptx>] [--pdf <deck.pdf>] [--json]
               aetheris dfm read <deck.pptx> --review <review.firmament> [--from "Name, Company"] [--received <yyyy-mm-dd>] [--write] [--json]
        """;

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions json)
    {
        if (args.Length == 0 || args.Any(a => a is "--help" or "-h"))
        { CommandHelp.Write(stdout, Usage, Purpose, "aetheris dfm build housing.dfm.firmament --pdf housing-dfm.pdf"); return args.Length == 0 ? 1 : 0; }
        try
        {
            string? Option(string name)
            {
                var at = Array.IndexOf(args, name); if (at < 0) return null;
                return at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : throw new ArgumentException($"{name} needs a value.");
            }
            string[] known = args[0] == "build" ? ["--out", "--pdf", "--json"] : ["--review", "--from", "--received", "--write", "--json"];
            if (args[0] is not ("build" or "read") || args.Length < 2) throw new ArgumentException(Usage);
            if (args.Skip(2).FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal) && !known.Contains(a)) is { } unknown) throw new ArgumentException($"Unknown option {unknown}.");
            var file = Path.GetFullPath(args[1]); var asJson = args.Contains("--json");
            if (!File.Exists(file)) throw new ArgumentException($"{args[1]} was not found.");
            return args[0] == "build" ? Build(file, Option("--out"), Option("--pdf"), asJson, stdout, stderr, json)
                : Read(file, Option("--review") ?? throw new ArgumentException("Name the review the deck was made from: --review review.firmament."), Option("--from"), Option("--received"), args.Contains("--write"), asJson, stdout, stderr, json);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException) { stderr.WriteLine(error.Message); return 1; }
    }

    private static DfmReview? Load(string path, TextWriter stderr)
    {
        var (review, problems) = DfmReview.Read(path);
        foreach (var problem in problems) stderr.WriteLine($"{Path.GetFileName(path)}: {problem}");
        return review;
    }

    private static int Build(string path, string? output, string? pdf, bool asJson, TextWriter stdout, TextWriter stderr, JsonSerializerOptions json)
    {
        if (Load(path, stderr) is not { } review) return 1;
        var part = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, review.Part));
        if (!File.Exists(part)) { stderr.WriteLine($"dfm-part-not-found: {review.Part}"); return 1; }
        var mold = MoldFirmament.CompileFile(part);
        if (mold.Report is null || mold.PartStep is null) { foreach (var d in mold.Diagnostics) stderr.WriteLine($"{d.Code}: {d.Message}"); return 1; }
        var slides = DfmDeck.Build(review, mold, out var manifest, out var notes);
        output = Path.GetFullPath(output ?? Path.ChangeExtension(path, ".pptx"));
        var metadata = new DrawingMetadataIr("DFM review: " + review.Title, review.Title, null, null, null, review.Name, "dfm",
            Company: review.From, Author: $"{review.PreparedBy}, {review.From}", Date: review.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        DrawingPptxWriter.WriteDeck(slides, output, DfmDeck.Width, DfmDeck.Height, metadata, manifest);
        if (pdf is not null) SlideDeckPdf.Write(slides, pdf = Path.GetFullPath(pdf), DfmDeck.Width, DfmDeck.Height, metadata.Title);
        var findings = mold.Diagnostics.Select(d => $"{d.Severity.ToString().ToLowerInvariant()} {d.Code}: {d.Message}").ToArray();
        if (asJson) stdout.WriteLine(JsonSerializer.Serialize(new { command = "dfm build", success = true, output, pdf, slides = slides.Count, part = DfmReview.Fingerprint(mold.PartStep), issues = review.Issues.Threads.Count, findings, notes }, json));
        else
        {
            stdout.WriteLine($"Deck: {output} ({slides.Count} slides, part file {DfmReview.Fingerprint(mold.PartStep)})");
            if (pdf is not null) stdout.WriteLine($"PDF: {pdf}");
            foreach (var note in notes) stdout.WriteLine($"Note: {note}");
            // What the checks find and nobody has written an issue about is not in the deck. Say so here.
            foreach (var finding in findings) stdout.WriteLine($"Not an issue in the deck yet: {finding}");
        }
        return 0;
    }

    private static int Read(string deck, string reviewPath, string? from, string? receivedText, bool write, bool asJson, TextWriter stdout, TextWriter stderr, JsonSerializerOptions json)
    {
        reviewPath = Path.GetFullPath(reviewPath);
        if (Load(reviewPath, stderr) is not { } review) return 1;
        var received = DateOnly.FromDateTime(DateTime.Now);
        if (receivedText is not null && !DateOnly.TryParseExact(receivedText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out received)) throw new ArgumentException("--received is a date such as 2027-01-31.");
        var sender = from is null ? null : from.IndexOf(',') is > 0 and var comma ? new ReviewIdentity(from[..comma].Trim(), from[(comma + 1)..].Trim()) : new ReviewIdentity(from.Trim());
        var answers = ReviewDeckReader.Read(deck, [.. DfmReview.SignOffs.Select(s => s.Id), .. review.Issues.Threads.Select(t => t.Id)], DfmDeck.Prompts);
        var notes = answers.Notes.ToList();
        var part = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(reviewPath)!, review.Part));
        if (answers.PartFingerprint is { } then && File.Exists(part) && MoldFirmament.CompileFile(part).PartStep is { } now && DfmReview.Fingerprint(now) != then)
            notes.Add($"The part has changed since this deck was sent (then {then}, now {DfmReview.Fingerprint(now)}). Check that each answer still holds.");
        var source = File.ReadAllText(reviewPath);
        var (edited, done, left) = ReviewDeckReader.Apply(source, reviewPath, answers.Remarks, sender, received);
        if (write && edited != source) File.WriteAllText(reviewPath, edited);
        if (asJson) { stdout.WriteLine(JsonSerializer.Serialize(new { command = "dfm read", success = true, deck, review = reviewPath, written = write && edited != source, remarks = answers.Remarks, done, left, notes }, json)); return 0; }
        foreach (var note in notes) stdout.WriteLine("Note: " + note);
        stdout.WriteLine(done.Count == 0 ? "No new answers." : write ? $"Written to {Path.GetFileName(reviewPath)}:" : "Would be written (add --write):");
        foreach (var line in done) stdout.WriteLine("  " + line);
        if (left.Count > 0) stdout.WriteLine("Left out:");
        foreach (var line in left) stdout.WriteLine("  " + line);
        return 0;
    }
}
