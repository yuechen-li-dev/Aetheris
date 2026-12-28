using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.CLI;
using Aetheris.Firmament.FrictionLab.CamLab;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.Web.Runtime;

public static partial class Program
{
    private sealed record ContourOptions(string Mount, string Stock, double? StopDiameter=null,
        string? Original=null, Dictionary<string,string>? Previous=null);
    private static object ReviewContour(WebRequest request)
    {
        if (request.Contour is not { Stock: "billet" or "preform", Mount.Length: > 0 } options ||
            request.Source is not {Length: >0} step || request.ShopSource is not {Length: >0} shop ||
            request.ShopProfile is not {Length: >0} profile || options.StopDiameter is <=0 ||
            options.Previous?.Count>96 || (long)step.Length+shop.Length+(options.Original?.Length??0)+
            (options.Previous?.Values.Sum(s=>(long)(s?.Length??0))??0)>16_000_000)
            throw new WebRuntimeException("contour-input","Supply one STEP, a shop and mount, billet or preform, and optional positive stop diameter. Keep inputs within 16 million characters.");
        try
        {
            string Read(string name)=>options.Previous?.GetValueOrDefault(name) ??
                throw new InvalidDataException($"Missing prior {name}. Rebuild the original setup before comparing.");
            return ContourReview.Build("part.step",step,shop,profile,options.StopDiameter,options.Mount,
                options.Stock,options.Original==null,null,options.Previous==null?null:Read,options.Original);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException
            or InvalidOperationException or KeyNotFoundException or JsonException)
        {
            throw new WebRuntimeException("contour-review",error.Message);
        }
    }

    private static object JudgeQuotes(WebRequest request)
    {
        if (request.ShopSource is not { Length: > 0 and <= 250_000 } library ||
            request.ShopProfile is not { Length: > 0 } profile || request.QuoteLots is not { Length: > 0 and <= 10000 } lots)
            throw new WebRuntimeException("quote-input","Provide a Firmament library up to 250,000 characters, a profile and 1–10,000 lots.");
        try { return QuoteRouting.Evaluate(library,profile,lots); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException)
        {
            throw new WebRuntimeException("quote-policy",error.Message);
        }
    }

    private static object ProposeCnc(WebRequest request)
    {
        if (request.Source is not { Length: > 0 and <= 8_000_000 } source)
            throw new WebRuntimeException("cnc-input", "Provide a self-contained Mechanical part.");
        if (request.ProjectDocuments?.Count > 64 || (request.ProjectDocuments?.Values.Sum(s => (long)s.Length) ?? 0) + source.Length + (request.ShopSource?.Length ?? 0) > 8_000_000)
            throw new WebRuntimeException("cnc-input", "Keep the part and STEP resources within the CNC project limit of 8 million characters.");
        try { return CncSetupProposal.Generate(source,request.ProjectDocuments ?? new Dictionary<string,string>(),request.UseVise,request.Flip,request.ShopSource,request.ShopProfile); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException)
        {
            throw new WebRuntimeException("cnc-setup",error.Message);
        }
    }

    private static object InspectFixture(WebRequest request)
    {
        if (request.Source is not {Length: >0} source || request.ProjectDocuments is { Count: >64 } ||
            source.Length + (long)(request.FixtureSource?.Length ?? 0) + (request.ProjectDocuments?.Values.Sum(s=>(long)s.Length) ?? 0) > 8_000_000)
            throw new WebRuntimeException("inspection-input","Provide a part and its STEP resources within 8 million characters.");
        try
        {
            var part = FirmamentBuildAndExport.CompileSource(source,".",request.ProjectDocuments);
            if (!part.IsSuccess) throw new InvalidDataException(string.Join(" | ",part.Diagnostics.Select(d=>d.Message)));
            var plan = new InspectionFixture(part.Value,allowAccessTrial:request.AllowAccessTrial);
            var fixtureSource = request.FixtureSource ?? plan.Generate();
            var fixture = FirmamentBuildAndExport.CompileSource(fixtureSource);
            if (!fixture.IsSuccess) throw new InvalidDataException(string.Join(" | ",fixture.Diagnostics.Select(d=>d.Message)));
            var report = plan.Review(fixture.Value,request.Probe ?? new());
            return new { fixtureSource, report, step = report.Located ? fixture.Value.StepText : null,
                reviewHtml = InspectionFixtureView.Render(report,part.Value.RuntimeBody!) };
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or FormatException)
        {
            throw new WebRuntimeException("inspection-fixture",e.Message);
        }
    }

    // One immutable input snapshot for the lock, verification, post and downloaded sources.
    private static object BuildCnc(WebRequest request)
    {
        if (request.ProjectRoot == null || request.ProjectDocuments is not { Count: > 0 and <= 64 } documents ||
            documents.Values.Sum(s => (long)s.Length) > 8_000_000 || request.Target is not (null or "linuxcnc"))
            throw new WebRuntimeException("cnc-input", "Provide a CNC project and optionally request the linuxcnc post.");
        try
        {
            var project = new FirmamentProjectSnapshot(request.ProjectRoot, documents);
            var graph = FirmamentDependencies.InspectProject(project);
            if (graph.Manifest is not { } manifest)
                throw new WebRuntimeException("cnc-input", string.Join("\n", graph.Diagnostics.Select(d => d.Message)));
            var lockPath = FirmamentProjectSnapshot.NormalizePath(
                Path.Combine(Path.GetDirectoryName(manifest.Root)!, FirmamentDependencyLock.FileName));
            var inputs = new SortedDictionary<string,string>(StringComparer.Ordinal);
            foreach (var path in manifest.Dependencies.Select(d => d.Path).Append(manifest.Root))
                inputs.Add(path, project.Documents[path]);
            inputs[lockPath] = project.Documents.GetValueOrDefault(lockPath) ?? manifest.ToToml();
            var result = FirmamentCncCompiler.CompileProject(new FirmamentProjectSnapshot(manifest.Root, inputs));
            if (result.Job is not { } job)
                throw new WebRuntimeException("cnc-build", string.Join("\n", result.Diagnostics.Select(d =>
                    $"{d.SourceFile ?? manifest.Root}:{d.Line ?? 1} · {d.Message}")));
            var issues = new List<string>();
            foreach (var setup in job.Setups)
            {
                issues.AddRange(setup.Program!.Errors);
                issues.AddRange(setup.Process!.Findings.Select(f => f.Message));
            }
            if (job.Complete)
            {
                job = ToolPlanning.VerifyAndSelect(job);
                issues.AddRange(job.Verification!.Findings.Select(f => f.Message));
            }
            string? program = null;
            Dictionary<string,string>? programs = null;
            StockSurface? samples = null;
            if (request.Target == "linuxcnc" && job.CanAttemptPost)
            {
                try
                {
                    var files = LinuxCncPost.Programs(job);
                    job = files.Count==1 ? ControllerReplay.Review(job,files["program.ngc"],out samples) :
                        ControllerReplay.ReviewPair(job,files["op10.ngc"],files["op20.ngc"],out samples);
                    if (job.CanPost && files.Count==1) program = Encoding.ASCII.GetString(files["program.ngc"]);
                    else if (job.CanPost) programs = files.ToDictionary(f=>f.Key,f=>Encoding.ASCII.GetString(f.Value));
                    else if (job.ReplayFailure != null) issues.Add(job.ReplayFailure);
                }
                catch (InvalidDataException error) { issues.Add(error.Message); }
            }
            issues.AddRange(job.Manufacturing.Diagnostics().Select(d => d.Message).Except(issues));
            static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
            var jobJson = JsonSerializer.Serialize(job, JsonOptions);
            string? receipt = job.CanPost ? JsonSerializer.Serialize(new
            {
                manifest.Root, inputs = inputs.ToDictionary(k => k.Key, k => Hash(k.Value)),
                program = programs==null ? "program.ngc" : null, job.Controller, jobSha256 = Hash(jobJson)
            }, JsonOptions) : null;
            // Keep the display sidecar out of the locked job, receipt and offline package.
            var surface = request.StockPreview && samples != null ? new {
                samples.Width, samples.Height, runs = EncodeSurface(samples)
            } : null;
            var jaws = new Dictionary<string,string>();
            if (job.CanPost)
            for (int i=0;i<job.Setups.Length;i++)
            {
                if (job.Setups[i].PlateCycle?.Vise is not { } vise) continue;
                foreach (var jaw in new[]{vise.Fixed,vise.Moving})
                {
                    var resultJaw = FirmamentBuildAndExport.CompileSource(jaw.Source);
                    if (!resultJaw.IsSuccess) throw new InvalidDataException("Cannot build "+jaw.Name+". "+string.Join(" | ",resultJaw.Diagnostics.Select(d=>d.Message)));
                    var name = (job.Setups.Length==1 ? "" : i==0 ? "op10-" : "op20-")+jaw.Name;
                    jaws.Add(name+".firmament",jaw.Source);
                    jaws.Add(name+".step",resultJaw.Value.StepText);
                }
            }
            return new { jobJson, jaws, reviewHtml = RemovalView.Render(jobJson), inputs, program, programs, receipt, issues, surface };
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException)
        {
            throw new WebRuntimeException("cnc-input", error.Message);
        }
    }

    // Runs of identical height pairs. Count (u32), STEP and replay Z (f32), little endian.
    private static string EncodeSurface(StockSurface surface)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var target = surface.Target.Span;
        var stock = surface.Remaining.Span;
        for (int i = 0; i < target.Length;)
        {
            int end = i + 1;
            while (end < target.Length && target[end] == target[i] && stock[end] == stock[i]) end++;
            writer.Write(end-i);
            writer.Write((float)target[i]);
            writer.Write((float)stock[i]);
            i = end;
        }
        return Convert.ToBase64String(stream.GetBuffer(),0,(int)stream.Length);
    }
}
