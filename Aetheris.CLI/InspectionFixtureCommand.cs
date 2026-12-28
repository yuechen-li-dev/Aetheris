using System.Globalization;
using System.Text.Json;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

internal static class InspectionFixtureCommand
{
    internal static int Run(string[] args,TextWriter stdout,TextWriter stderr)
    {
        const string usage = "Usage: aetheris inspection-fixture part.firmament --output <new-folder> [--fixture edited.firmament] [--select name,name] [--ball mm] [--stem mm] [--reach mm] [--top-only] [--json]";
        const string command = "inspection-fixture";
        if (args is ["--help"] or ["-h"]) { stdout.WriteLine(usage); return 0; }
        var json = args.Contains("--json");
        try
        {
            var opts = new Dictionary<string,string>();
            for (int i=1;i<args.Length;i++)
            {
                if (args[i] is "--top-only" or "--json") continue;
                if (args[i] is not ("--fixture" or "--select" or "--output" or "--ball" or "--stem" or "--reach")
                    || i+1>=args.Length || args[i+1].StartsWith("--",StringComparison.Ordinal) || !opts.TryAdd(args[i],args[i+1]))
                    throw new InvalidDataException(usage);
                i++;
            }
            if (!opts.TryGetValue("--output",out var folder)) throw new InvalidDataException(usage);
            var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (Directory.Exists(output) || File.Exists(output)) throw new InvalidDataException("Choose a new folder. Edited designs are never overwritten.");
            double Mm(string key,double fallback) => opts.TryGetValue(key,out var raw) ?
                double.Parse(raw,NumberStyles.Float,CultureInfo.InvariantCulture) : fallback;
            var probe = new InspectionProbe(Mm("--ball",2),Mm("--stem",.8),Mm("--reach",40),args.Contains("--top-only"));
            var part = Path.GetFullPath(args[0]);
            var model = Compile(File.ReadAllText(part),Path.GetDirectoryName(part));
            var fixture = new InspectionFixture(model,
                opts.GetValueOrDefault("--select")?.Split(',',StringSplitOptions.TrimEntries));
            var source = opts.TryGetValue("--fixture",out var edited) ? File.ReadAllText(edited) : fixture.Generate();
            var nest = Compile(source,null);
            var report = fixture.Review(nest,probe);
            var data = JsonSerializer.Serialize(report,CliRunner.JsonOptions);
            var staged = output+"."+Guid.NewGuid().ToString("N")+".tmp";
            Directory.CreateDirectory(staged);
            try
            {
                File.WriteAllText(Path.Combine(staged,"fixture.firmament"),source);
                File.WriteAllText(Path.Combine(staged,"inspection.json"),data);
                File.WriteAllText(Path.Combine(staged,"review.html"),InspectionFixtureView.Render(report,model.RuntimeBody!));
                if (report.Located) File.WriteAllText(Path.Combine(staged,"fixture.step"),nest.StepText);
                CncPackage.PublishDirectory(staged,output);
            }
            finally { if (Directory.Exists(staged)) Directory.Delete(staged,true); }
            var ok = !report.NeedsReview;
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new {command,success=ok,output,report},CliRunner.JsonOptions));
            else
            {
                stdout.WriteLine($"{(ok?"Nominal access checked":"Needs review")} · rank {report.RankByDatum[^1]}/6 · {report.Checks.Count(c=>c.Reachable)}/{report.Checks.Length} reachable · {Path.Combine(output,"review.html")}");
                foreach (var error in report.Problems) stderr.WriteLine(error);
                foreach (var check in report.Checks.Where(c=>!c.Reachable || c.Review!=null))
                    stderr.WriteLine($"{check.Item.Name} · {check.Review} {string.Join(" ",check.Blockers)}");
                stdout.WriteLine(report.Assumptions);
            }
            return ok ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new {command,success=false,message=e.Message},CliRunner.JsonOptions));
            else stderr.WriteLine(e.Message);
            return 1;
        }
    }

    private static FirmamentStepExportResult Compile(string text,string? directory)
    {
        var result = FirmamentBuildAndExport.CompileSource(text,directory);
        if (!result.IsSuccess) throw new InvalidDataException(string.Join(" | ",result.Diagnostics.Select(d=>d.Message)));
        return result.Value;
    }
}
