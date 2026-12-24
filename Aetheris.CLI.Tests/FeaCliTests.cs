namespace Aetheris.CLI.Tests;

using System.Text.Json;

public sealed class FeaCliTests
{
    [Fact, Trait("Category","Slow")]
    public void LoadedPlateQualifiesMotionButRefusesTheHoleStress()
    {
        var source=Path.Combine(FindRoot(),"fixtures","InvestorPitch","loaded-plate-native.firmament");
        var output=new StringWriter();
        int exit=CliRunner.Run(["fea",source,"--probe-mm","tip,120,20,4,X","--require","probe.tip",
            "--require","hole-top","--json"],output,new StringWriter());
        Assert.Equal(1,exit);
        using var report=JsonDocument.Parse(output.ToString());
        var json=report.RootElement;
        Assert.Equal("hole-top",Assert.Single(json.GetProperty("unmet").EnumerateArray()).GetString());
        var quantities=json.GetProperty("study").GetProperty("quantities").EnumerateArray()
            .ToDictionary(q=>q.GetProperty("name").GetString()!);
        Assert.Equal("converged",quantities["probe.tip"].GetProperty("status").GetString());
        Assert.Equal("unresolved",quantities["hole-top"].GetProperty("status").GetString());
        Assert.True(quantities["hole-top"].GetProperty("sensitivity").GetDouble()>.05);
        var recovered=quantities["recovered.hole-top"];
        Assert.InRange(recovered.GetProperty("value").GetDouble(),10e6,11.5e6);
        Assert.True(recovered.GetProperty("sensitivity").GetDouble()<.02);
        Assert.Equal("unresolved",recovered.GetProperty("status").GetString());
        Assert.Equal("converged",quantities["yieldFactor.tip"].GetProperty("status").GetString());
        Assert.Equal("unresolved",quantities["yieldFactor"].GetProperty("status").GetString());
    }

    [Fact]
    public void RequiredQuantityControlsExitAndManifestForTheSameSolve()
    {
        var folder=Directory.CreateTempSubdirectory("fea-study-").FullName;
        var part=Path.Combine(folder,"tab.firmament");
        var source=Path.Combine(FindRoot(),"fixtures","Canonical","FEA","cantilever.firmament");
        JsonDocument Run(string name,int expected)
        {
            var output=new StringWriter();
            var exit=CliRunner.Run(["fea",part,"--auto-mode","--probe-mm","end,120,10,1,Z",
                "--require",name,"--out-dir",folder,"--json"],output,new StringWriter());
            Assert.Equal(expected,exit);
            return JsonDocument.Parse(output.ToString());
        }
        try
        {
            File.WriteAllText(part,File.ReadAllText(source).Replace("[120mm, 20mm, 20mm]","[120mm, 20mm, 2mm]")
                .Replace("0N, -100N, 0N","0N, 0N, -1N"));
            using var pass=Run("probe.end",0);
            var json=pass.RootElement;
            Assert.Equal("partially-converged",json.GetProperty("responseStatus").GetString());
            Assert.Equal("LayeredPlate",json.GetProperty("strategy").GetProperty("selectedMode").GetString());
            Assert.Equal(4,json.GetProperty("study").GetProperty("runs").GetArrayLength());
            var result=Path.Combine(folder,"native-results.json");
            Assert.True(File.Exists(result));
            using var fail=Run("yieldFactor",1);
            Assert.False(fail.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("yieldFactor",fail.RootElement.GetProperty("unmet")[0].GetString());
            Assert.False(File.Exists(result));
            using var missing=Run("unknown",1);
            Assert.Equal("unknown",missing.RootElement.GetProperty("unmet")[0].GetString());
        }
        finally {Directory.Delete(folder,true);}
    }

    [Theory]
    [InlineData("--refinements","1")]
    [InlineData("--probe-mm","end,1,NaN,3,X")]
    [InlineData("--probe-mm","end,1,2,3,Q")]
    [InlineData("--adapt-levels","7")]
    [InlineData("--adapt-budget","10")]
    public void InvalidStudyOptionsReturnStructuredFailures(string option,string value)
    {
        var output=new StringWriter();
        Assert.Equal(1,CliRunner.Run(["fea","example.firmament",option,value,"--json"],output,new StringWriter()));
        using var json=JsonDocument.Parse(output.ToString());
        Assert.Equal("fea-study-options",json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void TheDefaultStudyReportsCyclesVerdictAndErrorWithoutAnUnrefinedDeck()
    {
        var source=Path.Combine(FindRoot(),"fixtures","Canonical","FEA","pin-plate.firmament");
        var output=new StringWriter();
        Assert.Equal(0,CliRunner.Run(["fea",source,"--json"],output,new StringWriter()));
        using var report=JsonDocument.Parse(output.ToString());
        var json=report.RootElement;
        var adaptive=json.GetProperty("adaptive");
        Assert.Equal("converged",adaptive.GetProperty("status").GetString());
        Assert.Equal("converged",json.GetProperty("responseStatus").GetString());
        var cycles=adaptive.GetProperty("cycles").EnumerateArray().ToArray();
        Assert.True(cycles.Length>=3);
        Assert.True(cycles[^1].GetProperty("degreesOfFreedom").GetInt32()>cycles[0].GetProperty("degreesOfFreedom").GetInt32());
        Assert.InRange(json.GetProperty("maximumVonMisesPascal").GetDouble(),4.2e6,4.7e6);
        Assert.InRange(adaptive.GetProperty("peakErrorEstimate").GetDouble(),.005,.06);
        Assert.Contains(json.GetProperty("diagnostics").EnumerateArray(),d=>d.GetProperty("code").GetString()=="fea-deck-unavailable");
        Assert.Equal(JsonValueKind.Null,json.GetProperty("abaqus").ValueKind);
    }

    [Theory]
    [InlineData("--uniform","--adapt")]
    [InlineData("--adapt","--qualify")]
    public void OneStudyIsChosenAtATime(string first,string second)
    {
        var output=new StringWriter();
        Assert.Equal(1,CliRunner.Run(["fea",Path.Combine(FindRoot(),"fixtures","Canonical","FEA","cantilever.firmament"),first,second,"--json"],output,new StringWriter()));
        using var json=JsonDocument.Parse(output.ToString());
        Assert.Equal("fea-study-options",json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void TheDefaultStudyNamesTheStressAtAClampAndLeavesItOut()
    {
        var source=Path.Combine(FindRoot(),"fixtures","Canonical","FEA","cantilever.firmament");
        var text=new StringWriter();
        Assert.Equal(0,CliRunner.Run(["fea",source],text,new StringWriter()));
        Assert.Contains("chosen from the shape",text.ToString());
        Assert.Contains("estimated error",text.ToString());
        Assert.Contains("of a rigid restraint the stress reaches",text.ToString());
        var output=new StringWriter();
        Assert.Equal(0,CliRunner.Run(["fea",source,"--json"],output,new StringWriter()));
        using var json=JsonDocument.Parse(output.ToString());
        var adaptive=json.RootElement.GetProperty("adaptive");
        Assert.True(adaptive.GetProperty("vonMisesAtSupportsPascal").GetDouble()>json.RootElement.GetProperty("maximumVonMisesPascal").GetDouble());
        Assert.InRange(adaptive.GetProperty("supportClearanceMeters").GetDouble(),.003,.02);
    }

    [Fact]
    public void NewRunInvalidatesOnlyUnmodifiedOwnedFilesEvenIfBindingFails()
    {
        var root=FindRoot();
        var fixtures=Path.Combine(root,"fixtures","Canonical","FEA");
        var folder=Directory.CreateTempSubdirectory("fea-package-").FullName;
        var input=Path.Combine(folder,"job.firmament");
        var results=Path.Combine(folder,"native-results.json");
        var deck=Path.Combine(folder,"verification.inp");
        var manifest=Path.Combine(folder,"fea-run.json");
        JsonDocument Run(string source,int expected=0)
        {
            File.WriteAllText(input,source);
            var stdout=new StringWriter();
            var stderr=new StringWriter();
            var exit=CliRunner.Run([.. new[]{"fea",input,"--out-dir",folder,"--json"},.. source.Contains("LayeredPlate")?Array.Empty<string>():["--uniform"]],stdout,stderr);
            Assert.True(exit==expected,$"{exit} {stderr}");
            return JsonDocument.Parse(stdout.ToString());
        }
        try
        {
            var beam=File.ReadAllText(Path.Combine(fixtures,"cantilever.firmament"));
            var plate=File.ReadAllText(Path.Combine(fixtures,"layered-plate.firmament"))
                .Replace("[40, 16]","[10, 4]").Replace("Depth: 4","Depth: 1");
            using var first=Run(beam);
            Assert.True(File.Exists(deck));
            using var second=Run(plate);
            Assert.False(File.Exists(deck));
            Assert.True(File.Exists(results));
            using var complete=JsonDocument.Parse(File.ReadAllBytes(manifest));
            Assert.Equal("complete",complete.RootElement.GetProperty("status").GetString());
            Assert.Equal(second.RootElement.GetProperty("sourceSha256").GetString(),complete.RootElement.GetProperty("sourceSha256").GetString());
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(results))),
                complete.RootElement.GetProperty("files").GetProperty("native-results.json").GetString());
            using var invalid=Run(beam.Replace("-100N","0N"),1);
            Assert.False(File.Exists(results));
            Assert.False(File.Exists(Path.Combine(folder,"section-fields.json")));
            using var failed=JsonDocument.Parse(File.ReadAllBytes(manifest));
            Assert.Equal("failed",failed.RootElement.GetProperty("status").GetString());
            Assert.Empty(failed.RootElement.GetProperty("files").EnumerateObject());
            using var next=Run(beam);
            File.WriteAllText(deck,"user edits");
            using var refused=Run(plate,1);
            Assert.Equal("fea-package-unavailable",refused.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            Assert.Equal("user edits",File.ReadAllText(deck));
            Assert.Equal(plate,File.ReadAllText(input));
        }
        finally { Directory.Delete(folder,true); }
    }

    [Fact]
    public void CurvedShellReportsUnresolvedMomentEvenWhenIterationConverges()
    {
        var source=Path.Combine(FindRoot(),"fixtures","Canonical","FEA","ExperimentalShell","native-l-bracket.firmament");
        var output=new StringWriter();
        Assert.Equal(0,CliRunner.Run(["fea",source,"--json"],output,new StringWriter()));
        using var report=JsonDocument.Parse(output.ToString());
        var json=report.RootElement;
        Assert.True(json.GetProperty("solver").GetProperty("converged").GetBoolean());
        Assert.Equal("review-required",json.GetProperty("responseStatus").GetString());
        Assert.Contains(json.GetProperty("diagnostics").EnumerateArray(),
            d=>d.GetProperty("code").GetString()=="fea-moment-imbalance");
    }

    [Fact]
    public void CutCellsAreReportedSeparatelyFromDeckValidation()
    {
        var source=Path.Combine(FindRoot(),"fixtures","InvestorPitch","loaded-plate-native.firmament");
        var output=new StringWriter();
        Assert.Equal(0,CliRunner.Run(["fea",source,"--uniform","--json"],output,new StringWriter()));
        using var report=JsonDocument.Parse(output.ToString());
        Assert.Equal("solved-unqualified",report.RootElement.GetProperty("responseStatus").GetString());
        var deck=report.RootElement.GetProperty("abaqus");
        Assert.True(deck.GetProperty("isValid").GetBoolean());
        Assert.Contains(deck.GetProperty("diagnostics").EnumerateArray(),d=>d.GetString()!.Contains("partial-cut-cells"));
    }

    [Fact]
    public void LayeredPlateBindsWithoutSolvingAndExportsSectionAndRimResults()
    {
        var source=Path.Combine(FindRoot(),"fixtures","Canonical","FEA","layered-plate.firmament");
        var output=Path.Combine(Path.GetTempPath(),"aetheris-plate-"+Guid.NewGuid().ToString("N"));
        JsonDocument Run(int expected,params string[] args)
        {
            var stdout=new StringWriter();
            var stderr=new StringWriter();
            Assert.Equal(expected,CliRunner.Run([..args,"--json"],stdout,stderr));
            return JsonDocument.Parse(stdout.ToString());
        }
        try
        {
            using var inspect=Run(0,"inspect",source);
            Assert.Equal("bound-not-solved",inspect.RootElement.GetProperty("status").GetString());
            using var rejected=Run(1,"fea",source,"--lattice","4,4,1");
            Assert.Equal("layered-grid-conflict",rejected.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            using var run=Run(0,"fea",source,"--out-dir",output);
            var analysis=run.RootElement.GetProperty("analysis");
            Assert.Equal("LayeredPlate",analysis.GetProperty("mode").GetString());
            Assert.Equal(5,analysis.GetProperty("layeredPlate").GetProperty("order").GetInt32());
            Assert.Contains("signed hoop",analysis.GetProperty("requestedResults")[2].GetProperty("recovery").GetString());
            Assert.Equal(JsonValueKind.Null,run.RootElement.GetProperty("abaqus").ValueKind);
            Assert.False(File.Exists(Path.Combine(output,"verification.inp")));
            using var plate=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output,"layered-plate-evidence.json")));
            Assert.Equal(1440,plate.RootElement.GetProperty("rim").GetArrayLength());
            using var fields=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output,"section-fields.json")));
            var stress=fields.RootElement.GetProperty("stressFields");
            Assert.Equal(2*plate.RootElement.GetProperty("sections").GetArrayLength(),stress.GetArrayLength());
            Assert.Equal(-1,stress[0].GetProperty("section").GetProperty("normalizedThickness").GetDouble());
        }
        finally { if(Directory.Exists(output)) Directory.Delete(output,true); }
    }

    [Fact]
    public void FeaCommand_RunsCanonicalRealPathAndWritesVerificationPackage()
    {
        var root=FindRoot();var source=Path.Combine(root,"docs", "development", "milestones", "fea","artifacts","m5","plate-with-hole.firmament");var output=Path.Combine(Path.GetTempPath(),"aetheris-fea-cli-"+Guid.NewGuid().ToString("N"));
        try
        {
            var stdout=new StringWriter();var stderr=new StringWriter();
            var exit=CliRunner.Run(["fea",source,"--uniform","--out-dir",output,"--json"],stdout,stderr);
            Assert.Equal(0,exit);Assert.Empty(stderr.ToString());Assert.Contains("\"converged\": true",stdout.ToString());
            Assert.True(File.Exists(Path.Combine(output,"analysis-ir.json")));Assert.True(File.Exists(Path.Combine(output,"verification.inp")));
        }
        finally { if(Directory.Exists(output))Directory.Delete(output,true); }
    }

    [Fact]
    public void FeaCommand_InlineStepAndLatticeOverride_ReportProductionIdentity()
    {
        var root=FindRoot();var source=Path.Combine(root,"fixtures", "Canonical", "FEA","inline-step-cantilever.firmament");var output=Path.Combine(Path.GetTempPath(),"aetheris-fea-x1-cli-"+Guid.NewGuid().ToString("N"));
        try
        {
            var stdout=new StringWriter();var stderr=new StringWriter();
            var exit=CliRunner.Run(["fea",source,"--uniform","--lattice","4,4,3","--out-dir",output,"--json"],stdout,stderr);
            Assert.True(exit==0,$"exit={exit}; stderr={stderr}");Assert.Empty(stderr.ToString());
            using var json=JsonDocument.Parse(stdout.ToString());var rootElement=json.RootElement;
            Assert.Equal("InlineStep",rootElement.GetProperty("analysis").GetProperty("sourceKind").GetString());
            Assert.Equal(4,rootElement.GetProperty("analysis").GetProperty("lattice").GetProperty("countX").GetInt32());
            Assert.Equal("TotalResultantOverSelectedArea",rootElement.GetProperty("analysis").GetProperty("loads")[0].GetProperty("distribution").GetString());
            Assert.True(rootElement.GetProperty("solver").GetProperty("converged").GetBoolean());
            Assert.InRange(rootElement.GetProperty("equilibrium").GetProperty("residualNewton").GetProperty("length").GetDouble(),0,1e-3);
        }
        finally { if(Directory.Exists(output))Directory.Delete(output,true); }
    }

    [Fact]
    public void FeaCommand_UnknownInlineStepFace_ReturnsActionableDiagnostic()
    {
        var root=FindRoot();var temp=Path.Combine(Path.GetTempPath(),"aetheris-fea-bad-face-"+Guid.NewGuid().ToString("N"));
        try
        {
            var feaDirectory=Directory.CreateDirectory(Path.Combine(temp,"FEA")).FullName;
            var stepDirectory=Directory.CreateDirectory(Path.Combine(temp,"InlineStep","testdata")).FullName;
            var canonicalSource=Path.Combine(root,"fixtures", "Canonical", "FEA","inline-step-cantilever.firmament");
            var source=Path.Combine(feaDirectory,"bad-face.firmament");
            File.WriteAllText(source,File.ReadAllText(canonicalSource)
                .Replace("../../../testdata/firmament/inline-step/", "../InlineStep/testdata/", StringComparison.Ordinal)
                .Replace("body.face(#170)","body.face(#999999)",StringComparison.Ordinal));
            File.Copy(Path.Combine(root,"testdata", "firmament","inline-step","canonical-through-hole.step"),Path.Combine(stepDirectory,"canonical-through-hole.step"));
            var stdout=new StringWriter();var stderr=new StringWriter();

            var exit=CliRunner.Run(["fea",source,"--out-dir",Path.Combine(temp,"output"),"--json"],stdout,stderr);

            Assert.Equal(1,exit);
            Assert.Empty(stderr.ToString());
            using var report=JsonDocument.Parse(stdout.ToString());
            Assert.False(report.RootElement.GetProperty("success").GetBoolean());
            var diagnostics=report.RootElement.GetProperty("diagnostics").ToString();
            Assert.Contains("firmament-analysis-inline-step-face-missing",diagnostics,StringComparison.Ordinal);
            Assert.Contains("body.face(#999999)",diagnostics,StringComparison.Ordinal);
            Assert.Contains("body.face(#141)",diagnostics,StringComparison.Ordinal);
            Assert.DoesNotContain("Nullable object must have a value",diagnostics,StringComparison.Ordinal);
        }
        finally { if(Directory.Exists(temp))Directory.Delete(temp,true); }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void FeaCommand_ExperimentalShellIsExplicitAndWritesDiagnosticArtifacts()
    {
        var root=FindRoot();var source=Path.Combine(root,"fixtures","Canonical","FEA","ExperimentalShell","flat-cantilever.firmament");var output=Path.Combine(Path.GetTempPath(),"aetheris-fea-shell-x0-"+Guid.NewGuid().ToString("N"));
        try
        {
            var stdout=new StringWriter();var stderr=new StringWriter();
            var exit=CliRunner.Run(["fea",source,"--out-dir",output,"--json"],stdout,stderr);
            Assert.Equal(0,exit);Assert.Empty(stderr.ToString());
            using var report=JsonDocument.Parse(stdout.ToString());var rootElement=report.RootElement;
            Assert.Equal("ExperimentalShell",rootElement.GetProperty("analysis").GetProperty("mode").GetString());
            Assert.Contains("not production-qualified",rootElement.GetProperty("analysis").GetProperty("qualification").GetString(),StringComparison.Ordinal);
            Assert.Equal(3,rootElement.GetProperty("experimentalShell").GetProperty("polynomialOrder").GetInt32());
            Assert.True(File.Exists(Path.Combine(output,"experimental-shell-evidence.json")));
            Assert.NotNull(System.Xml.Linq.XDocument.Load(Path.Combine(output,"parameter-domain-grid.svg")).Root);
            Assert.NotNull(System.Xml.Linq.XDocument.Load(Path.Combine(output,"mapped-deformed-cells.svg")).Root);
            Assert.False(File.Exists(Path.Combine(output,"verification.inp")));
        }
        finally { if(Directory.Exists(output))Directory.Delete(output,true); }
    }

    private static string FindRoot(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"Aetheris.slnx")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
