using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

public sealed partial class CncControllerTests
{
    private static string WithoutMountInspection(string text) =>
        text[..text.IndexOf("// Illustrative inspection", StringComparison.Ordinal)] +
        "Job BearingMountProduction {\n" + text[text.IndexOf("    target: Mount", StringComparison.Ordinal)..];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LimitCoverageIsIndependentOfAssignment(bool complete)
    {
        var source = Job(true);
        File.AppendAllText(source, "\nAssert Manufacturing BearingMountProduction { requireResolvedTolerances: true }");
        var part = Path.Combine(Path.GetDirectoryName(source)!, "../PMI/showcase-bearing-mount.firmament");
        if (!complete)
            File.WriteAllText(part, File.ReadAllText(part).Replace("radius: Length;", "").Replace("radius: 0.1mm", ""));
        var job = Assert.IsType<CncJob>(FirmamentCncCompiler.Compile(source).Job);
        Assert.True(job.InspectionPlan.Complete);
        Assert.Equal(2, job.Removal.ToleranceStackups.Count);
        var check = Assert.Single(job.Manufacturing.Checks);
        Assert.Equal(complete ? "Proven" : "Disproven", check.Verdict.Outcome);
        if (!complete) Assert.Contains("PocketCorner", check.Message);
    }

    [Fact]
    public void PolicyMetadataTravelsWithTheAssignedControl()
    {
        var source = Job(true);
        var part = Path.Combine(Path.GetDirectoryName(source)!, "../PMI/showcase-bearing-mount.firmament");
        var text = File.ReadAllText(part).Replace("  Static boreDiameter:", """
              Concept Squareness { perpendicularity: Length }
              Concept Struct Mill: Squareness { perpendicularity: 0.012mm }
              Static boreDiameter:
            """).Replace("policy: Prototype", "policy: Standard.Tolerances.ISO2768m; geometry: Mill")
            .Replace("target: bore tolerance: 0.01mm", "target: bore tolerance: General");
        File.WriteAllText(part, text);
        var job = Assert.IsType<CncJob>(FirmamentCncCompiler.Compile(source).Job);
        var plan = job.InspectionPlan;
        Assert.True(plan.Complete);
        Assert.Equal(37, plan.Assigned);
        Assert.Equal(9, plan.NoteReviews);
        var axis = Assert.Single(plan.Items, i => i.Name == "BoreSquare");
        Assert.Equal("Mill.perpendicularity", axis.Control!.Provenance);
        Assert.Equal(0.012, axis.ZoneTolerance);
        Assert.Equal("A", Assert.Single(axis.DatumReferences));
        Assert.NotEmpty(axis.Faces);
        Assert.Equal(1989, plan.Items.Single(i => i.Name == "BlockLength").Requirement!.Edition);
    }

    [Fact]
    public void InspectionUsesNamedAxesAndCompoundCallouts()
    {
        var result = FirmamentCncCompiler.Compile(Job(true));
        var plan = Assert.IsType<CncJob>(result.Job).InspectionPlan;
        Assert.True(plan.Complete);
        Assert.Equal(37, plan.Assigned);
        Assert.Equal(0, plan.LimitReviews);
        Assert.Equal(9, plan.NoteReviews);
        Assert.Equal(8, plan.Items.Select(i => i.Bundle).OfType<string>().Distinct().Count());
        InspectionItem Row(string name) => Assert.Single(plan.Items, i => i.Name == name);
        var size = Row("BoreSize");
        Assert.Equal(22d, size.Nominal);
        Assert.Equal(0.021, size.Plus);
        Assert.Equal(0d, size.Minus);
        Assert.Equal(new InspectionAssignment("CheckBore", "BoreGauge", "EveryPart"), size.Assignment);
        Assert.Equal(new InspectionAxis("bore", "B", 65, "C", 45, 22), Assert.Single(Row("BoreLocation").BasicAxes));
        var pattern = Row("MountLocation");
        Assert.Equal(["A","B","C"], pattern.DatumReferences);
        Assert.Equal(["MaximumMaterial"], pattern.Modifiers);
        Assert.Equal("Cylindrical", pattern.ZoneForm);
        Assert.Equal(0.25, pattern.ZoneTolerance);
        Assert.Equal(["mountA","mountB","mountD","mountC"], pattern.BasicAxes.Select(a => a.Target));
        Assert.Equal([(12d,12d),(118d,12d),(12d,78d),(118d,78d)], pattern.BasicAxes.Select(a => (a.X,a.Y)));
        Assert.Equal(3, plan.Items.Count(i => i.Record == "MountSize"));
        Assert.All(plan.Items.Where(i => i.Record == "MountSize"), i => Assert.Equal("CMM", i.SuggestedMethod));
        var depth = Row("MountSize.CounterboreDepth");
        Assert.Equal(6.5, depth.Nominal);
        Assert.Equal(4, depth.Quantity);
        Assert.Equal(pattern.Targets, depth.Targets);
        Assert.Equal("Mounting", depth.Bundle);
        Assert.Equal(Row("MountSize").Assignment, depth.Assignment);
        Assert.False(depth.NeedsLimitReview);
        Assert.Equal("Prototype", depth.Requirement?.Policy);
        Assert.Equal(6.4, depth.Requirement?.Minimum);
        Assert.Equal(6.6, depth.Requirement?.Maximum);
        Assert.Equal(8, Row("PocketCorner").Quantity);
        Assert.Contains("BORE Ra 0.8", Row("Finish").Note);
        Assert.Equal("ManualReview", Row("Finish").Assignment?.Method);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PositionEvidenceFollowsTheDatumFrame(bool incomplete)
    {
        var source = Job(true);
        var part = Path.Combine(Path.GetDirectoryName(source)!, "../PMI/showcase-bearing-mount.firmament");
        var text = File.ReadAllText(part).Replace("Datum B { target: face(-X)", "Datum B { target: face(+X)");
        if (incomplete) text = text.Replace("datumRefs: [A, B, C]", "datumRefs: [A, B]");
        File.WriteAllText(part, text);
        File.AppendAllText(source, "\nAssert Manufacturing BearingMountProduction { requireInspectionPlan: true }");
        var job = Assert.IsType<CncJob>(FirmamentCncCompiler.Compile(source).Job);
        var item = Assert.Single(job.InspectionPlan.Items, i => i.Name == "MountLocation");
        Assert.Equal(37, job.InspectionPlan.Assigned);
        Assert.Equal(!incomplete, job.InspectionPlan.Complete);
        var check = Assert.Single(job.Manufacturing.Checks);
        if (incomplete)
        {
            Assert.Empty(item.BasicAxes);
            Assert.Contains("datum", item.Unresolved);
            Assert.Equal("Unknown", check.Verdict.Outcome);
            Assert.False(job.CanAttemptPost);
        }
        else
        {
            Assert.Equal(-118d, Assert.Single(item.BasicAxes, a => a.Target == "mountA").X);
            Assert.Equal("Proven", check.Verdict.Outcome);
        }
    }

    [Theory]
    [InlineData("BoreGauge", "Optical", "BoreSize")]
    [InlineData("FirstArticle\"", "Sometimes\"", "frequency")]
    [InlineData("GeneralTolerance, Finish", "GeneralTolerance, Missing", "Missing")]
    [InlineData("records: [PocketDepth]", "records: [PocketDepth, BoreSize]", "BoreSize")]
    [InlineData("A, B, C,", "BoreSize, A, B, C,", "already belongs")]
    [InlineData("CMM", "BoreGauge", "Datum")]
    public void BadInspectionAssignmentsAreLocalBindingErrors(string from, string to, string detail)
    {
        var source = Job(true);
        File.WriteAllText(source, File.ReadAllText(source).Replace(from, to));
        var error = Assert.Single(FirmamentCncCompiler.Compile(source).Diagnostics);
        Assert.Equal("cnc-binding", error.Code);
        Assert.Contains(detail, error.Message);
        Assert.NotNull(error.SourceSpan);
    }

    [Theory, Trait("Category","Slow")]
    [InlineData("complete", "Proven", 37)]
    [InlineData("partial", "Disproven", 34)]
    [InlineData("absent", "Unknown", 0)]
    public void InspectionAssignmentsGateTheActualPost(string mode, string outcome, int count)
    {
        var source = Job(true);
        var text = File.ReadAllText(source);
        if (mode == "absent") text = WithoutMountInspection(text);
        if (mode == "partial") text = text.Replace("MountSize, MountLocation", "MountLocation");
        File.WriteAllText(source, text + "\nAssert Manufacturing BearingMountProduction { requireInspectionPlan: true }");
        Run(0, "lock", source);
        var output = Path.Combine(Path.GetDirectoryName(source)!, "review");
        var response = Run(mode == "complete" ? 0 : 1, "build", source, "--post", "linuxcnc", "--output", output);
        Assert.Equal(count, response.GetProperty("inspectionPlan").GetProperty("assigned").GetInt32());
        var verdict = Check(response.GetProperty("manufacturing"), "requireInspectionPlan");
        Assert.Equal(outcome, verdict.GetProperty("outcome").GetString());
        if (mode == "partial") Assert.Contains("MountSize", verdict.GetProperty("refutation").ToString());
        Assert.Equal(mode == "complete", File.Exists(Path.Combine(output, "program.ngc")));
        Assert.Equal(mode == "complete", File.Exists(Path.Combine(output, "replay.json")));
    }
}
