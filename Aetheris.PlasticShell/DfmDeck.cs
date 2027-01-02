using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Aetheris.Collaboration;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Drawing;

namespace Aetheris.PlasticShell;

/// <summary>Turns a DFM review and the Mold's measurements into the slides engineers mail each other: the tool, its
/// parting line, gate and ejection to sign off, then one slide for each issue, with room to answer.</summary>
public static class DfmDeck
{
    public const double Width = 338.6667, Height = 190.5;
    public static readonly XNamespace Manifest = "urn:aetheris:dfm-review:1";
    /// <summary>What the answer box asks for. The reader looks for the same words.</summary>
    public static readonly IReadOnlyList<string> Prompts = ["Decision (approve / reject / discuss):", "Comment:", "Name, company:", "Date:"];
    private const string Us = "1F4E9E", Them = "C00000";

    public static IReadOnlyList<DeckSlide> Build(DfmReview review, MoldCompileResult mold, out string manifest, out IReadOnlyList<string> notes)
    {
        if (mold.Report is not { } report || mold.PartStep is not { } step) throw new ArgumentException("The part has no mold review to show.");
        var body = Step242Importer.ImportBody(step).Value;
        var builder = new Slides(review, report, body, DfmReview.Fingerprint(step), mold);
        var slides = builder.All(out manifest);
        notes = builder.hidden;
        return slides;
    }

    private sealed class Slides(DfmReview review, MoldReport report, BrepBody body, string fingerprint, MoldCompileResult mold)
    {
        private readonly PartPicture.Solid part = new(body);
        private readonly List<(string Id, List<DeckItem> Items)> slides = [];
        internal readonly List<string> hidden = [];
        private static readonly PartPicture.Color Plastic = PartPicture.Color.Of("B9C4D0");
        private static string N(double value, string format = "0.##") => value.ToString(format, CultureInfo.InvariantCulture);
        private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        private Vector3D Pull => report.Intent.Pull.ToVector();
        private ReviewThreadIr[] Issues => review.Issues.Threads.Where(t => DfmReview.SignOffs.All(s => s.Id != t.Id)).ToArray();

        internal IReadOnlyList<DeckSlide> All(out string manifest)
        {
            Summary(); IssueList(); Tool(); Parting(); Gate(); Ejection(); Maps();
            foreach (var issue in Issues) Issue(issue);
            for (var i = 0; i < slides.Count; i++)
            {
                slides[i].Items.Add(DeckText.Of("Dfm.Footer", 8, 183, 250, 5, $"{review.Title}   |   Rev {review.Revision}   |   Part file {fingerprint}   |   {review.From}, {Day(review.Date)}", 9, color: "555555"));
                slides[i].Items.Add(DeckText.Of("Dfm.Page", 290, 183, 40.6, 5, $"{i + 1} / {slides.Count}", 9, color: "555555", right: true));
            }
            manifest = new XElement(Manifest + "dfmReview", new XAttribute("name", review.Name), new XAttribute("part", fingerprint), new XAttribute("revision", review.Revision), new XAttribute("date", Day(review.Date)),
                slides.Select(s => new XElement(Manifest + "slide", new XAttribute("id", s.Id), s.Items.OfType<DeckText>().Select(t =>
                    new XElement(Manifest + "text", new XAttribute("name", t.Name), string.Join("\n", t.Paragraphs.Select(p => string.Concat(p.Select(r => r.Text))))))))).ToString(SaveOptions.DisableFormatting);
            return slides.Select(s => new DeckSlide(s.Items)).ToArray();
        }

        private List<DeckItem> Slide(string id, string title, string? state = null)
        {
            var items = new List<DeckItem> { DeckText.Of("Dfm.Title", 8, 6, state is null ? 322 : 236, 12, title, 20, bold: true, title: true) };
            if (state is not null) items.Add(DeckText.Of("Dfm.State", 246, 7, 84.6, 8, state, 12, bold: true, border: "000000", centered: true));
            slides.Add((id, items));
            return items;
        }

        // ---- pictures

        private static Vector3D View(string name) => name switch
        {
            "AboveBack" => new(.55, 1, .8), "Below" => new(-.55, -1, -.75), "BelowBack" => new(.55, 1, -.75), "Top" => new(0, 0, 1), "Bottom" => new(0, 0, -1),
            "Front" => new(0, -1, 0), "Back" => new(0, 1, 0), "Left" => new(-1, 0, 0), "Right" => new(1, 0, 0), _ => new(-.55, -1, .8),
        };
        /// <summary>From one side of the tool, a little from the corner.</summary>
        private Vector3D Towards(Vector3D main)
        {
            var aside = new Vector3D(-.55, -1, .3); aside -= main * aside.Dot(main);
            return main * .95 + aside * .75;
        }
        private static Vector3D Up(Vector3D toward) => double.Abs(toward.Z) / toward.Length > .99 ? new(0, 1, 0) : new(0, 0, 1);

        private PartPicture Show(List<DeckItem> to, string name, Vector3D toward, double x, double y, double width, double height, string description,
            Func<int, PartPicture.Color>? paint = null, IReadOnlySet<int>? red = null, Point3D? centre = null, double span = 0, (Point3D, Vector3D)? cut = null, IReadOnlyList<PartPicture.Item>? items = null)
        {
            var picture = new PartPicture(items ?? [new(part, paint ?? (_ => Plastic), default, red)], toward, Up(toward), (int)(width * 6), (int)(height * 6), centre, span, cut);
            to.Add(new DeckPicture(name, x, y, width, height, picture.Png, description));
            return picture;
        }

        /// <summary>A ring round a place in a picture and an arrow to it from a box beside it.</summary>
        private static void Point(List<DeckItem> to, string name, PartPicture picture, DeckItem frame, Point3D at, double fromX, double fromY, string color, double radius = 4)
        {
            var (fx, fy) = picture.Find(at); var (x, y) = (frame.X + fx * frame.Width, frame.Y + fy * frame.Height);
            var (dx, dy) = (x - fromX, y - fromY); var length = double.Max(1e-6, double.Hypot(dx, dy));
            to.Add(new DeckShape(name + ".Mark", x - radius, y - radius, 2 * radius, 2 * radius, Round: true, Border: color, Thickness: .9));
            to.Add(new DeckStroke(name + ".Arrow", fromX, fromY, x - radius * dx / length, y - radius * dy / length, color, .9, Arrow: true));
        }

        // ---- text

        private string Color(ReviewEntryIr entry) => review.Organization(entry) == review.From ? Us : Them;

        private double Box(List<DeckItem> to, string name, double x, double y, double width, IReadOnlyList<IReadOnlyList<DeckRun>> paragraphs, string border, double points = 12)
        {
            var height = DeckText.HeightOf(paragraphs, width, points);
            to.Add(new DeckText(name, x, y, width, height, paragraphs, points, Fill: "FFFFFF", Border: border));
            return y + height + 3;
        }

        private double Said(List<DeckItem> to, ReviewThreadIr thread, double x, double y, double width, double points)
        {
            foreach (var entry in thread.Entries)
            {
                var color = Color(entry); var who = review.Organization(entry);
                var lines = new List<IReadOnlyList<DeckRun>> { new DeckRun[] { new($"{entry.Author.Name}{(who.Length > 0 ? ", " + who : "")}, {Day(entry.AuthoredDate)}", true, color) } };
                var head = entry.Kind switch { ReviewEntryKind.Issue => "Issue: ", ReviewEntryKind.Proposal => "Proposal: ", ReviewEntryKind.Resolution => "Decision: ", _ => "" };
                lines.AddRange(entry.Text.Split('\n').Select((line, i) => (IReadOnlyList<DeckRun>)(i == 0 && head.Length > 0 ? [new(head, true), new(line)] : [new(line)])));
                if (entry.Proposal is { } p) lines.Add([new($"{p.Property.Trim('"')}: ", true), new($"{p.CurrentValue?.Trim('"') ?? "not stated"} -> {p.ProposedValue.Trim('"')}")]);
                y = Box(to, $"Review.{thread.Id}.{entry.Id}", x, y, width, lines, color, points);
            }
            return y;
        }

        /// <summary>The box the other side types into. It stays at the bottom of the slide, in their color.</summary>
        private void Answer(List<DeckItem> to, string id, double x, double y, double width)
        {
            IReadOnlyList<IReadOnlyList<DeckRun>> lines = [[new("YOUR ANSWER (type after the colons)", true, Them)], .. Prompts.Select(p => (IReadOnlyList<DeckRun>)[new DeckRun(p + " ", true)])];
            var height = double.Max(DeckText.HeightOf(lines, width, 12), 178 - y);
            to.Add(new DeckText($"Review.{id}.Answer", x, 178 - height, width, height, lines, 12, Fill: "FFFFFF", Border: Them));
        }
        private string State(ReviewThreadIr? thread, string open = "APPROVAL NEEDED") => thread is null || thread.Status == ReviewStatus.Open ? open : thread.Status.ToString().ToUpperInvariant();

        /// <summary>A slide for one of the tool's decisions: facts on the right, what has been said, and the answer box.</summary>
        private void SignOff(List<DeckItem> to, string id, IReadOnlyList<string> facts, double x, double width, double y = 24)
        {
            y = Box(to, $"Dfm.{id}.Facts", x, y, width, [[new($"{review.PreparedBy}, {review.From}, {Day(review.Date)}", true, Us)], .. facts.Select(f => (IReadOnlyList<DeckRun>)[new DeckRun(f)])], Us);
            if (review.Thread(id) is { } thread) y = Said(to, thread, x, y, width, 12);
            if (review.Thread(id) is null or { Status: ReviewStatus.Open }) Answer(to, id, x, double.Min(y + 3, 150), width);
        }

        // ---- slides

        private void Summary()
        {
            var to = Slide("SUMMARY", "DFM review: " + review.Title);
            Show(to, "Dfm.Picture.Above", View("Above"), 8, 22, 104, 92, "The part from above");
            Show(to, "Dfm.Picture.Below", View("Below"), 112, 22, 104, 92, "The part from below");
            var (min, max) = Extent();
            to.Add(new DeckTable("Dfm.Part", 222, 24, [34, 74.6], [["Part", review.Title], ["Revision", $"{review.Revision}  (file {fingerprint})"], ["Size", $"{N(max.X - min.X)} x {N(max.Y - min.Y)} x {N(max.Z - min.Z)} mm"],
                ["Material", report.Intent.Policy.Name.Replace('_', ' ')], ["Volume", $"{N(report.Summary.Volume, "0.#")} mm³, {N(report.Summary.ShotMass)} g"], ["Wall", $"{N(report.Measurements!.NominalWall)} mm nominal, {N(report.Measurements.MinimumWall)} mm least"],
                ["From", $"{review.PreparedBy}, {review.From}"], ["To", review.To], ["Date", Day(review.Date)]], 12, Header: false));
            var open = Issues.Where(t => review.WaitingFor(t) == review.To).ToArray();
            var need = new List<IReadOnlyList<DeckRun>> { new DeckRun[] { new($"What we need from {review.To}", true) } };
            foreach (var (id, title) in DfmReview.SignOffs)
                need.Add([new($"{title}: ", true), new(review.Thread(id) is { Status: not ReviewStatus.Open } done ? done.Status.ToString().ToLowerInvariant() : "approve or comment before tool steel is ordered")]);
            need.Add([new($"{open.Length} open issue{(open.Length == 1 ? "" : "s")}: ", true), new(open.Length == 0 ? "none" : string.Join(", ", open.Select(t => t.Id)))]);
            need.Add([new("Type in the red boxes, add text boxes or comments where you like, and send this file back.")]);
            Box(to, "Dfm.Needs", 8, 122, 322.6, need, "000000", 13);
        }

        private (Point3D Min, Point3D Max) Extent()
        {
            var points = part.Patches.SelectMany(p => p.Positions).ToArray();
            return (new(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)), new(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        }

        private void IssueList()
        {
            var rows = new List<IReadOnlyList<string>>();
            static string Short(string text) { var first = System.Text.RegularExpressions.Regex.Split(text, @"(?<=[.!?])\s")[0].TrimEnd('.'); return first.Length > 110 ? first[..107].TrimEnd() + "..." : first; }
            foreach (var (id, title) in DfmReview.SignOffs)
                rows.Add([id, title, "-", "As shown on its slide", review.Thread(id)?.Status.ToString() ?? "Open", review.WaitingFor(review.Thread(id))]);
            foreach (var t in Issues)
                rows.Add([t.Id, t.Title ?? t.Id, t.Risk?.ToString() ?? "-", Short(t.Entries.LastOrDefault(e => e.Kind == ReviewEntryKind.Proposal) is { } p ? p.Proposal is { } asked ? $"{asked.Property.Trim('"')}: {asked.ProposedValue.Trim('"')}" : p.Text : "-"), t.Status.ToString(), review.WaitingFor(t)]);
            string[] header = ["No.", "Issue", "Risk", "Our proposal", "Status", "Waiting for"];
            // As many rows as fit, then another slide.
            for (var page = 1; rows.Count > 0; page++)
            {
                var take = rows.Count;
                DeckTable table;
                while ((table = new DeckTable("Dfm.Issues", 8, 24, [25, 84, 18, 135.6, 26, 34], [header, .. rows.Take(take)], 11)).Bottom > 180 && take > 1) take--;
                Slide("ISSUES", page == 1 ? "Issue list" : $"Issue list, {page}").Add(table);
                rows.RemoveRange(0, take);
            }
        }

        private void Tool()
        {
            var to = Slide("TOOL", "Tool design", State(review.Thread("TOOL")));
            var n = review.Cavities; var rows = new List<IReadOnlyList<string>> { new[] { "Parameter", "Value", "Where it comes from" } };
            if (review.Construction is { } kind) rows.Add(["Tool type", kind, "Proposed"]);
            if (n is { } c) rows.Add(["Cavities", c.ToString(CultureInfo.InvariantCulture), "Proposed"]);
            rows.Add(["Steel cut larger by", $"{N(report.Intent.Policy.Shrinkage * 100)} %", "Guide value for the resin. Take the grade's own value, along and across the flow"]);
            if (n is { } cavities)
            {
                rows.Add(["Plastic per shot", $"{N(cavities * report.Summary.ShotMass)} g, runner not included", "Volume of the model x density"]);
                if (review.CavityPressureMpa is { } pressure)
                    rows.Add(["Clamp force", $"{N(Math.Ceiling(report.Summary.ProjectedArea * cavities * pressure / 1000), "0")} kN at least, runner not included", $"{N(report.Summary.ProjectedArea, "0")} mm² each, at {N(pressure)} MPa in the cavity (assumed)"]);
                if (review.CycleSeconds is { } cycle)
                {
                    rows.Add(["Output", $"{N(3600 / cycle * cavities, "0")} parts an hour", $"{N(cycle)} s cycle (estimate)"]);
                    if (review.AnnualVolume is { } annual) rows.Add(["Machine time", $"{N(annual / (3600 / cycle * cavities), "0")} h a year", $"{annual.ToString("N0", CultureInfo.InvariantCulture)} parts a year (assumed, please confirm)"]);
                }
            }
            rows.AddRange(review.Parameters.Select(p => (IReadOnlyList<string>)[p.Name, p.Value, p.Basis]));
            var table = new DeckTable("Dfm.Tool", 8, 24, [38, 66, 92], rows, 11);
            to.Add(table);
            if (n is { } count && report.Inserts is { } inserts) Layout(to, inserts, count, 212, 24, 118.6, 78);
            var y = 108d;
            if (review.Thread("TOOL") is { } thread) y = Said(to, thread, 212, y, 118.6, 12);
            if (review.Thread("TOOL") is null or { Status: ReviewStatus.Open }) Answer(to, "TOOL", 212, double.Min(y, 150), 118.6);
        }

        /// <summary>The cavities in the mold's parting plane, looked at along the pull, with the runner to each.</summary>
        private void Layout(List<DeckItem> to, MoldInsertEvidence inserts, int count, double x, double y, double width, double height)
        {
            var (u, v) = double.Abs(Pull.Z) > .5 ? (new Vector3D(1, 0, 0), new Vector3D(0, 1, 0)) : double.Abs(Pull.Y) > .5 ? (new Vector3D(1, 0, 0), new Vector3D(0, 0, 1)) : (new Vector3D(0, 1, 0), new Vector3D(0, 0, 1));
            var block = inserts.BlockMaximum - inserts.BlockMinimum; var (w, h) = (double.Abs(block.Dot(u)), double.Abs(block.Dot(v)));
            var (min, max) = Extent(); var (pw, ph) = (double.Abs((max - min).Dot(u)), double.Abs((max - min).Dot(v)));
            var rows = count >= 4 && count % 2 == 0 ? 2 : 1; var columns = (count + rows - 1) / rows;
            const double lane = 8;
            var (total, tall) = (columns * w, rows * h + (rows > 1 ? lane : 0)); var scale = double.Min((width - 8) / total, (height - 20) / tall);
            to.Add(new DeckShape("Dfm.Layout.Frame", x, y, width, height, Border: "808080", Thickness: .2));
            to.Add(DeckText.Of("Dfm.Layout.Caption", x + 2, y + 1.5, width - 4, 5, $"{count} {(count == 1 ? "cavity" : "cavities")}, looking along the pull", 11, bold: true));
            to.Add(DeckText.Of("Dfm.Layout.Size", x + 2, y + height - 6, width - 4, 5, $"Insert {N(w, "0.#")} x {N(h, "0.#")} mm each. Red: runner", 10));
            var (x0, y0) = (x + width / 2 - total * scale / 2, y + 8 + (height - 16) / 2 - tall * scale / 2);
            var (sx, sy) = (x + width / 2, y0 + (rows > 1 ? h + lane / 2 : h / 2) * scale);
            for (var i = 0; i < count; i++)
            {
                var (column, row) = (i % columns, i / columns);
                var (bx, by) = (x0 + column * w * scale, y0 + row * (h + lane) * scale); var (cx, cy) = (bx + w * scale / 2, by + h * scale / 2);
                to.Add(new DeckShape($"Dfm.Layout.Insert{i + 1}", bx, by, w * scale, h * scale, Fill: "FFFFFF", Border: "000000", Thickness: .25));
                to.Add(new DeckShape($"Dfm.Layout.Part{i + 1}", cx - pw * scale / 2, cy - ph * scale / 2, pw * scale, ph * scale, Fill: "D5DCE4", Border: "000000", Thickness: .25));
                if (count > 1) { to.Add(new DeckStroke($"Dfm.Layout.Runner{i + 1}", cx, sy, cx, cy, "DC0000", .8)); }
            }
            if (columns > 1) to.Add(new DeckStroke("Dfm.Layout.Runner", x0 + w * scale / 2, sy, x0 + (columns - .5) * w * scale, sy, "DC0000", .8));
            to.Add(new DeckShape("Dfm.Layout.Sprue", sx - 2, sy - 2, 4, 4, Round: true, Fill: "DC0000", Border: null));
        }

        private void Parting()
        {
            var to = Slide("PARTING", "Parting line", State(review.Thread("PARTING")));
            var red = report.PartingLine.EdgeIds.ToHashSet();
            Show(to, "Dfm.Picture.Parting", View("Above"), 8, 24, 100, 96, "The part with its parting line in red", red: red);
            to.Add(DeckText.Of("Dfm.Caption.Parting", 8, 121, 100, 10, "Red: where the two halves of the tool meet on the part", 11));
            if (mold is { CavityStep: { } cavity, CoreStep: { } core })
            {
                var (min, max) = (report.Inserts!.BlockMinimum, report.Inserts.BlockMaximum); var lift = double.Abs((max - min).Dot(Pull)) * .8;
                PartPicture.Item Half(string step, string color, double by) => new(new(Step242Importer.ImportBody(step).Value), _ => PartPicture.Color.Of(color), Pull * by);
                Show(to, "Dfm.Picture.Open", View("Above"), 110, 24, 98, 130, "The open tool, with the part between its halves",
                    items: [Half(cavity, "9DB4D3", lift), new(part, _ => PartPicture.Color.Of("E8EBEF"), default, red), Half(core, "D9BE94", -lift)]);
                to.Add(DeckText.Of("Dfm.Caption.Open", 110, 156, 98, 15, "Blue: fixed half (cavity). Tan: moving half (core), which carries the ejectors", 11));
            }
            var loops = report.PartingLine.Loops ?? []; var shut = loops.Count(l => l.Kind == MoldPartingLoopKind.ShutOff); var stepped = loops.Count(l => l.Kind == MoldPartingLoopKind.Stepped);
            SignOff(to, "PARTING", [
                $"Pull direction: {MoldAnalysis.Name(Pull)} for the fixed half.",
                report.PartingLine.OnDeclaredPlane ? "Parting line: flat, all in one plane." : stepped > 0 ? $"Parting line: steps in {stepped} place{(stepped == 1 ? "" : "s")}." : "Parting line: leaves the declared plane.",
                $"Shut-offs: {shut}, where the halves touch across a hole.",
                $"Slides and lifters: {(report.Actions?.Count ?? 0) switch { 0 => "none", var n => n.ToString(CultureInfo.InvariantCulture) }}.",
                $"Least draft: {N(report.Measurements!.MinimumDraftDegrees)}°."], 212, 118.6);
        }

        private void Gate()
        {
            var to = Slide("GATE", "Gate", State(review.Thread("GATE")));
            var gates = report.Gates ?? [];
            var side = gates.Count > 0 && gates[0].Side == MoldFaceSide.Negative ? -1 : 1;
            var picture = Show(to, "Dfm.Picture.Gate", Towards(Pull * side), 8, 24, 200, 130, "The side of the part the gate is on"); var frame = to[^1];
            foreach (var gate in gates) Point(to, $"Dfm.Gate.{gate.Name}", picture, frame, gate.At, 214, 36, "DC0000");
            foreach (var (line, i) in (report.Flow?.KnitLines ?? []).Select((k, i) => (k, i)))
            {
                var (fx, fy) = picture.Find(line.Centroid);
                to.Add(new DeckShape($"Dfm.Knit.{i + 1}", frame.X + fx * frame.Width - 1.6, frame.Y + fy * frame.Height - 1.6, 3.2, 3.2, Fill: "FFD400", Border: "000000", Thickness: .2));
            }
            to.Add(DeckText.Of("Dfm.Caption.Gate", 8, 156, 200, 15, "Red: gate. Yellow: where flow fronts are estimated to meet (knit lines), seen through the part.\nFrom path lengths in the model. No flow simulation has been run.", 11));
            string Kind(MoldGateKind k) => k switch { MoldGateKind.Pin => "pin gate, from a three-plate tool or hot tip", MoldGateKind.Edge => "edge gate on the parting line", MoldGateKind.Submarine => "submarine gate, sheared on ejection", _ => "direct from the sprue" };
            SignOff(to, "GATE", gates.Count == 0 ? ["No gate has been placed yet."] : [
                .. gates.Select(g => $"{g.Name}: {Kind(g.Kind)}{(g.Size is { } size ? $", {N(size)} mm" : "")}, at ({N(g.At.X)}, {N(g.At.Y)}, {N(g.At.Z)}) mm."),
                .. report.Flow is { } flow ? new[] { $"Longest flow: {N(flow.MaximumFlowLength, "0.#")} mm, or {N(flow.MaximumFlowRatio, "0")} walls. The resin's guide limit is {N(report.Intent.Policy.MaximumFlowRatio)}.", $"Knit lines: {flow.KnitLines.Count} estimated. Those right behind a core pin may not all be counted." } : [],
                "The gate leaves a mark. Please confirm this place may carry one."], 212, 118.6);
        }

        private void Ejection()
        {
            var to = Slide("EJECTION", "Ejection", State(review.Thread("EJECTION")));
            var pins = report.Ejectors ?? [];
            var picture = Show(to, "Dfm.Picture.Ejection", Towards(Pull * -1) + Pull * -1.6, 8, 24, 200, 130, "The side of the part the ejector pins push on"); var frame = to[^1];
            foreach (var pin in pins)
            {
                var (fx, fy) = picture.Find(pin.At); var r = pin.Diameter / 2 * picture.Millimetre * frame.Height;
                to.Add(new DeckShape($"Dfm.Ejector.{pin.Name}", frame.X + fx * frame.Width - r, frame.Y + fy * frame.Height - r, 2 * r, 2 * r, Round: true, Fill: "DC0000", Border: "FFFFFF", Thickness: .3));
            }
            to.Add(DeckText.Of("Dfm.Caption.Ejection", 8, 156, 200, 6, "Red: ejector pins, to size", 11));
            SignOff(to, "EJECTION", pins.Count == 0 ? ["No ejector pins have been placed yet."] : [
                $"Pins: {string.Join(", ", pins.GroupBy(p => p.Diameter).Select(g => $"{g.Count()} x Ø{N(g.Key)} mm"))}.", $"Pushing area: {N(report.Measurements!.EjectorArea, "0.#")} mm².",
                "Each pin leaves a round mark, flush or up to 0.1 mm into the part. Please confirm these faces may carry one."], 212, 118.6);
        }

        private void Maps()
        {
            var to = Slide("MAPS", "Draft and wall thickness");
            var policy = report.Intent.Policy; var faces = report.Faces.ToDictionary(f => f.FaceId); var nominal = report.Measurements!.NominalWall;
            const string bad = "E03131", near = "FFC933", good = "63B35C", thick = "4A86D8", none = "D4D8DD";
            string Draft(int id) => !faces.TryGetValue(id, out var f) || f.MinimumDraftDegrees > 45 ? none : !f.DraftSatisfied ? bad : f.MinimumDraftDegrees < f.RequiredDraftDegrees + .25 ? near : good;
            string Wall(int id) => !faces.TryGetValue(id, out var f) || f.MinimumWall is not { } least ? none : least < policy.MinimumWall ? bad : f.MaximumWall > 1.4 * nominal ? thick : least < .9 * nominal ? near : good;
            void Map(string name, double x, Func<int, string> paint, IReadOnlyList<(string, string)> legend, string caption)
            {
                to.Add(DeckText.Of($"Dfm.{name}.Title", x, 22, 158, 7, caption, 13, bold: true));
                Show(to, $"Dfm.Picture.{name}.Above", View("Above"), x, 30, 78, 92, caption + ", from above", id => PartPicture.Color.Of(paint(id)));
                Show(to, $"Dfm.Picture.{name}.Below", View("Below"), x + 80, 30, 78, 92, caption + ", from below", id => PartPicture.Color.Of(paint(id)));
                foreach (var ((color, text), i) in legend.Select((l, i) => (l, i)))
                {
                    to.Add(new DeckShape($"Dfm.{name}.Key{i + 1}", x, 127 + 7.5 * i, 6, 5, Fill: color, Border: "000000", Thickness: .2));
                    to.Add(DeckText.Of($"Dfm.{name}.Label{i + 1}", x + 8, 127 + 7.5 * i, 150, 6, text, 12));
                }
            }
            Map("Draft", 8, Draft, [(bad, "Too little: may drag or stick"), (near, "Just enough"), (good, "More than enough"), (none, "Faces the opening: needs none")], $"Draft ({N(policy.MinimumDraftDegrees)}° needed, {N(report.Measurements.MinimumDraftDegrees)}° least)");
            Map("Wall", 172, Wall, [(bad, $"Under {N(policy.MinimumWall)} mm: may not fill"), (near, "Thinner than the rest"), (good, "Even"), (thick, $"Over {N(1.4 * nominal)} mm somewhere: may sink"), (none, "Not a wall")], $"Wall ({N(nominal)} mm nominal)");
        }

        private void Issue(ReviewThreadIr thread)
        {
            var to = Slide(thread.Id, $"{thread.Id}  {thread.Title ?? thread.Target.SemanticReference}", string.Join("  |  ", new[] { thread.Risk is { } risk ? $"{risk} risk".ToUpperInvariant() : null, State(thread, "OPEN") }.OfType<string>()));
            const double x = 212, width = 118.6;
            if (thread.View is { } view)
            {
                var at = new Point3D(view.X, view.Y, view.Z); var toward = View(view.From);
                var axis = view.Cut switch { 'X' => new Vector3D(1, 0, 0), 'Y' => new Vector3D(0, 1, 0), 'Z' => new Vector3D(0, 0, 1), _ => Vector3D.Zero };
                if (axis.Dot(toward) < 0) axis = Vector3D.Zero - axis;
                var picture = Show(to, $"Dfm.Picture.{thread.Id}", toward, 8, 24, 196, 142, $"{thread.Title}, seen from: {view.From}{(view.Cut is { } c ? $", cut square to {c}" : "")}",
                    centre: view.Span is null ? null : at, span: view.Span ?? 0, cut: view.Cut is null ? null : (at, axis));
                if (view.Cut is null && !picture.Sees(at)) hidden.Add($"{thread.Id}: the point ({N(view.X)}, {N(view.Y)}, {N(view.Z)}) is behind the part when seen from {view.From}. Choose another view, or a cut.");
                Point(to, $"Dfm.{thread.Id}", picture, to[^1], at, x, 32, Us, 6);
                to.Add(DeckText.Of($"Dfm.Caption.{thread.Id}", 8, 168, 196, 6, $"At ({N(view.X)}, {N(view.Y)}, {N(view.Z)}) mm{(view.Cut is { } axisName ? $". Cut square to {axisName}, hatched where it goes through the part" : "")}", 10, color: "555555"));
            }
            else
            {
                // An issue about the whole part points at none of it.
                Show(to, $"Dfm.Picture.{thread.Id}.Above", View("Above"), 8, 24, 97, 100, "The part from above");
                Show(to, $"Dfm.Picture.{thread.Id}.Below", View("Below"), 107, 24, 97, 100, "The part from below");
            }
            // The whole conversation stays on the slide: smaller if it has to be.
            var open = thread.Status == ReviewStatus.Open; var mine = new List<DeckItem>(); var end = 0d;
            foreach (var points in new[] { 12d, 11, 10, 9 }) { mine.Clear(); end = Said(mine, thread, x, 24, width, points); if (end <= (open ? 146 : 178)) break; }
            to.AddRange(mine);
            if (open) Answer(to, thread.Id, x, double.Min(end + 2, 150), width);
        }
    }
}
