using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.CLI;
using Aetheris.Firmament.FrictionLab.CamLab;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.Web.Runtime;

public static partial class Program
{
    private static object ProposeCnc(WebRequest request)
    {
        if (request.Source is not { Length: > 0 and <= 8_000_000 } source)
            throw new WebRuntimeException("cnc-input", "Provide a self-contained Mechanical part.");
        if (request.ProjectDocuments is { } docs && (docs.Count > 64 || docs.Values.Sum(s => (long)s.Length) + source.Length > 8_000_000))
            throw new WebRuntimeException("cnc-input", "Keep the part and STEP resources within the CNC project limit of 8 million characters.");
        try { return CncSetupProposal.Generate(source,request.ProjectDocuments ?? new Dictionary<string,string>(),request.UseVise,request.Flip); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException)
        {
            throw new WebRuntimeException("cnc-setup",error.Message);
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
            return new { jobJson, reviewHtml = RemovalView.Render(jobJson), inputs, program, programs, receipt, issues, surface };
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
