using System.IO.Compression;
using System.Text.RegularExpressions;
using Aetheris.Collaboration;
using Aetheris.Kernel.Firmament.Drawing;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Xunit;

namespace Aetheris.PlasticShell.Tests;

/// <summary>A review goes out as a deck, is answered in the deck, and the answers come back into the source.</summary>
public sealed class DfmReviewTests : IDisposable
{
    private const string Source = """
        DfmReview PlateDfm {
          part: "gated-plate.firmament"; title: "Gated plate"; revision: "B"; date: 2027-01-02;
          preparedBy: "Claude"; from: "Aetheris"; to: "Northwind";
          Tool { construction: "Two-plate"; cavities: 2; cavityPressure: 40MPa; cycle: 20s; annualVolume: 100000;
            Parameter steel { title: "Steel"; value: "P20"; basis: "Proposed"; } }
        }
        Review DFM-01 {
          title: "First <issue> & \"more\""; target: Plate.Edge; status: Open; risk: High; at: [0mm, 0mm, 0mm]; view: Above; cut: Y;
          Issue DFM-01-I { author: "Claude"; organization: "Aetheris"; date: 2027-01-02; text: "Too tight."; }
          Proposal DFM-01-P { author: "Claude"; organization: "Aetheris"; date: 2027-01-02; text: "Open it up."; }
        }
        Review DFM-02 {
          title: "Second"; target: Plate.Top; status: Open; risk: Low;
          Issue DFM-02-I { author: "Claude"; organization: "Aetheris"; date: 2027-01-02; text: "Who decides the color?"; }
        }
        """;
    private readonly string folder = Directory.CreateTempSubdirectory("dfm-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    private static string Fixture(params string[] path)
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (Path.Combine([at.FullName, "fixtures", "Canonical", .. path]) is var file && File.Exists(file)) return file;
        throw new FileNotFoundException(string.Join('/', path));
    }
    private (DfmReview? Review, IReadOnlyList<string> Problems) Parse(string source)
    { var path = Path.Combine(folder, "review.firmament"); File.WriteAllText(path, source); return DfmReview.Read(path); }

    private string Deck(string source, string name = "deck.pptx")
    {
        var (review, problems) = Parse(source); Assert.True(review is not null, string.Join("\n", problems));
        var slides = DfmDeck.Build(review, MoldFixtures.Compile(Fixture("Mold", "gated-plate.firmament")), out var manifest, out _);
        var path = Path.Combine(folder, name);
        DrawingPptxWriter.WriteDeck(slides, path, DfmDeck.Width, DfmDeck.Height, new DrawingMetadataIr(review.Title, review.Title, null, null, null, review.Name, "dfm", Date: "2027-01-02"), manifest);
        SlideDeckPdf.Write(slides, Path.ChangeExtension(path, ".pdf"), DfmDeck.Width, DfmDeck.Height, review.Title);
        return path;
    }

    /// <summary>Types into the answer box of a thread, as a person would: after the colons.</summary>
    private static void Type(string deck, string thread, string decision, string comment = "", string name = "", string date = "") => Edit(deck, thread, xml =>
    {
        var box = xml.LastIndexOf("<p:sp>", xml.IndexOf($"Review.{thread}.Answer", StringComparison.Ordinal), StringComparison.Ordinal); var end = xml.IndexOf("</p:sp>", box, StringComparison.Ordinal);
        var text = xml[box..end];
        foreach (var (prompt, value) in DfmDeck.Prompts.Zip([decision, comment, name, date])) text = Regex.Replace(text, Regex.Escape(prompt) + @"\s*</a:t>", _ => prompt + " " + value + "</a:t>");
        return xml[..box] + text + xml[end..];
    });
    private static void Edit(string deck, string thread, Func<string, string> edit)
    {
        using var zip = ZipFile.Open(deck, ZipArchiveMode.Update);
        foreach (var entry in zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^ppt/slides/slide\d+\.xml$")).ToArray())
        {
            string xml; using (var reader = new StreamReader(entry.Open())) xml = reader.ReadToEnd();
            if (!xml.Contains($"Review.{thread}.Answer", StringComparison.Ordinal)) continue;
            var name = entry.FullName; entry.Delete(); using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(edit(xml)); return;
        }
        Assert.Fail("No slide has an answer box for " + thread);
    }
    private static ReviewDeckAnswers Answers(string deck) => ReviewDeckReader.Read(deck, [.. DfmReview.SignOffs.Select(s => s.Id), "DFM-01", "DFM-02"], DfmDeck.Prompts);
    private static (string Source, IReadOnlyList<string> Done, IReadOnlyList<string> Left) Apply(string deck, string source, ReviewIdentity? sender = null) =>
        ReviewDeckReader.Apply(source, "review.firmament", Answers(deck).Remarks, sender, new DateOnly(2027, 1, 9));

    [Fact]
    public void TheDeckIsAValidPowerPointFileAndTheSameEveryTime()
    {
        var path = Deck(Source);
        using (var document = PresentationDocument.Open(path, false))
        {
            var errors = new OpenXmlValidator().Validate(document).ToArray();
            Assert.True(errors.Length == 0, string.Join("\n", errors.Select(e => $"{e.Part?.Uri}: {e.Path?.XPath}: {e.Description}")));
            // Seven slides about the tool, and one for each issue.
            Assert.Equal(9, document.PresentationPart!.SlideParts.Count());
        }
        var again = Deck(Source, "again.pptx");
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(again));
        Assert.Equal(File.ReadAllBytes(Path.ChangeExtension(path, ".pdf")), File.ReadAllBytes(Path.ChangeExtension(again, ".pdf")));
    }

    [Fact]
    public void ADeckNobodyHasTouchedHasNoAnswers()
    {
        var answers = Answers(Deck(Source));
        Assert.Empty(answers.Remarks); Assert.Empty(answers.Notes);
        Assert.Equal(DfmReview.Fingerprint(MoldFixtures.Compile(Fixture("Mold", "gated-plate.firmament")).PartStep!), answers.PartFingerprint);
    }

    [Fact]
    public void SignedAnswersGoIntoTheSourceOnceAndShowInTheNextDeck()
    {
        var deck = Deck(Source);
        Type(deck, "PARTING", "Approve", name: "Dana Whit, Northwind", date: "2027-01-05");
        Type(deck, "DFM-01", "reject", "Keep it &quot;tight&quot;.", "Dana Whit, Northwind", "5 Jan 2027");
        var (source, done, left) = Apply(deck, Source);
        Assert.Equal(2, done.Count); Assert.Empty(left);

        var (review, problems) = Parse(source); Assert.True(review is not null, string.Join("\n", problems));
        Assert.Equal(ReviewStatus.Accepted, review.Thread("PARTING")!.Status);
        var refused = review.Thread("DFM-01")!;
        Assert.Equal(ReviewStatus.Rejected, refused.Status);
        Assert.Equal(new ReviewIdentity("Dana Whit", "Northwind"), refused.Entries[^1].Author);
        Assert.Equal("reject. Keep it \"tight\".", refused.Entries[^1].Text);
        // Whoever was refused owes the next proposal. What is approved waits for nobody.
        Assert.Equal("Aetheris", review.WaitingFor(refused));
        Assert.Equal("-", review.WaitingFor(review.Thread("PARTING")));
        Assert.Equal("Northwind", review.WaitingFor(review.Thread("DFM-02")));

        var twice = Apply(deck, source);
        Assert.Equal(source, twice.Source); Assert.Empty(twice.Done);
        Assert.Empty(Answers(Deck(source, "next.pptx")).Remarks);
    }

    [Fact]
    public void AnApprovalNobodySignedIsNotAnApproval()
    {
        var deck = Deck(Source); Type(deck, "GATE", "approve");
        var unsigned = Apply(deck, Source);
        Assert.Equal(Source, unsigned.Source); Assert.Single(unsigned.Left);
        var named = Apply(deck, Source, new ReviewIdentity("Dana Whit", "Northwind"));
        Assert.Contains("date: 2027-01-09;", named.Source); Assert.Single(named.Done);
    }

    [Theory]
    [InlineData("approve if the radius grows")]
    [InlineData("not ok")]
    [InlineData("?")]
    public void ADecisionThatIsNotPlainStaysOpen(string decision)
    {
        var deck = Deck(Source); Type(deck, "DFM-01", decision, name: "Dana Whit, Northwind");
        var (review, _) = Parse(Apply(deck, Source).Source);
        Assert.Equal(ReviewStatus.Open, review!.Thread("DFM-01")!.Status);
        Assert.Contains(decision, review.Thread("DFM-01")!.Entries[^1].Text);
    }

    [Fact]
    public void ATextBoxPutOnASlideIsRead()
    {
        var deck = Deck(Source);
        Edit(deck, "DFM-02", xml => xml.Replace("</p:spTree>", """
            <p:sp><p:nvSpPr><p:cNvPr id="900" name="TextBox 9"/><p:cNvSpPr txBox="1"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="1000000" cy="500000"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr><p:txBody><a:bodyPr/><a:p><a:r><a:t>Black, </a:t></a:r><a:r><a:t>RAL 9005</a:t></a:r></a:p></p:txBody></p:sp></p:spTree>
            """));
        var remark = Assert.Single(Answers(deck).Remarks);
        Assert.Equal(("DFM-02", "Black, RAL 9005"), (remark.Thread, remark.Text)); Assert.Null(remark.Name);
    }

    /// <summary>PowerPoint keeps comments in two ways: older versions number their authors, newer ones give them a GUID.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APowerPointCommentCarriesItsAuthorAndDate(bool modern)
    {
        var deck = Deck(Source);
        using (var document = PresentationDocument.Open(deck, true))
        {
            var main = document.PresentationPart!; var slide = main.SlideParts.First(p => p.Slide!.OuterXml.Contains("Review.DFM-02.Answer", StringComparison.Ordinal));
            static void Fill(OpenXmlPart part, string xml) { using var writer = new StreamWriter(part.GetStream(FileMode.Create)); writer.Write(xml); }
            if (modern)
            {
                const string ns = "xmlns:p188=\"http://schemas.microsoft.com/office/powerpoint/2018/8/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"", id = "{11111111-2222-3333-4444-555555555555}";
                Fill(main.AddNewPart<PowerPointAuthorsPart>(), $"<p188:authorLst {ns}><p188:author id=\"{id}\" name=\"Dana Whit\" initials=\"DW\" userId=\"d\" providerId=\"None\"/></p188:authorLst>");
                Fill(slide.AddNewPart<PowerPointCommentPart>(), $"<p188:cmLst {ns}><p188:cm id=\"{{21111111-2222-3333-4444-555555555555}}\" authorId=\"{id}\" created=\"2027-01-06T09:30:00.000\"><p188:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>Black, please</a:t></a:r></a:p></p188:txBody></p188:cm></p188:cmLst>");
            }
            else
            {
                const string ns = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
                Fill(main.AddNewPart<CommentAuthorsPart>(), $"<p:cmAuthorLst {ns}><p:cmAuthor id=\"0\" name=\"Dana Whit\" initials=\"DW\" lastIdx=\"1\" clrIdx=\"0\"/></p:cmAuthorLst>");
                Fill(slide.AddNewPart<SlideCommentsPart>(), $"<p:cmLst {ns}><p:cm authorId=\"0\" dt=\"2027-01-06T09:30:00.000\" idx=\"1\"><p:pos x=\"10\" y=\"10\"/><p:text>Black, please</p:text></p:cm></p:cmLst>");
            }
        }
        var remark = Assert.Single(Answers(deck).Remarks);
        Assert.Equal(("DFM-02", "Black, please", "Dana Whit", new DateOnly(2027, 1, 6)), (remark.Thread, remark.Text, remark.Name, remark.Date));
    }

    [Theory]
    [InlineData("title: \"Gated plate\";", "", "dfm-field-required")]
    [InlineData("date: 2027-01-02;\n  preparedBy", "date: 1/2/2027;\n  preparedBy", "date")]
    [InlineData("cavities: 2;", "cavities: many;", "dfm-tool-value-invalid")]
    [InlineData("view: Above;", "view: Sideways;", "view")]
    [InlineData("risk: High;", "risk: Scary;", "risk")]
    [InlineData("cut: Y;", "cut: Q;", "cut")]
    [InlineData("cycle: 20s;", "cycle: 20s; speed: 3;", "speed")]
    public void AWrongFieldIsNamed(string from, string to, string expected)
    {
        Assert.Contains(from, Source);
        var (review, problems) = Parse(Source.Replace(from, to));
        Assert.Null(review); Assert.Contains(problems, p => p.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The review of the header housing points at places that can be seen from where it looks.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void TheHeaderReviewPointsAtWhatItTalksAbout()
    {
        var (review, problems) = DfmReview.Read(Fixture("PowerHeader", "housing.dfm.firmament"));
        Assert.True(review is not null, string.Join("\n", problems));
        var slides = DfmDeck.Build(review, MoldFixtures.Compile(Fixture("PowerHeader", "housing.firmament")), out _, out var notes);
        Assert.Empty(notes); Assert.Equal(7 + review.Issues.Threads.Count, slides.Count);
    }
}
