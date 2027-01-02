using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Collaboration;

/// <summary>Something the other side put in the deck: on which thread, by whom, and whether it decides anything.</summary>
public sealed record ReviewDeckRemark(string Thread, string Text, string? Decision, string? Name, string? Organization, DateOnly? Date, string Where);

/// <summary>What an edited deck says that the sent one did not.</summary>
public sealed record ReviewDeckAnswers(string? PartFingerprint, IReadOnlyList<ReviewDeckRemark> Remarks, IReadOnlyList<string> Notes);

/// <summary>Reads a review deck that was edited and sent back: the answer boxes, text boxes that were added or changed,
/// and PowerPoint's own comments. It reads; <see cref="Apply"/> writes the remarks into the review's source.</summary>
public static class ReviewDeckReader
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main", A = "http://schemas.openxmlformats.org/drawingml/2006/main",
        R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Package = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static ReviewDeckAnswers Read(string path, IReadOnlyCollection<string> threads, IReadOnlyList<string> prompts)
    {
        using var archive = ZipFile.OpenRead(path);
        XDocument? Part(string name) { if (archive.GetEntry(name) is not { } entry) return null; using var stream = entry.Open(); return XDocument.Load(stream); }
        IReadOnlyDictionary<string, (string Type, string Target)> Relations(string part)
        {
            var folder = part[..part.LastIndexOf('/')];
            return Part($"{folder}/_rels/{part[(folder.Length + 1)..]}.rels")?.Root!.Elements(Package + "Relationship").Where(r => (string?)r.Attribute("TargetMode") != "External")
                .ToDictionary(r => (string)r.Attribute("Id")!, r => ((string)r.Attribute("Type")!, Join(folder, (string)r.Attribute("Target")!))) ?? [];
        }
        var notes = new List<string>(); var remarks = new List<ReviewDeckRemark>();
        var presentation = Part("ppt/presentation.xml") ?? throw new InvalidDataException("This is not a PowerPoint file.");
        var links = Relations("ppt/presentation.xml");
        // What was sent travels in the file. A program that drops it leaves only the answer boxes and the comments to go by.
        var manifest = links.Values.Where(l => l.Type.EndsWith("/customXml", StringComparison.Ordinal)).Select(l => Part(l.Target)?.Root).FirstOrDefault(r => r?.Name.LocalName == "dfmReview");
        var ns = manifest?.Name.Namespace ?? XNamespace.None;
        if (manifest is null) notes.Add("The file no longer says what was sent, so added or changed text boxes cannot be told from ours. Answer boxes and comments were read.");
        var sent = manifest?.Elements(ns + "slide").GroupBy(s => (string)s.Attribute("id")!).ToDictionary(g => g.Key, g => g.SelectMany(s => s.Elements(ns + "text"))
            .GroupBy(t => (string)t.Attribute("name")!).ToDictionary(t => t.Key, t => t.Select(x => Plain(x.Value)).ToHashSet(StringComparer.Ordinal))) ?? [];
        var authors = Authors(links.Values.Select(l => (l.Type, Part: Part(l.Target))));
        var number = 0;
        foreach (var id in presentation.Root!.Element(P + "sldIdLst")?.Elements(P + "sldId").Select(s => (string)s.Attribute(R + "id")!) ?? [])
        {
            number++;
            if (!links.TryGetValue(id, out var link) || Part(link.Target) is not { } slide) continue;
            var boxes = slide.Descendants(P + "sp").Select(sp => (Name: (string?)sp.Element(P + "nvSpPr")?.Element(P + "cNvPr")?.Attribute("name") ?? "", Text: Words(sp.Element(P + "txBody")))).Where(b => b.Text.Length > 0).ToArray();
            // The slide says whose it is by the names of its boxes, and if those were lost, by its title.
            var thread = boxes.Select(b => Regex.Match(b.Name, @"Review\.(.+?)\.Answer")).FirstOrDefault(m => m.Success)?.Groups[1].Value
                ?? threads.Where(t => boxes.Any(b => b.Text.StartsWith(t + " ", StringComparison.Ordinal))).MaxBy(t => t.Length)
                ?? sent.Keys.FirstOrDefault(k => boxes.Any(b => b.Name == "Dfm.Title" && sent[k].TryGetValue("Dfm.Title", out var titles) && titles.Contains(Plain(b.Text))));
            var where = $"slide {number}";
            foreach (var (name, text) in boxes)
            {
                var answer = text.Contains(prompts[0], StringComparison.OrdinalIgnoreCase);
                if (answer && thread is not null) { if (Answer(text, prompts, thread, where) is { } given) remarks.Add(given); continue; }
                if (manifest is null) continue;
                var ours = thread is not null && sent.TryGetValue(thread, out var mine) ? mine : [];
                if (ours.Values.Any(texts => texts.Contains(Plain(text))) || sent.Values.Any(s => s.TryGetValue(name, out var texts) && texts.Contains(Plain(text)))) continue;
                if (name is "Dfm.Footer" or "Dfm.Page") continue;
                var changed = ours.ContainsKey(name);
                remarks.Add(new(thread ?? "", changed ? "Changed our text to: " + text : text, null, null, null, null, where + (changed ? ", a box of ours that was changed" : ", an added text box")));
            }
            foreach (var comments in Relations(link.Target).Values.Where(r => r.Type.EndsWith("/comments", StringComparison.Ordinal)).Select(r => Part(r.Target)).OfType<XDocument>())
                foreach (var comment in comments.Root!.DescendantsAndSelf().Where(e => e.Name.LocalName is "cm" or "reply"))
                {
                    var text = comment.Elements().FirstOrDefault(e => e.Name.LocalName == "text")?.Value ?? Words(comment.Elements().FirstOrDefault(e => e.Name.LocalName == "txBody"));
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    var stamp = (string?)comment.Attribute("created") ?? (string?)comment.Attribute("dt");
                    remarks.Add(new(thread ?? "", text.Trim(), null, authors.GetValueOrDefault((string?)comment.Attribute("authorId") ?? ""), null, stamp is { Length: >= 10 } && DateOnly.TryParseExact(stamp[..10], "yyyy-MM-dd", out var day) ? day : null, where + ", a comment"));
                }
        }
        return new((string?)manifest?.Attribute("part"), remarks, notes);
    }

    private static string Join(string folder, string target)
    {
        if (target.StartsWith('/')) return target[1..];
        var parts = folder.Split('/').ToList();
        foreach (var step in target.Split('/')) if (step == "..") parts.RemoveAt(parts.Count - 1); else if (step != ".") parts.Add(step);
        return string.Join('/', parts);
    }
    private static Dictionary<string, string> Authors(IEnumerable<(string Type, XDocument? Part)> parts) => parts.Where(p => p.Type.EndsWith("uthors", StringComparison.Ordinal) && p.Part is not null)
        .SelectMany(p => p.Part!.Root!.Elements()).Where(a => a.Attribute("id") is not null && a.Attribute("name") is not null).GroupBy(a => (string)a.Attribute("id")!).ToDictionary(g => g.Key, g => (string)g.First().Attribute("name")!);
    private static string Words(XElement? body) => body is null ? "" : string.Join('\n', body.Elements(A + "p").Select(p => string.Concat(p.Elements().Select(e => e.Name == A + "br" ? "\n" : (string?)e.Element(A + "t") ?? "")))).Trim();
    private static string Plain(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static ReviewDeckRemark? Answer(string text, IReadOnlyList<string> prompts, string thread, string where)
    {
        var fields = new string[prompts.Count];
        for (var i = 0; i < prompts.Count; i++)
        {
            var start = text.IndexOf(prompts[i], StringComparison.OrdinalIgnoreCase);
            if (start < 0) { fields[i] = ""; continue; }
            start += prompts[i].Length;
            var end = prompts.Select(p => text.IndexOf(p, start, StringComparison.OrdinalIgnoreCase)).Where(e => e >= 0).DefaultIfEmpty(text.Length).Min();
            fields[i] = text[start..end].Trim();
        }
        if (fields.Take(2).All(f => f.Length == 0)) return null;
        var (name, company) = fields[2].IndexOf(',') is > 0 and var comma ? (fields[2][..comma].Trim(), fields[2][(comma + 1)..].Trim()) : (fields[2], "");
        return new(thread, fields[1], fields[0].Length == 0 ? null : fields[0], name.Length == 0 ? null : name, company.Length == 0 ? null : company, Day(fields[3]), where + ", the answer box");
    }

    private static DateOnly? Day(string text)
    {
        // Year first, or with the month in letters. 02/03/2027 is two different days, depending on who wrote it.
        string[] forms = ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d-MMM-yyyy"];
        return DateOnly.TryParseExact(text, forms, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }

    /// <summary>What a decision in words means, or null if it does not say one of the three.</summary>
    private static ReviewStatus? Meaning(string decision)
    {
        var word = decision.Trim().TrimEnd('.', '!').ToLowerInvariant();
        return word switch
        {
            "approve" or "approved" or "accept" or "accepted" or "ok" or "okay" or "yes" or "agree" or "agreed" => ReviewStatus.Accepted,
            "reject" or "rejected" or "no" or "not approved" or "not accepted" or "disagree" => ReviewStatus.Rejected,
            "discuss" or "open" or "to discuss" or "need discussion" or "discussion" => ReviewStatus.Open,
            _ => null,
        };
    }

    /// <summary>Writes the remarks into the review's source, each as an entry of its thread, and returns what was done and
    /// what was left out. Nothing is decided without a name: an unsigned approval stays a question.</summary>
    /// <param name="sender">Who sent the deck, for what carries no name of its own.</param>
    /// <param name="received">The day the deck came back, for what carries no date of its own.</param>
    public static (string Source, IReadOnlyList<string> Done, IReadOnlyList<string> Left) Apply(string source, string sourcePath, IReadOnlyList<ReviewDeckRemark> remarks, ReviewIdentity? sender, DateOnly received)
    {
        var (done, left) = (new List<string>(), new List<string>());
        foreach (var remark in remarks)
        {
            var label = $"{(remark.Thread.Length == 0 ? "no thread" : remark.Thread)}, {remark.Where}";
            var said = remark.Decision is null ? remark.Text : remark.Text.Length == 0 ? remark.Decision : $"{remark.Decision}. {remark.Text}";
            if (remark.Thread.Length == 0 || !Regex.IsMatch(remark.Thread, @"^[A-Za-z][\w-]*$")) { left.Add($"{label}: \"{said}\". It is not on an issue's slide. Add it to one by hand."); continue; }
            var name = remark.Name ?? sender?.Name; var organization = remark.Name is null ? sender?.Organization : remark.Organization ?? (remark.Name == sender?.Name ? sender.Organization : sender?.Organization);
            if (name is null) { left.Add($"{label}: \"{said}\". Nobody signed it. Ask who it is from, or name the sender."); continue; }
            var meaning = remark.Decision is null ? null : Meaning(remark.Decision);
            var compiled = FirmamentReviewCompiler.Compile(source, sourcePath).Review!;
            var thread = compiled.Threads.FirstOrDefault(t => t.Id == remark.Thread); var date = remark.Date ?? received;
            if (thread?.Entries.Any(e => e.Author.Name == name && e.Text == said) == true) { left.Add($"{label}: already in the review."); continue; }
            if (thread is null)
            {
                source = source.TrimEnd() + $"\n\nReview {remark.Thread} {{\n  target: {Regex.Replace(remark.Thread, @"\W", "_")};\n  status: Open;\n}}\n";
                compiled = FirmamentReviewCompiler.Compile(source, sourcePath).Review!; thread = compiled.Threads.First(t => t.Id == remark.Thread);
            }
            var node = Find(source, remark.Thread);
            var kind = meaning is ReviewStatus.Accepted or ReviewStatus.Rejected ? "Resolution" : "Comment";
            var used = compiled.Threads.SelectMany(t => t.Entries).Select(e => e.Id).ToHashSet(StringComparer.Ordinal); var n = 1; while (used.Contains($"{remark.Thread}-A{n}")) n++;
            string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n") + "\"";
            var entry = new StringBuilder($"  {kind} {remark.Thread}-A{n} {{\n    author: {Quote(name)};\n");
            if (organization is not null) entry.Append($"    organization: {Quote(organization)};\n");
            entry.Append($"    date: {date:yyyy-MM-dd};\n    text: {Quote(said)};\n  }}\n");
            var close = node.Body!.Span.Start + node.Body.Span.Length - 1; var line = source.LastIndexOf('\n', close - 1) + 1;
            source = source.Insert(source[line..close].Trim().Length == 0 ? line : close, entry.ToString());
            if (meaning is ReviewStatus.Accepted or ReviewStatus.Rejected)
            {
                var status = Find(source, remark.Thread).Body!.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Status"));
                if (status is null) { var open = Find(source, remark.Thread).Body!.Span.Start + 1; source = source.Insert(open, $"\n  status: {meaning};"); }
                else source = source.Remove(status.Value.Span.Start, status.Value.Span.Length).Insert(status.Value.Span.Start, meaning.ToString()!);
            }
            done.Add($"{label}: {name}{(organization is null ? "" : ", " + organization)}: \"{said}\"{(meaning is { } m ? $" -> {m}" : "")}{(remark.Decision is not null && meaning is null ? " (not approve, reject or discuss, so it stays open)" : "")}");
        }
        return (source, done, left);

        static DeclarationSyntax Find(string text, string id) => FirmamentSyntaxParser.Parse(text).Document.Statements.OfType<DeclarationSyntax>().First(d => d.Type.Name.Text == "Review" && d.Name?.Text == id);
    }
}
