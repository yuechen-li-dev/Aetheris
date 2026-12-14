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
                var verification = StockVerification.Verify(job);
                issues.AddRange(verification.Findings.Select(f => f.Message));
                job = job with { Verification = verification };
            }
            string? program = null;
            if (request.Target == "linuxcnc" && job.PlanReady)
            {
                try
                {
                    var bytes = LinuxCncPost.Emit(job);
                    job = ControllerReplay.Check(job, bytes);
                    program = Encoding.ASCII.GetString(bytes);
                }
                catch (InvalidDataException error) { issues.Add(error.Message); }
            }
            static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
            var jobJson = JsonSerializer.Serialize(job, JsonOptions);
            string? receipt = job.CanPost ? JsonSerializer.Serialize(new
            {
                manifest.Root, inputs = inputs.ToDictionary(k => k.Key, k => Hash(k.Value)),
                program = "program.ngc", job.Controller, jobSha256 = Hash(jobJson)
            }, JsonOptions) : null;
            return new { jobJson, reviewHtml = RemovalView.Render(jobJson), inputs, program, receipt, issues };
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException)
        {
            throw new WebRuntimeException("cnc-input", error.Message);
        }
    }
}
