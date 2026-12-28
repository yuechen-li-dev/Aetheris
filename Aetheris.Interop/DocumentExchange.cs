using System.Text.Json;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Interop;

public static partial class CadExchange
{
    /// <summary>Stage one exact part. The host must measure the reopened native file and return STEP.</summary>
    public static PreparedJob PrepareOutbound(string directory, ExchangeHost host, string name, string stepText)
    {
        if (host == ExchangeHost.Revit) throw new ArgumentException("Revit receives families. Use FamilyExchange.Prepare.", nameof(host));
        var profile = ExchangeProfile.All.Single(p => p.Host == host);
        var (body, _) = Import(stepText, null);
        var ap242 = Step242Exporter.ExportBody(body, new Step242ExportOptions
        {
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce
        });
        if (!ap242.IsSuccess) throw new InvalidDataException(string.Join(" | ", ap242.Diagnostics.Select(d => d.Message)));
        var job = Create(directory, profile);
        var path = Path.Combine(job.Directory, "0.input.step");
        using (var writer = new StreamWriter(File.Open(path, FileMode.CreateNew))) writer.Write(ap242.Value);
        Write(job.RequestPath, new Request("aetheris.exchange/2", profile.Id, false,
            [new(Path.GetFileName(name), "ap242", ExchangeFiles.Digest(path))], Direction: "out"));
        return job;
    }

    // The add-in is a .NET Framework host. It owns its interactive selection and supplies
    // independently measured SI properties normalized to mm, just like the external adapter.
    private sealed record Capture(string Schema, string Version, string StepSha256, Measurement Measured, int SaveWarnings);

    public static PreparedJob ReceiveSolidWorks(string directory, string stepPath, string measurementPath)
    {
        var capture = JsonSerializer.Deserialize<Capture>(File.ReadAllBytes(measurementPath), ExchangeFiles.Json);
        if (capture is not { Schema: "aetheris.solidworks-document/1", Measured: not null }
            || string.IsNullOrWhiteSpace(capture.Version) || capture.StepSha256 != ExchangeFiles.Digest(stepPath))
            throw new InvalidDataException("Stale or incomplete SOLIDWORKS document capture. Export the active part again.");
        var job = Create(directory, ExchangeProfile.SolidWorks);
        var step = Path.Combine(job.Directory, "0.step");
        File.Copy(stepPath, step);
        var hash = ExchangeFiles.Digest(step);
        if (hash != capture.StepSha256) throw new IOException("The document export changed while staging.");
        var request = new Request("aetheris.exchange/2", ExchangeProfile.SolidWorks.Id, false,
            [new(Path.GetFileName(stepPath), "ap214", hash)], Direction: "document");
        Write(job.RequestPath, request);
        Write(Path.Combine(job.Directory, "solidworks.json"), new Receipt(request.ReceiptSchema,
            ExchangeFiles.Digest(job.RequestPath), capture.Version,
            [new(0, hash, hash, 1000, capture.Measured, null, capture.SaveWarnings)]));
        return job;
    }

    private static PreparedJob Create(string directory, ExchangeProfile profile)
    {
        var path = Path.GetFullPath(directory);
        if (Path.Exists(path)) throw new IOException("Choose a new job directory. Existing jobs are never overwritten.");
        Directory.CreateDirectory(path);
        return new(profile.Host, path, Path.Combine(path, "request.json"));
    }

    private static void Write(string path, object value)
    {
        using var stream = File.Open(path, FileMode.CreateNew);
        JsonSerializer.Serialize(stream, value, ExchangeFiles.Json);
    }
}
