using Aetheris.Kernel.Core.Brep;
using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class ImportedPrismTests
{
    static (string Text, string Pin, IReadOnlyList<StepPrism> Sections) Fixture(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName,"fixtures","Canonical",file);
        var result = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path),Path.GetDirectoryName(path));
        return Neutral(result);
    }

    static (string Text, string Pin, IReadOnlyList<StepPrism> Sections) Neutral(
        Core.Results.KernelResult<FirmamentStepExportResult> result)
    {
        Assert.True(result.IsSuccess,string.Join(" | ", result.Diagnostics.Select(d=>d.Message)));
        var text = result.Value.StepText.Replace("\r\n","\n");
        var pin = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return (text,pin,Inspect(text));
    }

    static IReadOnlyList<StepPrism> Inspect(string text) =>
        FirmamentImportedFeatures.EditableSections(Step242Importer.ImportBody(text).Value);

    static Core.Results.KernelResult<FirmamentStepExportResult> Revise(string text, string pin, string edits, bool exclude = true) =>
        FirmamentBuildAndExport.CompileSource($$"""
            Model Revised {
              units: mm
              InlineStep part { path: "original.step" textSha256: "{{pin}}" geometryOnly: {{(exclude ? "true" : "false")}} }
              Modify part {
                {{edits}}
              }
            }
            ""","",new Dictionary<string,string> { ["original.step"] = text });

    [Theory]
    [InlineData("Learn/03-machined-block.firmament",1,false)]
    [InlineData("PMI/showcase-bearing-mount.firmament",2,true)]
    public void NeutralFileSupportsSuccessiveFeatureEdits(string file, int pockets, bool circular)
    {
        var (text,pin,sections) = Fixture(file);
        var boss = Assert.Single(sections, p=>p.Boss);
        Assert.Equal(1,boss.Bores);
        Assert.Equal(pockets+1,sections.Count);
        var pocket = sections.Where(p=>!p.Boss).MinBy(p=>p.Profile.X)!;
        Assert.Equal("RoundedRect",pocket.Profile.Kind);
        var dimensions = circular ? "diameter: 46mm" : "width: 16mm length: 18mm";
        var edits = $$"""
            ResizePocket Lower { on: part.Face("#{{pocket.Entity}}") depth: 7mm cornerRadius: 3mm }
            ResizeBoss Raise { on: part.Face("#{{boss.Entity}}") height: 16mm centerY: 2mm {{dimensions}} }
            ResizePocket Tighten { on: part.Face("#{{pocket.Entity}}") width: 15mm }
            """;
        var result = Revise(text,pin,edits);
        Assert.True(result.IsSuccess,string.Join(" | ",result.Diagnostics.Select(d=>d.Message)));
        var revised = Inspect(result.Value.StepText);
        Assert.Equal(sections.Count,revised.Count);
        var raised = revised.Single(p=>p.Boss);
        Assert.Equal(16, raised.Size, 7);
        Assert.Equal(2, raised.Profile.Y, 7);
        Assert.Equal(circular ? 46 : 16,raised.Profile.Width,7);
        Assert.Equal(1,raised.Bores);
        var lower = revised.Single(p=>!p.Boss && Math.Abs(p.Profile.X-pocket.Profile.X)<1e-6);
        Assert.Equal(7,lower.Size,7);
        Assert.Equal(3,lower.Profile.Radius,7);
        Assert.Equal(15,lower.Profile.Width,7);
        if (circular) Assert.False(Revise(text,pin,edits,false).IsSuccess);
    }

    [Theory]
    [InlineData("Learn/03-machined-block.firmament",6,12)]
    [InlineData("PMI/showcase-bearing-mount.firmament",22,14)]
    public void RemoveUsesCurrentProfileAndRequiresExplicitBoreDisposition(string file, double diameter, double thickness)
    {
        var (text,pin,sections) = Fixture(file);
        var boss = Assert.Single(sections, p=>p.Boss);
        var pocket = sections.Where(p=>!p.Boss).MinBy(p=>p.Profile.X)!;
        var restore = $$"""RemovePocket Restore { on: part.Face("#{{pocket.Entity}}") }""";
        var select = $$"""part.Face("#{{boss.Entity}}")""";
        string Flatten(string options) => $$"""RemoveBoss Flatten { on: {{select}} {{options}} }""";
        var missing = Revise(text,pin,Flatten(""));
        Assert.False(missing.IsSuccess);
        Assert.Contains("bores: Keep",string.Join(" ",missing.Diagnostics.Select(d=>d.Message)));
        Assert.False(Revise(text,pin,Flatten("bores: Maybe")).IsSuccess);
        Assert.False(Revise(text,pin,Flatten("bores: Fill height: 3mm")).IsSuccess);
        Assert.False(Revise(text,pin,restore + "\n" + restore.Replace("Restore","Again")).IsSuccess);
        Assert.False(Revise(text,pin,restore.Replace("RemovePocket","RemoveBoss")).IsSuccess);
        if (diameter == 22) Assert.False(Revise(text,pin,Flatten("bores: Keep"),false).IsSuccess);

        foreach (var choice in new[] { "Keep", "Fill" })
        {
            var edits = $$"""
                {{restore}}
                ResizeBoss Move { on: {{select}} height: 11mm centerY: 2mm }
                {{Flatten("bores: " + choice)}}
                """;
            var result = Revise(text,pin,edits);
            Assert.True(result.IsSuccess,string.Join(" | ",result.Diagnostics.Select(d=>d.Message)));
            var body = Step242Importer.ImportBody(result.Value.StepText).Value;
            var remaining = FirmamentImportedFeatures.EditableSections(body);
            Assert.Equal(sections.Count - 2, remaining.Count);
            Assert.All(remaining,p=>Assert.Equal(sections.Single(s=>!s.Boss && s != pocket).Profile,p.Profile));
            var proof = BrepThroughHoleRevision.Discover(body);
            Assert.True(proof.Qualified);
            // The straight shafts below the unrelated counterbores also qualify.
            var holes = proof.Candidates.Where(h => h.Recognized && h.Depth is { } depth && Math.Abs(depth - thickness) < 1e-7).ToArray();
            Assert.Equal(diameter == 22 ? 4 : 1, proof.Candidates.Count(h => h.Recognized && h.Depth < thickness - 1e-7));
            if (choice == "Fill") Assert.Empty(holes);
            else
            {
                var kept = Assert.Single(holes);
                Assert.Equal(diameter,kept.Diameter,7);
                Assert.Equal(thickness,kept.Depth!.Value,7);
                Assert.Equal(boss.Profile.X,kept.Center!.Value.X,7);
                Assert.Equal(2,kept.Center.Value.Y,7);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SolidBlindAndTwinBoreBosses(int count)
    {
        var cuts = count switch
        {
            0 => "",
            1 => "Hole<Shaft> recess { on: +Z; center: [0mm, 0mm]; diameter: 4mm; end: Blind(2mm) }",
            _ => """
                 Hole<Shaft> left { on: +Z; center: [-5mm, 0mm]; diameter: 4mm; end: ThroughAll }
                 Hole<Shaft> right { on: +Z; center: [5mm, 0mm]; diameter: 4mm; end: ThroughAll }
                 """
        };
        var (text,pin,sections) = Neutral(FirmamentBuildAndExport.CompileSource($$"""
            Model PadTest {
              units: mm
              Profile stockOutline = Rect2 { center: [0mm, 0mm]; size: [60mm, 30mm] }
              Profile bossOutline = Rect2 { center: [0mm, 0mm]; size: [22mm, 14mm] }
              Compose body {
                Base stock { profile: stockOutline; from: 0mm; to: 10mm; role: Stock }
                Boss pad { on: Top; profile: bossOutline; height: 5mm }
                {{cuts}}
              }
            }
            """,""));
        var boss = Assert.Single(sections, s => s.Boss);
        foreach (var option in count == 0 ? new[] { "" } : new[] { "bores: Keep", "bores: Fill" })
        {
            var edit = $$"""RemoveBoss Flatten { on: part.Face("#{{boss.Entity}}") {{option}} }""";
            var result = Revise(text,pin,edit);
            if (count == 1)
            {
                Assert.False(result.IsSuccess);
                Assert.Contains("blind hole", string.Join(" ", result.Diagnostics.Select(d => d.Message)));
                continue;
            }
            Assert.True(result.IsSuccess,string.Join(" | ", result.Diagnostics.Select(d=>d.Message)));
            var reopened = Step242Importer.ImportBody(result.Value.StepText).Value;
            Assert.Empty(FirmamentImportedFeatures.EditableSections(reopened));
            var holes = BrepThroughHoleRevision.Discover(reopened).Candidates.Where(c => c.Recognized);
            Assert.Equal(option == "bores: Keep" ? new[] { -5d, 5d } : Array.Empty<double>(),
                holes.Select(c => c.Center!.Value.X).Order().ToArray());
        }
    }

    [Theory]
    [InlineData("Learn/03-machined-block.firmament")]
    [InlineData("PMI/showcase-bearing-mount.firmament")]
    public void FinishTemplatesWorkOnNeutralFilesAndOnTheirReplacements(string file)
    {
        var (text,pin,profiles) = Fixture(file);
        var inspection = FirmamentImportedFeatures.Inspect(text).Value;
        var rim = Assert.Single(inspection.Finishes);
        Assert.Equal("Chamfer", rim.Kind);
        Assert.Equal(1, rim.Size, 7);
        Assert.True(rim.Rim);
        Assert.Equal(4, rim.Faces.Length);
        var templates = Assert.Single(inspection.FinishTemplates);
        var round = templates.Replace.Replace("1mm", "2mm");
        var (filleted,hash,after) = Neutral(Revise(text,pin,round));
        Assert.Equal(profiles.Count,after.Count);
        var reloaded = FirmamentImportedFeatures.Inspect(filleted).Value;
        var fillet = Assert.Single(reloaded.Finishes);
        Assert.Equal("Fillet", fillet.Kind);
        Assert.Equal(2, fillet.Size, 7);
        Assert.True(fillet.Rim);
        var next = Assert.Single(reloaded.FinishTemplates);
        var square = Neutral(Revise(filleted,hash,next.Remove));
        Assert.Empty(FirmamentImportedFeatures.Inspect(square.Text).Value.Finishes);
        var replaced = Neutral(Revise(filleted,hash,next.Replace));
        Assert.Equal("Chamfer", Assert.Single(FirmamentImportedFeatures.Inspect(replaced.Text).Value.Finishes).Kind);
        var batch = Neutral(Revise(text,pin,round + "\n" + templates.Remove));
        Assert.Empty(FirmamentImportedFeatures.Inspect(batch.Text).Value.Finishes);
        Assert.False(Revise(text,pin,round.Replace("2mm","20mm")).IsSuccess);
        Assert.False(Revise(text,pin,round.Replace("radius","distance")).IsSuccess);
        Assert.False(Revise(text,pin,templates.Remove.Replace("#" + rim.Entity,"#" + profiles[0].Entity)).IsSuccess);
        Assert.False(Revise(text,pin,templates.Remove + "\n" + round).IsSuccess);
        if (profiles.Count == 3) Assert.False(Revise(text,pin,round,false).IsSuccess);
    }

    [Theory]
    [InlineData("Chamfer","distance")]
    [InlineData("Fillet","radius")]
    public void IsolatedFinishOnDrilledStockLeavesTheOtherRimAlone(string kind, string field)
    {
        var (text,pin,_) = Fixture("Learn/03-machined-block.firmament");
        var imported = Step242Importer.ImportBody(text).Value;
        var edge = imported.Topology.Edges.First(e =>
            imported.TryGetVertexPoint(e.StartVertexId,out var a) && imported.TryGetVertexPoint(e.EndVertexId,out var b) &&
            Math.Abs(a.Z) < 1e-7 && Math.Abs(b.Z) < 1e-7 && Math.Abs(a.X + 35) < 1e-7 && Math.Abs(b.X + 35) < 1e-7);
        var entity = imported.Bindings.GetEdgeBinding(edge.Id).SourceStepEntityId;
        var added = Neutral(Revise(text,pin,$$"""
            EdgeFinish<{{kind}}> Trim { on: part.Edge("#{{entity}}") target: SingleEdge {{field}}: 1mm }
            """));
        var inspection = FirmamentImportedFeatures.Inspect(added.Text).Value;
        Assert.Equal(2,inspection.Finishes.Count);
        var single = Assert.Single(inspection.Finishes, f=>!f.Rim);
        Assert.Equal(kind,single.Kind);
        var choices = inspection.FinishTemplates.Single(f=>f.Entity==single.Entity);
        var removed = Neutral(Revise(added.Text,added.Pin,choices.Remove));
        Assert.True(Assert.Single(FirmamentImportedFeatures.Inspect(removed.Text).Value.Finishes).Rim);
        var replaced = Neutral(Revise(added.Text,added.Pin,choices.Replace));
        Assert.NotEqual(kind,Assert.Single(FirmamentImportedFeatures.Inspect(replaced.Text).Value.Finishes,f=>!f.Rim).Kind);
    }

    [Fact]
    public void GuardFeatureAndStockClearance()
    {
        var (text,pin,sections) = Fixture("PMI/showcase-bearing-mount.firmament");
        foreach (var (boss,fields,reason) in new[] {
            (true,"diameter: 23mm clearance: 1mm","through bore"),
            (true,"diameter: 55mm","nearby"),
            (false,"depth: 13.5mm clearance: 1mm","Reduce depth"),
            (false,"centerX: -20mm","nearby"),
            (false,"centerY: 35mm","outside rim"),
            (false,"cornerRadius: 8mm","corner radius"),
            (false,"diameter: 10mm","diameter") })
        {
            var target = sections.Where(s=>s.Boss==boss).MinBy(s=>s.Profile.X)!;
            var edit = $$"""{{(boss ? "ResizeBoss" : "ResizePocket")}} TestEdit { on: part.Face("#{{target.Entity}}") {{fields}} }""";
            var result = Revise(text,pin,edit);
            Assert.False(result.IsSuccess,fields);
            Assert.Contains(reason,string.Join(" ",result.Diagnostics.Select(d=>d.Message)));
        }
    }

    [Theory]
    [InlineData("Learn/03-machined-block.firmament", 6, 18)]
    [InlineData("PMI/showcase-bearing-mount.firmament", 22, 28)]
    public void EntryTemplatesRoundTripAndKeepTheOppositeEndSharp(string file, int diameter, int z)
    {
        var (text,pin,_) = Fixture(file);
        var inspection = FirmamentImportedFeatures.Inspect(text).Value;
        var entry = Assert.Single(inspection.CircularRims, r => r.Hole && r.Diameter == diameter && r.Z == z);
        var add = inspection.CircularRimTemplates.Single(t => t.Entity == entry.Entity);
        Assert.Null(add.Remove);
        Assert.False(Revise(text,pin,add.Fillet.Replace("0.5mm","15mm")).IsSuccess);
        Assert.False(Revise(text,pin,add.Fillet + "\n" + add.Chamfer.Replace("Break ","Again ")).IsSuccess);
        var round = Neutral(Revise(text,pin,add.Fillet));
        var result = FirmamentImportedFeatures.Inspect(round.Text).Value;
        var lip = Assert.Single(result.CircularRims, r => r.Kind == "Fillet");
        Assert.Equal(diameter,lip.Diameter,7);
        Assert.Equal(z,lip.Z,7);
        Assert.Equal(.5,lip.Size,7);
        Assert.Contains(result.CircularRims, r => r.X == entry.X && r.Y == entry.Y && r.Z == 0 && r.Kind == null);
        var change = result.CircularRimTemplates.Single(t => t.Entity == lip.Entity);
        var bevel = Neutral(Revise(round.Text,round.Pin,change.Chamfer));
        var check = FirmamentImportedFeatures.Inspect(bevel.Text).Value;
        Assert.Contains(check.CircularRims, r => r.Z == z && r.Kind == "Chamfer" && r.Diameter == diameter);
        var removed = Neutral(Revise(round.Text,round.Pin,change.Remove!));
        Assert.Contains(FirmamentImportedFeatures.Inspect(removed.Text).Value.CircularRims,
            r => r.Z == z && r.Kind == null && r.Diameter == diameter);
        var bottom = inspection.CircularRims.Single(r => r.X == entry.X && r.Y == entry.Y && r.Z == 0);
        Neutral(Revise(text,pin,inspection.CircularRimTemplates.Single(t => t.Entity == bottom.Entity).Chamfer));
    }

    [Fact]
    public void SuppressingAConicalSeatRestoresOnlyTheLip()
    {
        var (text,pin,_) = Fixture("Learn/03-machined-block.firmament");
        var original = FirmamentImportedFeatures.Inspect(text).Value;
        var cone = Assert.Single(original.CircularRims, r => r.Kind == "Chamfer");
        Assert.True(cone.Hole);
        var remove = original.CircularRimTemplates.Single(t => t.Entity == cone.Entity).Remove!;
        var result = Neutral(Revise(text,pin,remove));
        var rims = FirmamentImportedFeatures.Inspect(result.Text).Value.CircularRims;
        Assert.Equal(original.CircularRims.Count,rims.Count);
        Assert.Equal(new[] { 0d, 12d }, rims.Where(r => r.X == 26 && r.Y == -13 && r.Diameter == 6 && r.Kind == null)
            .Select(r => r.Z).Order().ToArray());
        var seat = Assert.Single(original.CircularRims, r => r.Z == 9 && r.X == 26);
        var round = original.CircularRimTemplates.Single(t => t.Entity == seat.Entity).Fillet;
        Neutral(Revise(text,pin,round));
        Assert.False(Revise(text,pin,round.Replace("0.5mm","2.45mm")).IsSuccess);
    }

    [Fact]
    public void SplitHubAndItsBoreAreIndependentAndMayNotMeet()
    {
        var (text,pin,_) = Fixture("PMI/showcase-bearing-mount.firmament");
        var report = FirmamentImportedFeatures.Inspect(text).Value;
        var hub = Assert.Single(report.CircularRims,r => !r.Hole);
        Assert.Equal(4,hub.Edges.Length);
        var bore = report.CircularRims.Single(r => r.Hole && r.Z == hub.Z);
        var outer = report.CircularRimTemplates.Single(t => t.Entity == hub.Entity).Fillet;
        var inner = report.CircularRimTemplates.Single(t => t.Entity == bore.Entity).Chamfer;
        var both = Neutral(Revise(text,pin,outer + "\n" + inner));
        var check = FirmamentImportedFeatures.Inspect(both.Text).Value;
        var finished = Assert.Single(check.CircularRims,r => !r.Hole);
        Assert.Equal(4,finished.Faces.Length);
        var remove = check.CircularRimTemplates.Single(t => t.Entity == finished.Entity).Remove!;
        var one = Neutral(Revise(both.Text,both.Pin,remove));
        var remaining = FirmamentImportedFeatures.Inspect(one.Text).Value.CircularRims;
        Assert.Contains(remaining,r => !r.Hole && r.Kind == null);
        Assert.Contains(remaining,r => r.Hole && r.Kind == "Chamfer" && r.Z == hub.Z);
        Assert.False(Revise(text,pin,outer.Replace("0.5mm","5mm") + "\n" + inner.Replace("0.5mm","6mm")).IsSuccess);
        var changed = Neutral(Revise(text,pin,outer + "\n" + $$"""
            ReplaceFinish<Chamfer> Resize { on: part.Edge("#{{hub.Entity}}") distance: 1mm }
            """));
        Assert.Contains(FirmamentImportedFeatures.Inspect(changed.Text).Value.CircularRims,
            r => !r.Hole && r.Kind == "Chamfer" && r.Size == 1);
    }

    [Fact]
    public void MountGridUsesAllFourCompleteCounterboresAndPreservesTheHub()
    {
        var (text,pin,_) = Fixture("PMI/showcase-bearing-mount.firmament");
        var report = FirmamentImportedFeatures.Inspect(text).Value;
        var grid = Assert.Single(report.HolePatterns);
        Assert.Equal(("Grid",4,106d,66d,6.6,11d,6.5),
            (grid.Layout,grid.Count,grid.PitchU,grid.PitchV,grid.Diameter,grid.Profile.MouthDiameter!.Value,grid.Profile.CounterboreDepth!.Value));
        Assert.Equal(12,grid.Faces.Length);
        Neutral(Revise(text,pin,Assert.Single(report.HolePatternTemplates).Edit));
        string Change(string fields) => $$"""EditHolePattern Mounts { on: part.Face("#{{grid.Entity}}") {{fields}} }""";
        foreach (var invalid in new[] { "pitchU: 120mm", "pitchV: 11mm", "diameter: 12mm", "counterboreDepth: 14mm",
            "columns: 2.5", "rows: 200", "count: 6", "blindDepth: 1mm", "pitchU: 0mm", "centerU: 5.9mm" })
            Assert.False(Revise(text,pin,Change(invalid)).IsSuccess,invalid);
        var resize = Change("pitchU: 104mm pitchV: 64mm diameter: 7mm mouthDiameter: 12mm counterboreDepth: 6mm");
        Assert.False(Revise(text,pin,resize,false).IsSuccess);
        var moved = Neutral(Revise(text,pin,resize + "\n" + Change("centerV: 1mm").Replace("Mounts","Shift")));
        var next = Assert.Single(FirmamentImportedFeatures.Inspect(moved.Text).Value.HolePatterns);
        Assert.Equal((104d,64d,1d,7d,12d,6d),(next.PitchU,next.PitchV,next.CenterV,next.Diameter,
            next.Profile.MouthDiameter!.Value,next.Profile.CounterboreDepth!.Value));
        Assert.Equal(3,moved.Sections.Count);
        Assert.Single(moved.Sections,s => s.Boss && s.Bores == 1);
    }

    [Fact]
    public void PocketPairKeepsItsCenterAndItsNeighbors()
    {
        var (text,pin,_) = Fixture("PMI/showcase-bearing-mount.firmament");
        var report = FirmamentImportedFeatures.Inspect(text).Value;
        var pair = Assert.Single(report.SectionPatterns);
        Assert.Equal(70, pair.PitchX, 6);
        string Change(int pitch) => $$"""ResizePocket Both { on: part.Face("#{{pair.Entity}}") scope: Pattern pitchX: {{pitch}}mm depth: 7mm }""";
        Assert.False(Revise(text,pin,Change(40)).IsSuccess);
        var result = Neutral(Revise(text,pin,Change(72)));
        var revised = FirmamentImportedFeatures.Inspect(result.Text).Value;
        Assert.Equal(72, Assert.Single(revised.SectionPatterns).PitchX, 6);
        Assert.Equal(4, Assert.Single(revised.HolePatterns).Count);
        Assert.All(result.Sections.Where(s => !s.Boss), s =>
        {
            Assert.Equal(36, double.Abs(s.Profile.X), 6);
            Assert.Equal(7, s.Size, 6);
        });
    }

    [Theory]
    [InlineData("Row")]
    [InlineData("Circle")]
    [InlineData("Irregular")]
    public void NeutralHoleLayoutsAreProvedAndRebuilt(string layout)
    {
        var stock = Step242Importer.ImportBody(Step242Exporter.ExportBody(BrepPrimitives.CreateBox(80,80,12).Value).Value).Value;
        var cap = stock.Topology.Faces.Single(f => stock.GetFaceSurface(f.Id).Plane is { } p && p.Origin.Z == 6 && double.Abs(p.Normal.Z) == 1);
        int n = layout == "Circle" ? 6 : 4;
        for (int i = 0; i < n; i++)
        {
            var a = i * double.Tau / n;
            double x = layout == "Circle" ? 22 * double.Cos(a) : -24 + i * 16;
            double y = layout == "Circle" ? 22 * double.Sin(a) : layout == "Irregular" && i == 3 ? .01 : 0;
            var cut = BrepThroughHoleRevision.DrillThrough(stock,cap.Id,new(x,y,6),4,.001,.1);
            Assert.True(cut.IsSuccess);
            stock = cut.Value.Body;
        }
        var text = Step242Exporter.ExportBody(stock).Value.Replace("\r\n","\n");
        var report = FirmamentImportedFeatures.Inspect(text).Value;
        if (layout == "Irregular") { Assert.Empty(report.HolePatterns); return; }
        var pattern = Assert.Single(report.HolePatterns);
        Assert.Equal(layout,pattern.Layout);
        var fields = layout == "Circle" ? "count: 8 circleDiameter: 48mm phase: 10deg" : "columns: 5 pitchU: 12mm";
        var edited = Neutral(Revise(text,report.SourceHash,$$"""EditHolePattern Fasteners { on: part.Face("#{{pattern.Entity}}") {{fields}} }"""));
        var revised = Assert.Single(FirmamentImportedFeatures.Inspect(edited.Text).Value.HolePatterns);
        Assert.Equal(layout == "Circle" ? 8 : 5,revised.Count);
        Assert.Equal(layout == "Circle" ? 10 : 0,revised.Phase,6);
    }
}
